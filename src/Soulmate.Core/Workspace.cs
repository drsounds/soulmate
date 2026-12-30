using System.Text.Json;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>A folder of a workspace.</summary>
public sealed record WorkspaceFolder(string Path, string Name)
{
    public string VSCodeDirectory => System.IO.Path.Combine(Path, ".vscode");
}

/// <summary>
/// The open folders: nothing, one folder, or a <c>.code-workspace</c> file of VS Code. Everything in the file that this class
/// does not know is kept when it is saved.
/// </summary>
public sealed class Workspace
{
    public const string FileExtension = ".code-workspace";
    private readonly List<WorkspaceFolder> folders = [];
    private JsonObject content = new();

    public IReadOnlyList<WorkspaceFolder> Folders => folders;

    /// <summary>The .code-workspace file, or null.</summary>
    public string? FilePath { get; private set; }

    public bool IsEmpty => folders.Count == 0 && FilePath is null;

    /// <summary>Whether the list of folders has changed since the file was read.</summary>
    public bool IsModified { get; private set; }

    public JsonObject Settings => content["settings"] as JsonObject ?? new JsonObject();

    /// <summary>A section of the workspace file, such as tasks, launch, or extensions.</summary>
    public JsonObject? GetSection(string name) => content[name] as JsonObject;

    public string Name => FilePath is not null ? $"{Path.GetFileNameWithoutExtension(FilePath)} (Workspace)"
        : folders.Count switch { 0 => "", 1 => folders[0].Name, _ => "Untitled (Workspace)" };

    public static Workspace Empty() => new();

    public static Workspace OpenFolder(string path)
    {
        Workspace workspace = new();
        workspace.AddFolder(path);
        workspace.IsModified = false;
        return workspace;
    }

    public static Workspace Load(string filePath)
    {
        filePath = Path.GetFullPath(filePath);
        Workspace workspace = new() { FilePath = filePath, content = Jsonc.ReadObject(filePath) };
        string directory = Path.GetDirectoryName(filePath)!;
        foreach (JsonNode folder in workspace.content["folders"].Items())
        {
            string? path = folder.GetString("path");
            if (path is null && Uri.TryCreate(folder.GetString("uri"), UriKind.Absolute, out Uri? uri) && uri.IsFile)
                path = uri.LocalPath;
            // Folders on other computers have a uri that only VS Code can open.
            if (path is null)
                continue;
            path = Normalize(Path.GetFullPath(path, directory));
            workspace.folders.Add(new WorkspaceFolder(path, folder.GetString("name") ?? FolderName(path)));
        }
        return workspace;
    }

    public WorkspaceFolder AddFolder(string path)
    {
        path = Normalize(Path.GetFullPath(path));
        if (folders.FirstOrDefault(folder => PathEquals(folder.Path, path)) is { } existing)
            return existing;
        WorkspaceFolder added = new(path, FolderName(path));
        folders.Add(added);
        IsModified = true;
        return added;
    }

    public void RemoveFolder(WorkspaceFolder folder)
    {
        if (folders.Remove(folder))
            IsModified = true;
    }

    /// <summary>Saves to the file that is open. Only the list of folders is written, so comments stay.</summary>
    public void Save()
    {
        if (FilePath is null)
            throw new InvalidOperationException("The workspace has no file.");
        File.WriteAllText(FilePath, Jsonc.SetProperty(File.ReadAllText(FilePath), "folders", FoldersFor(FilePath)));
        content = Jsonc.ReadObject(FilePath);
        IsModified = false;
    }

    /// <summary>
    /// Saves the workspace under another name, with folders relative to the new file, as "Save Workspace As" in VS Code does.
    /// </summary>
    public void SaveAs(string filePath)
    {
        filePath = Path.GetFullPath(filePath);
        string source = FilePath is not null && File.Exists(FilePath) ? File.ReadAllText(FilePath) : "{\n}\n";
        string text = Jsonc.SetProperty(source, "folders", FoldersFor(filePath));
        if (Jsonc.ParseObject(text)["settings"] is null)
            text = Jsonc.SetProperty(text, "settings", new JsonObject());
        File.WriteAllText(filePath, text);
        FilePath = filePath;
        content = Jsonc.ParseObject(text);
        IsModified = false;
    }

    /// <summary>Reads the settings and other sections again after the file has changed.</summary>
    public void Reload()
    {
        if (FilePath is null)
            return;
        Workspace changed = Load(FilePath);
        content = changed.content;
        folders.Clear();
        folders.AddRange(changed.folders);
        IsModified = false;
    }

    /// <summary>The innermost folder that contains a file.</summary>
    public WorkspaceFolder? GetFolder(string? filePath) => filePath is null ? null : folders
        .Where(folder => IsInside(folder.Path, filePath)).MaxBy(folder => folder.Path.Length);

    /// <summary>The path as VS Code shows it: relative to its folder, after the name of the folder if there are several.</summary>
    public string AsRelativePath(string filePath)
    {
        if (GetFolder(filePath) is not { } folder)
            return filePath;
        string relative = Path.GetRelativePath(folder.Path, filePath);
        return folders.Count > 1 ? Path.Combine(folder.Name, relative) : relative;
    }

    public static bool IsInside(string folder, string path) => PathEquals(folder, path)
        || path.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static bool PathEquals(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private JsonArray FoldersFor(string filePath)
    {
        string oldDirectory = Path.GetDirectoryName(FilePath ?? filePath)!, directory = Path.GetDirectoryName(filePath)!;
        JsonNode[] previous = content["folders"].Items().ToArray();
        JsonArray result = [];
        // Remote folders are not in the list, but must not get lost.
        foreach (JsonNode remote in previous.Where(node => node.GetString("path") is null
            && !(Uri.TryCreate(node.GetString("uri"), UriKind.Absolute, out Uri? uri) && uri.IsFile)))
            result.Add(remote.DeepClone());
        foreach (WorkspaceFolder folder in folders)
        {
            JsonObject entry = previous.OfType<JsonObject>().FirstOrDefault(node => node.GetString("path") is { } path
                && PathEquals(Normalize(Path.GetFullPath(path, oldDirectory)), folder.Path))?.DeepClone() as JsonObject ?? new JsonObject();
            entry.Remove("uri");
            // Another drive cannot be relative. VS Code writes slashes in relative paths on all systems.
            string relative = Path.GetRelativePath(directory, folder.Path);
            entry["path"] = Path.IsPathRooted(relative) ? relative : relative.Replace('\\', '/');
            if (folder.Name != FolderName(folder.Path))
                entry["name"] = folder.Name;
            result.Add(entry);
        }
        return result;
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path);

    private static string FolderName(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;
}
