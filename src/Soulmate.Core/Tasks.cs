using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Soulmate.Core;

/// <summary>Replaces variables such as ${workspaceFolder}, as in tasks.json and launch.json.</summary>
public sealed partial class VariableResolver
{
    public WorkspaceFolder? Folder { get; init; }
    public Workspace? Workspace { get; init; }
    public string? File { get; init; }
    public int Line { get; init; } = 1;
    public string SelectedText { get; init; } = "";
    public Func<string, JsonNode?>? GetSetting { get; init; }
    /// <summary>Asks for ${input:name}. Null cancels.</summary>
    public Func<string, string?>? GetInput { get; init; }
    private readonly Dictionary<string, string> inputs = [];

    /// <exception cref="OperationCanceledException">The user has canceled an input.</exception>
    public string Resolve(string text) => Variable().Replace(text, match =>
    {
        string name = match.Groups[1].Value, argument = match.Groups[2].Success ? match.Groups[2].Value : "";
        WorkspaceFolder? folder = argument.Length > 0 && name is "workspaceFolder" or "workspaceRoot"
            ? Workspace?.Folders.FirstOrDefault(item => item.Name == argument) ?? Folder : Folder;
        string? value = name switch
        {
            "workspaceFolder" or "workspaceRoot" => folder?.Path,
            "workspaceFolderBasename" => folder?.Name,
            "file" => File,
            "fileBasename" => Path.GetFileName(File),
            "fileBasenameNoExtension" => Path.GetFileNameWithoutExtension(File),
            "fileExtname" => Path.GetExtension(File),
            "fileDirname" => Path.GetDirectoryName(File),
            "fileDirnameBasename" => Path.GetFileName(Path.GetDirectoryName(File)),
            "fileWorkspaceFolder" => File is null ? null : Workspace?.GetFolder(File)?.Path,
            "relativeFile" => File is null || Folder is null ? File : Path.GetRelativePath(Folder.Path, File),
            "relativeFileDirname" => File is null || Folder is null ? null : Path.GetDirectoryName(Path.GetRelativePath(Folder.Path, File)),
            "lineNumber" => Line.ToString(),
            "selectedText" => SelectedText,
            "cwd" => Folder?.Path ?? Environment.CurrentDirectory,
            "userHome" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "pathSeparator" or "/" => Path.DirectorySeparatorChar.ToString(),
            "env" => Environment.GetEnvironmentVariable(argument) ?? "",
            "config" => GetSetting?.Invoke(argument) is { } setting ? setting.AsString() ?? setting.ToJsonString() : "",
            "input" => Ask(argument),
            _ => null
        };
        return value ?? match.Value;
    });

    private string Ask(string name)
    {
        if (!inputs.TryGetValue(name, out string? value))
            inputs[name] = value = GetInput?.Invoke(name) ?? throw new OperationCanceledException();
        return value;
    }

    [GeneratedRegex(@"\$\{([A-Za-z/]+)(?::([^}]*))?\}")]
    private static partial Regex Variable();
}

/// <summary>A task of tasks.json, or a script of package.json.</summary>
public sealed record TaskInfo(string Label, WorkspaceFolder? Folder, JsonObject Definition, bool IsDetected = false)
{
    private JsonNode? Property(string name) => Definition["windows"].Get(name) ?? Definition[name];

    public string Type => Property("type").AsString() ?? "process";
    public string? Group => Definition["group"].AsString() ?? Definition["group"].GetString("kind");
    public bool IsDefault => Definition["group"].Get("isDefault").AsBool() == true;
    public IReadOnlyList<string> DependsOn => [.. Definition["dependsOn"].Strings()];
    public bool DependsInSequence => Definition.GetString("dependsOrder") == "sequence";
    public bool HasCommand => Property("command") is not null || Type == "npm";
    public IEnumerable<JsonNode> ProblemMatchers => Definition["problemMatcher"] is JsonArray array ? array.OfType<JsonNode>()
        : Definition["problemMatcher"] is { } single ? [single] : [];

