namespace Soulmate.Core;

/// <summary>A project is a plain folder with a .vscode folder.</summary>
public static class ProjectFolder
{
    /// <summary>Whether a text can be the name of a file or folder, also on Windows.</summary>
    public static bool IsValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')
            || name.Any(char.IsControl) || name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        string stem = name.Split('.')[0];
        return !new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Creates location/name with the files of a project (their text, by their path in the project), and returns its path.
    /// An existing folder must be empty.
    /// </summary>
    public static string Create(string location, string name, IReadOnlyDictionary<string, string> files)
    {
        if (!IsValidName(name))
            throw new ArgumentException($"\"{name}\" is not a valid name.");
        string directory = Path.GetFullPath(Path.Combine(location, name));
        if (Directory.Exists(directory))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"{directory} is a link, not an ordinary project folder.");
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                throw new IOException($"{directory} already exists and is not empty.");
        }

        Dictionary<string, string> all = new(StringComparer.OrdinalIgnoreCase)
        {
            [".vscode/settings.json"] = "{\n}\n",
            [".vscode/extensions.json"] = "{\n\t\"recommendations\": []\n}\n"
        };
        foreach ((string file, string text) in files)
            all[file.Replace('\\', '/')] = text;
        // All paths are checked before anything is written.
        (string Path, string Text)[] targets = [.. all.Select(entry => (Path.GetFullPath(entry.Key, directory), entry.Value))];
        string prefix = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (targets.FirstOrDefault(target => !target.Path.StartsWith(prefix, comparison)) is { Path: { } outside })
            throw new ArgumentException($"{outside} is outside the project.");
        foreach ((string path, string text) in targets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using StreamWriter writer = new(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
            writer.Write(text);
        }
        return directory;
    }
}
