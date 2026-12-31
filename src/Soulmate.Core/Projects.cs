namespace Soulmate.Core;

/// <summary>A project is a plain folder with a .vscode folder.</summary>
public static class ProjectFolder
{
    /// <summary>Whether a text can be the name of a file or folder, also on Windows.</summary>
    public static bool IsValidName(string name) => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && !name.EndsWith('.') && !name.EndsWith(' ')
        && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    /// <summary>
    /// Creates location/name with the files of a project (their text, by their path in the project), and returns its path.
    /// An existing folder must be empty.
    /// </summary>
    public static string Create(string location, string name, IReadOnlyDictionary<string, string> files)
    {
        if (!IsValidName(name))
            throw new ArgumentException($"\"{name}\" is not a valid name.");
        string directory = Path.GetFullPath(Path.Combine(location, name));
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException($"{directory} already exists and is not empty.");

        Dictionary<string, string> all = new(StringComparer.OrdinalIgnoreCase)
        {
            [".vscode/settings.json"] = "{\n}\n",
            [".vscode/extensions.json"] = "{\n\t\"recommendations\": []\n}\n"
        };
        foreach ((string file, string text) in files)
            all[file.Replace('\\', '/')] = text;
        // All paths are checked before anything is written.
        (string Path, string Text)[] targets = [.. all.Select(entry => (Path.GetFullPath(entry.Key, directory), entry.Value))];
        if (targets.FirstOrDefault(target => !Workspace.IsInside(directory, target.Path)) is { Path: { } outside })
            throw new ArgumentException($"{outside} is outside the project.");
        foreach ((string path, string text) in targets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return directory;
    }
}