    public ProcessStartInfo CreateStartInfo(VariableResolver variables)
    {
        JsonNode? options = Property("options");
        string directory = options.GetString("cwd") is { } cwd ? variables.Resolve(cwd) : Folder?.Path ?? Environment.CurrentDirectory;
        string command = Type == "npm" ? "npm" : ReadText(Property("command"));
        IEnumerable<string> arguments = Type == "npm" ? ["run", Definition.GetString("script") ?? ""]
            : Property("args").Items().Select(ReadText);
        if (Type == "npm" && Definition.GetString("path") is { Length: > 0 } path)
            directory = Path.Combine(directory, path);
        directory = Path.GetFullPath(directory, Folder?.Path ?? Environment.CurrentDirectory);
        command = variables.Resolve(command);
        string[] resolved = [.. arguments.Select(variables.Resolve)];

        ProcessStartInfo info = new() { WorkingDirectory = directory };
        if (Type == "process")
        {
            info.FileName = command;
            foreach (string argument in resolved)
                info.ArgumentList.Add(argument);
        }
        else
        {
            string shell = options.Get("shell").GetString("executable") is { } executable ? variables.Resolve(executable) : "powershell.exe";
            string name = Path.GetFileNameWithoutExtension(shell).ToLowerInvariant();
            info.FileName = shell;
            string[] shellArguments = [.. options.Get("shell").Get("args").Strings().Select(variables.Resolve)];
            string line = Quote(command, name, resolved.Length > 0, true) + string.Concat(resolved.Select(argument => " " + Quote(argument, name, true, false)));
            if (name == "cmd")
                // cmd.exe does not follow the usual rules for quotes, so it gets the line as it is.
                info.Arguments = $"{(shellArguments.Length > 0 ? string.Join(' ', shellArguments) : "/d /s /c")} \"{line}\"";
            else
            {
                if (shellArguments.Length == 0)
                    shellArguments = name is "powershell" or "pwsh" ? ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command"] : ["-c"];
                foreach (string argument in shellArguments)
                    info.ArgumentList.Add(argument);
                // Without this, PowerShell answers 1 for every exit code other than 0.
                info.ArgumentList.Add(name is "powershell" or "pwsh" ? line + "; exit $LASTEXITCODE" : line);
            }
        }
        if (options.Get("env") is JsonObject environment)
        {
            foreach ((string key, JsonNode? value) in environment)
                info.Environment[key] = variables.Resolve(value.AsString() ?? value?.ToJsonString() ?? "");
        }
        return info;
    }

    private static string ReadText(JsonNode? node) => node.AsString() ?? node.GetString("value")
        ?? string.Join(' ', node.Get("value").Strings());

    private static string Quote(string text, string shell, bool needed, bool isCommand)
    {
        if (!needed || text.Length > 0 && !text.Any(c => char.IsWhiteSpace(c) || "()&|;<>'\"".Contains(c)) || text is ['"', .., '"'] or ['\'', .., '\''])
            return text;
        return shell switch
        {
            "cmd" => $"\"{text}\"",
            "powershell" or "pwsh" => (isCommand ? "& '" : "'") + text.Replace("'", "''") + "'",
            _ => "'" + text.Replace("'", "'\\''") + "'"
        };
    }

    /// <summary>Reads the tasks of .vscode/tasks.json, the workspace file, and package.json.</summary>
    public static IReadOnlyList<TaskInfo> Load(Workspace workspace, Action<string>? onError = null)
    {
        List<TaskInfo> result = [];
        void Read(JsonObject? file, WorkspaceFolder? folder)
        {
            foreach (JsonNode item in file?["tasks"].Items() ?? [])
            {
                if (item is not JsonObject definition)
                    continue;
                string label = definition.GetString("label") ?? definition.GetString("taskName")
                    ?? (definition.GetString("type") == "npm" ? $"npm: {definition.GetString("script")}" : definition.GetString("command") ?? "task");
                result.Add(new TaskInfo(label, folder, definition));
            }
        }
        foreach (WorkspaceFolder folder in workspace.Folders)
            Read(Jsonc.TryReadObject(Path.Combine(folder.VSCodeDirectory, "tasks.json"), onError), folder);
        Read(workspace.GetSection("tasks"), workspace.Folders.FirstOrDefault());
        foreach (WorkspaceFolder folder in workspace.Folders)
        {
            if (Jsonc.TryReadObject(Path.Combine(folder.Path, "package.json"), onError)?["scripts"] is not JsonObject scripts)
                continue;
            foreach ((string script, _) in scripts)
            {
                if (!result.Any(task => task.Folder == folder && task.Definition.GetString("script") == script))
                    result.Add(new TaskInfo($"npm: {script}" + (workspace.Folders.Count > 1 ? $" - {folder.Name}" : ""), folder,
                        new JsonObject { ["type"] = "npm", ["script"] = script }, true));
            }
        }
        return result;
    }

