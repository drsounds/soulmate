using Soulmate.Core;

namespace Soulmate;

/// <summary>Notices when other programs change files of the workspace.</summary>
internal sealed class WorkspaceWatcher(Ide ide) : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly Dictionary<string, string> changes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();
    private bool scheduled;

    /// <summary>Paths with "created", "changed", or "deleted". An empty list means that too much has changed to say what.</summary>
    public event Action<IReadOnlyDictionary<string, string>>? Changed;

    public void Watch(Workspace workspace)
    {
        Dispose();
        foreach (WorkspaceFolder folder in workspace.Folders.Where(folder => Directory.Exists(folder.Path)))
        {
            FileSystemWatcher watcher = new(folder.Path) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
            watcher.Created += (_, e) => Add(e.FullPath, "created");
            watcher.Changed += (_, e) => Add(e.FullPath, "changed");
            watcher.Deleted += (_, e) => Add(e.FullPath, "deleted");
            watcher.Renamed += (_, e) =>
            {
                Add(e.OldFullPath, "deleted");
                Add(e.FullPath, "created");
            };
            watcher.Error += (_, _) => Add(null, "");
            try
            {
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException)
            {
                watcher.Dispose();
                ide.Write("Soulmate", $"Changes in {folder.Path} cannot be watched: {exception.Message}");
            }
        }
    }

    private void Add(string? path, string type)
    {
        // These change all the time, and nothing here depends on them.
        if (path is not null && (path.Contains(@"\.git\") || path.Contains(@"\node_modules\")))
            return;
        lock (gate)
        {
            if (path is not null)
                changes[path] = type == "changed" && changes.GetValueOrDefault(path) == "created" ? "created" : type;
            if (scheduled)
                return;
            scheduled = true;
        }
        _ = Task.Delay(250).ContinueWith(_ => ide.Post(() =>
        {
            Dictionary<string, string> found;
            lock (gate)
            {
                scheduled = false;
                found = new(changes, StringComparer.OrdinalIgnoreCase);
                changes.Clear();
            }
            Changed?.Invoke(found);
        }), TaskScheduler.Default);
    }

    public void Dispose()
    {
        foreach (FileSystemWatcher watcher in watchers)
            watcher.Dispose();
        watchers.Clear();
    }
}
