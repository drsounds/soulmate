using System.Diagnostics;
using System.Text;
using Soulmate.Core;

namespace Soulmate;

/// <summary>Runs the tasks of tasks.json and the programs of launch.json, and shows their output.</summary>
internal sealed class TaskRunner(Ide ide, Func<WorkspaceFolder?, string, VariableResolver> createResolver) : IDisposable
{
    public const string Channel = "Tasks";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly List<Process> running = [];

    public bool IsRunning => running.Count > 0;
    /// <summary>Occurs when a task writes something, to show the Output pane.</summary>
    public event Action? Started;

    /// <returns>Whether the task and those that it depends on have ended with success.</returns>
    public async Task<bool> RunAsync(TaskInfo task, IReadOnlyList<TaskInfo> all, HashSet<string>? parents = null)
    {
        parents = [.. parents ?? []];
        if (!parents.Add(task.Label))
        {
            ide.Write(Channel, $"The task \"{task.Label}\" depends on itself.");
            return false;
        }
        List<Task<bool>> together = [];
        foreach (string label in task.DependsOn)
        {
            if ((all.FirstOrDefault(item => item.Label == label && item.Folder == task.Folder) ?? all.FirstOrDefault(item => item.Label == label)) is not { } dependency)
            {
                ide.Write(Channel, $"The task \"{label}\", which \"{task.Label}\" depends on, does not exist.");
                return false;
            }
            Task<bool> run = RunAsync(dependency, all, parents);
            if (task.DependsInSequence && !await run)
                return false;
            together.Add(run);
        }
        if ((await Task.WhenAll(together)).Contains(false))
            return false;
        if (!task.HasCommand)
            return true;

        VariableResolver variables = createResolver(task.Folder, "tasks");
        IReadOnlyList<ProblemMatcher> matchers;
        ProcessStartInfo info;
        try
        {
            info = task.CreateStartInfo(variables);
            matchers = ProblemMatcher.Create(task, variables, message => ide.Write(Channel, message));
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        foreach (string owner in matchers.Select(matcher => "task:" + matcher.Owner).Distinct())
            ide.ClearProblems(owner);
        Dictionary<(string Owner, string Path), List<Problem>> found = [];
        int exitCode = await RunAsync(task.Label, info, line =>
        {
            foreach (ProblemMatcher matcher in matchers)
            {
                if (matcher.Read(line) is not var (path, problem))
                    continue;
                (string, string) key = ("task:" + matcher.Owner, path);
                List<Problem> list = found.TryGetValue(key, out List<Problem>? existing) ? existing : found[key] = [];
                // MSBuild writes every problem twice.
                if (list.Contains(problem))
                    continue;
                list.Add(problem);
                ide.SetProblems(key.Item1, key.Item2, [.. list]);
            }
        });
        return exitCode == 0;
    }

    public async Task<int> RunAsync(string label, ProcessStartInfo info, Action<string>? onLine = null)
    {
        Started?.Invoke();
        ide.Write(Channel, $"> {label}: {info.FileName} {(info.ArgumentList.Count > 0 ? string.Join(' ', info.ArgumentList) : info.Arguments)}");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = info.RedirectStandardError = info.RedirectStandardInput = true;
        // One character for each byte, so that every line can be decoded on its own.
        info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.Latin1;
        // Programs such as npm are batch files, which only the shell finds.
        if (Path.GetExtension(info.FileName).Length == 0 && FindInPath(info.FileName) is { } found)
            info.FileName = found;
        using Process process = new() { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            ide.Write(Channel, $"{label} could not be started: {exception.Message}");
            return -1;
        }
        running.Add(process);
        try
        {
            process.StandardInput.Close();
            await Task.WhenAll(ReadAsync(process.StandardOutput), ReadAsync(process.StandardError));
            await process.WaitForExitAsync();
            ide.Write(Channel, $"{label} has ended with exit code {process.ExitCode}.\n");
            return process.ExitCode;
        }
        finally
        {
            running.Remove(process);
        }

        async Task ReadAsync(StreamReader reader)
        {
            // Without ConfigureAwait, onLine runs on the thread of the user interface.
            while (await reader.ReadLineAsync() is { } raw)
            {
                string line = Decode(raw);
                ide.Write(Channel, Ansi.Remove(line));
                onLine?.Invoke(line);
            }
        }
    }

    private static string Decode(string raw)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(raw);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // Older programs use the code page of the console.
            return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage).GetString(bytes);
        }
    }

    private static string? FindInPath(string name) => Path.IsPathRooted(name) ? null
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(directory => new[] { ".exe", ".cmd", ".bat" }.Select(extension => Path.Combine(directory.Trim('"'), name + extension)))
            .FirstOrDefault(File.Exists);

    public void Stop()
    {
        foreach (Process process in running.ToArray())
        {
            try
            {
                process.Kill(true);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
                // It has just ended.
            }
        }
    }

    public void Dispose() => Stop();
}