    /// <summary>The questions behind ${input:...}.</summary>
    public static JsonNode? FindInput(Workspace workspace, WorkspaceFolder? folder, string fileName, string id)
    {
        JsonObject? own = folder is null ? null : Jsonc.TryReadObject(Path.Combine(folder.VSCodeDirectory, fileName + ".json"));
        return new[] { own, workspace.GetSection(fileName) }.SelectMany(file => file?["inputs"].Items() ?? [])
            .FirstOrDefault(input => input.GetString("id") == id);
    }
}

/// <summary>Finds problems in the output of a task.</summary>
public sealed class ProblemMatcher
{
    private sealed record Pattern(Regex Regex, int File, int Line, int Column, int EndLine, int EndColumn, int Severity, int Code, int Message, bool Loop, bool WholeFile);

    private static readonly JsonObject Known = Jsonc.ParseObject("""
        {
            "$tsc": { "owner": "typescript", "pattern": { "regexp": "^([^\\s].*)[\\(:](\\d+)[,:](\\d+)(?:\\):\\s+|\\s+-\\s+)(error|warning|info)\\s+(TS\\d+)\\s*:\\s*(.*)$",
                "file": 1, "line": 2, "column": 3, "severity": 4, "code": 5, "message": 6 } },
            "$msCompile": { "owner": "msCompile", "fileLocation": "absolute", "pattern": { "regexp": "^\\s*(?:\\s*\\d+>)?(\\S.*?)(?:\\((\\d+|\\d+,\\d+|\\d+,\\d+,\\d+,\\d+)\\))?\\s*:\\s+(?:(\\S+)\\s+)?((?:fatal +)?error|warning|info)\\s+(\\w+\\d+)?\\s*:\\s*(.*?)(?:\\s+\\[[^\\]]+\\])?$",
                "file": 1, "location": 2, "severity": 4, "code": 5, "message": 6 } },
            "$gcc": { "owner": "cpp", "pattern": { "regexp": "^(.*?):(\\d+):(\\d*):?\\s+(?:fatal\\s+)?(warning|error|note):\\s+(.*)$",
                "file": 1, "line": 2, "column": 3, "severity": 4, "message": 5 } },
            "$eslint-compact": { "owner": "eslint", "pattern": { "regexp": "^(.+):\\sline\\s(\\d+),\\scol\\s(\\d+),\\s(Error|Warning|Info)\\s-\\s(.+)\\s\\((.+)\\)$",
                "file": 1, "line": 2, "column": 3, "severity": 4, "message": 5, "code": 6 } },
            "$eslint-stylish": { "owner": "eslint", "fileLocation": "absolute", "pattern": [
                { "regexp": "^((?:[a-zA-Z]:)*[./\\\\]+.*?)$", "file": 1 },
                { "regexp": "^\\s+(\\d+):(\\d+)\\s+(error|warning|info)\\s+(.+?)(?:\\s\\s+(.*))?$", "line": 1, "column": 2, "severity": 3, "message": 4, "code": 5, "loop": true } ] },
            "$rustc": { "owner": "rustc", "pattern": [
                { "regexp": "^(warning|warn|error)(?:\\[(.*?)\\])?: (.*)$", "severity": 1, "code": 2, "message": 3 },
                { "regexp": "^[\\s->=]*(.*?):(\\d*):(\\d*)\\s*$", "file": 1, "line": 2, "column": 3 } ] },
            "$go": { "owner": "go", "pattern": { "regexp": "^([^:]*: )?((.:)?[^:]*):(\\d+)(:(\\d+))?: (.*)$", "file": 2, "line": 4, "column": 6, "message": 7 } }
        }
        """);

    private readonly List<Pattern> patterns = [];
    private readonly string directory;
    private readonly string? defaultSeverity;
    private readonly string?[] found = new string?[9];
    private int position;

    public string Owner { get; }

    private ProblemMatcher(JsonNode definition, string directory, VariableResolver variables)
    {
        Owner = definition.GetString("owner") ?? "external";
        defaultSeverity = definition.GetString("severity");
        JsonNode? location = definition.Get("fileLocation");
        this.directory = location is JsonArray array && array.Strings().Skip(1).FirstOrDefault() is { } path ? variables.Resolve(path) : directory;
        JsonNode? pattern = definition.Get("pattern");
        foreach (JsonNode item in pattern is JsonArray list ? list.OfType<JsonNode>() : pattern is null ? [] : [Expand(pattern)])
        {
            int Group(string name) => item[name].AsInt() ?? 0;
            // The default groups of VS Code apply if none is given.
            bool none = pattern is not JsonArray && new[] { "file", "line", "message", "location" }.All(name => item[name] is null);
            int position = Group("location");
            patterns.Add(new Pattern(new Regex(item.GetString("regexp") ?? "$^", RegexOptions.None, TimeSpan.FromMilliseconds(200)),
                none ? 1 : Group("file"), none ? 2 : position > 0 ? -position : Group("line"), none ? 3 : Group("column"), Group("endLine"), Group("endColumn"),
                Group("severity"), Group("code"), none ? 4 : Group("message"), item["loop"].AsBool() == true, item.GetString("kind") == "file"));
        }

        static JsonNode Expand(JsonNode node) => node.AsString() is { } name && Known[name]?["pattern"] is JsonObject known ? known : node;
    }

    public static IReadOnlyList<ProblemMatcher> Create(TaskInfo task, VariableResolver variables, Action<string>? onError = null)
    {
        List<ProblemMatcher> result = [];
        foreach (JsonNode item in task.ProblemMatchers)
        {
            JsonNode? definition = item.AsString() is { } name ? Known[name == "$tsc-watch" ? "$tsc" : name] : item;
            if (definition is JsonObject o && (o.GetString("base") is { } parent && Known[parent] is JsonObject known))
            {
                JsonObject merged = (JsonObject)known.DeepClone();
                foreach ((string key, JsonNode? value) in o)
                    merged[key] = value?.DeepClone();
                definition = merged;
            }
            if (definition is not JsonObject)
            {
                onError?.Invoke($"The problem matcher {item.ToJsonString()} is not known.");
                continue;
            }
            try
            {
                result.Add(new ProblemMatcher(definition, task.Folder?.Path ?? Environment.CurrentDirectory, variables));
            }
            catch (ArgumentException exception)
            {
                onError?.Invoke($"The problem matcher is not valid: {exception.Message}");
            }
        }
        return result;
    }

    /// <summary>Reads one line of output. Returns the path and the problem if the line completes one.</summary>
    public (string Path, Problem Problem)? Read(string line)
    {
        line = Ansi.Remove(line);
        if (patterns.Count == 0)
            return null;
        if (TryMatch(position, line))
        {
            Pattern matched = patterns[position];
            if (position < patterns.Count - 1)
            {
                position++;
                return null;
            }
            if (!matched.Loop)
                position = 0;
            return CreateProblem(matched);
        }
        if (position > 0)
        {
            position = 0;
            return Read(line);
        }
        return null;
    }

    private bool TryMatch(int index, string line)
    {
        Pattern pattern = patterns[index];
        Match match;
        try
        {
            match = pattern.Regex.Match(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
        if (!match.Success)
            return false;
        if (index == 0)
            Array.Clear(found);
        void Take(int slot, int group)
        {
            if (group > 0 && match.Groups[group].Success)
                found[slot] = match.Groups[group].Value;
        }
        Take(0, pattern.File);
        if (pattern.Line < 0)
        {
            string[] parts = match.Groups[-pattern.Line].Value.Split(',');
            for (int i = 0; i < Math.Min(4, parts.Length); i++)
                found[i + 1] = parts[i];
        }
        else
            Take(1, pattern.Line);
        Take(2, pattern.Column);
        Take(3, pattern.EndLine);
        Take(4, pattern.EndColumn);
        Take(5, pattern.Severity);
        Take(6, pattern.Code);
        Take(7, pattern.Message);
        return true;
    }

    private (string, Problem)? CreateProblem(Pattern pattern)
    {
        if (found[0] is not { Length: > 0 } file || found[7] is not { } message)
            return null;
        static int Number(string? text, int fallback) => int.TryParse(text, out int number) ? Math.Max(0, number - 1) : fallback;
        int line = Number(found[1], 0), column = Number(found[2], 0);
        TextPosition start = new(line, column);
        TextPosition end = new(Number(found[3], line), Number(found[4], pattern.WholeFile ? 0 : column + 1));
        ProblemSeverity severity = (found[5] ?? defaultSeverity ?? "error").ToLowerInvariant() switch
        {
            var text when text.Contains("error") => ProblemSeverity.Error,
            var text when text.StartsWith("warn") => ProblemSeverity.Warning,
            _ => ProblemSeverity.Information
        };
        try
        {
            return (Path.GetFullPath(file, directory), new Problem(new TextRange(start, end), severity, message, Owner, found[6]));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

public static partial class Ansi
{
    /// <summary>Removes the escape sequences for colors and the cursor.</summary>
    public static string Remove(string text) => text.Contains('\x1b') ? Escape().Replace(text, "") : text;

    [GeneratedRegex(@"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\)|[@-Z\\-_])")]
    private static partial Regex Escape();
}

/// <summary>A configuration of launch.json.</summary>
public sealed record LaunchInfo(string Name, WorkspaceFolder? Folder, JsonObject Definition)
{
    public string Type => Definition.GetString("type") ?? "";
    public string? PreLaunchTask => Definition.GetString("preLaunchTask");
    /// <summary>The names of the configurations that a compound starts.</summary>
    public IReadOnlyList<string> Compound => [.. Definition["configurations"].Items().Select(item => item.AsString() ?? item.GetString("name")).OfType<string>()];

    public static IReadOnlyList<LaunchInfo> Load(Workspace workspace, Action<string>? onError = null)
    {
        List<LaunchInfo> result = [];
        void Read(JsonObject? file, WorkspaceFolder? folder)
        {
            foreach (JsonNode item in (file?["configurations"].Items() ?? []).Concat(file?["compounds"].Items() ?? []))
            {
                if (item is JsonObject definition && item.GetString("name") is { } name)
                    result.Add(new LaunchInfo(name, folder, definition));
            }
        }
        foreach (WorkspaceFolder folder in workspace.Folders)
            Read(Jsonc.TryReadObject(Path.Combine(folder.VSCodeDirectory, "launch.json"), onError), folder);
        Read(workspace.GetSection("launch"), workspace.Folders.FirstOrDefault());
        return result;
    }

    /// <summary>The program to run without a debugger, or a web address to open.</summary>
    /// <exception cref="NotSupportedException">The type cannot run without its debugger.</exception>
    public (ProcessStartInfo? Process, string? Url) CreateStart(VariableResolver variables)
    {
        JsonNode? Property(string name) => Definition["windows"].Get(name) ?? Definition[name];
        string? Text(string name) => Property(name).AsString() is { } text ? variables.Resolve(text) : null;
        if (Definition.GetString("request") == "attach")
            throw new NotSupportedException("Attaching to a program needs a debugger, which Soulmate does not have yet.");
        if (Type is "chrome" or "msedge" or "pwa-chrome" or "pwa-msedge" or "firefox")
            return (null, Text("url") ?? (Text("file") is { } page ? new Uri(page).AbsoluteUri : throw new NotSupportedException("The configuration has no url.")));

        List<string> arguments = [.. Property("args").Strings().Select(variables.Resolve)];
        string? program = Text("program");
        string executable;
        switch (Type)
        {
            case "node" or "pwa-node":
                executable = Text("runtimeExecutable") ?? "node";
                if (program is not null)
                    arguments.Insert(0, program);
                arguments.InsertRange(0, Property("runtimeArgs").Strings().Select(variables.Resolve));
                break;
            case "python" or "debugpy":
                executable = Text("python") ?? Text("pythonPath") ?? "python";
                arguments.InsertRange(0, Text("module") is { } module ? ["-m", module] : program is not null ? [program] : []);
                break;
            case "go":
                executable = "go";
                arguments.InsertRange(0, ["run", program ?? "."]);
                break;
            default:
                executable = program ?? throw new NotSupportedException($"Configurations of the type \"{Type}\" need their debugger to start.");
                if (Path.GetExtension(executable).Equals(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    arguments.Insert(0, executable);
                    executable = "dotnet";
                }
                break;
        }
        ProcessStartInfo info = new(executable)
        {
            WorkingDirectory = Path.GetFullPath(Text("cwd") ?? ".", Folder?.Path ?? Environment.CurrentDirectory)
        };
        foreach (string argument in arguments)
            info.ArgumentList.Add(argument);
        foreach (JsonNode item in Property("environment").Items())
            info.Environment[item.GetString("name") ?? "_"] = variables.Resolve(item.GetString("value") ?? "");
        if (Property("env") is JsonObject environment)
        {
            foreach ((string key, JsonNode? value) in environment)
                info.Environment[key] = variables.Resolve(value.AsString() ?? value?.ToJsonString() ?? "");
        }
        return (info, null);
    }
}

/// <summary>Turns the body of a snippet into text.</summary>
public static class Snippet
{
    /// <summary>Expands a snippet and returns the ranges to fill in, in the order of the Tab key. The last one is where the caret ends.</summary>
    public static (string Text, IReadOnlyList<(int Start, int Length)> Stops) Expand(string body, Func<string, string?>? getVariable = null)
    {
        StringBuilder text = new();
        SortedDictionary<int, (int Start, int Length)> stops = [];
        Parse(body, 0, false);
        List<(int, int)> ordered = [.. stops.Where(stop => stop.Key != 0).Select(stop => stop.Value)];
        ordered.Add(stops.TryGetValue(0, out var final) ? final : (text.Length, 0));
        return (text.ToString(), ordered);

        int Parse(string source, int i, bool nested)
        {
            while (i < source.Length)
            {
                char c = source[i];
                if (c == '\\' && i + 1 < source.Length && source[i + 1] is '$' or '}' or '\\')
                {
                    text.Append(source[i + 1]);
                    i += 2;
                }
                else if (c == '}' && nested)
                    return i + 1;
                else if (c == '$' && i + 1 < source.Length && (char.IsAsciiLetterOrDigit(source[i + 1]) || source[i + 1] == '_'))
                {
                    int end = i + 1;
                    while (end < source.Length && (char.IsAsciiDigit(source[i + 1]) ? char.IsAsciiDigit(source[end]) : char.IsAsciiLetterOrDigit(source[end]) || source[end] == '_'))
                        end++;
                    Insert(source[(i + 1)..end], () => { });
                    i = end;
                }
                else if (c == '$' && i + 1 < source.Length && source[i + 1] == '{')
                {
                    int end = i + 2;
                    while (end < source.Length && (char.IsAsciiLetterOrDigit(source[end]) || source[end] == '_'))
                        end++;
                    string name = source[(i + 2)..end];
                    if (end >= source.Length || name.Length == 0)
                    {
                        text.Append(c);
                        i++;
                    }
                    else if (source[end] == ':')
                    {
                        int next = end;
                        bool used = Insert(name, () => next = Parse(source, end + 1, true));
                        i = used ? next : SkipNested(source, end);
                    }
                    else if (source[end] == '|')
                    {
                        int close = source.IndexOf("|}", end, StringComparison.Ordinal);
                        close = close < 0 ? source.Length - 1 : close;
                        string first = source[(end + 1)..close].Split(',')[0];
                        Insert(name, () => text.Append(first));
                        i = Math.Min(source.Length, close + 2);
                    }
                    else
                    {
                        // "}" or a transformation, which is left out.
                        Insert(name, () => { });
                        i = SkipNested(source, end);
                    }
                }
                else
                {
                    text.Append(c);
                    i++;
                }
            }
            return i;
        }

        bool Insert(string name, Action placeholder)
        {
            if (!int.TryParse(name, out int number))
            {
                if (getVariable?.Invoke(name) is { } value)
                {
                    text.Append(value);
                    return false;
                }
                placeholder();
                return true;
            }
            int start = text.Length;
            if (stops.TryGetValue(number, out var existing))
            {
                // A repeated stop has the text of the first one.
                text.Append(text.ToString(existing.Start, existing.Length));
                return false;
            }
            placeholder();
            stops[number] = (start, text.Length - start);
            return true;
        }

        static int SkipNested(string source, int i)
        {
            for (int depth = 1; i < source.Length; i++)
            {
                if (source[i] == '\\')
                    i++;
                else if (source[i] == '{')
                    depth++;
                else if (source[i] == '}' && --depth == 0)
                    return i + 1;
            }
            return source.Length;
        }
    }
}
