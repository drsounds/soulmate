using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Soulmate.Core;

/// <summary>The rules of the .gitignore files of a folder.</summary>
public sealed class GitIgnore
{
    private readonly record struct Rule(string Directory, string Pattern, bool Negated, bool DirectoryOnly);
    private readonly List<Rule> rules = [];

    /// <param name="relativeDirectory">The folder of the file, relative to the root, with slashes.</param>
    /// <param name="lines">The lines of the file.</param>
    public void Add(string relativeDirectory, IEnumerable<string> lines)
    {
        foreach (string raw in lines)
        {
            string line = raw.TrimEnd();
            if (line.Length == 0 || line[0] == '#')
                continue;
            bool negated = line[0] == '!';
            if (negated || line.StartsWith('\\'))
                line = line[1..];
            bool directoryOnly = line.EndsWith('/');
            line = line.TrimEnd('/');
            if (line.Length == 0)
                continue;
            // A slash in the middle ties the pattern to the folder of the file.
            string pattern = line.Contains('/') ? line.TrimStart('/') : "**/" + line;
            rules.Add(new Rule(relativeDirectory, pattern, negated, directoryOnly));
        }
    }

    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        bool ignored = false;
        foreach (Rule rule in rules)
        {
            if (rule.DirectoryOnly && !isDirectory)
                continue;
            string path = relativePath;
            if (rule.Directory.Length > 0)
            {
                if (!path.StartsWith(rule.Directory + "/", StringComparison.OrdinalIgnoreCase))
                    continue;
                path = path[(rule.Directory.Length + 1)..];
            }
            if (Glob.IsMatch(rule.Pattern, path))
                ignored = !rule.Negated;
        }
        return ignored;
    }
}

/// <summary>Lists the files of a workspace without those that files.exclude, search.exclude, and .gitignore leave out.</summary>
public static class FileIndex
{
    public static bool IsExcluded(JsonNode? setting, string relativePath)
    {
        foreach ((string pattern, JsonNode? value) in setting as JsonObject ?? new JsonObject())
        {
            // A condition such as { "when": "$(basename).ts" } is not supported, so the file stays visible.
            if (value.AsBool() == true && Glob.IsMatch(pattern, relativePath))
                return true;
        }
        return false;
    }

    public static IEnumerable<string> Enumerate(Workspace workspace, SettingsService settings, CancellationToken cancellation = default, bool useIgnoreFiles = true)
    {
        foreach (WorkspaceFolder folder in workspace.Folders.ToArray())
        {
            JsonNode? files = settings.Get("files.exclude", folder.Path), search = settings.Get("search.exclude", folder.Path);
            GitIgnore ignore = new();
            Stack<string> directories = new([folder.Path]);
            while (directories.TryPop(out string? directory))
            {
                cancellation.ThrowIfCancellationRequested();
                string relativeDirectory = directory == folder.Path ? "" : Path.GetRelativePath(folder.Path, directory).Replace('\\', '/');
                FileSystemInfo[] entries;
                try
                {
                    string ignoreFile = Path.Combine(directory, ".gitignore");
                    if (useIgnoreFiles && File.Exists(ignoreFile))
                        ignore.Add(relativeDirectory, File.ReadLines(ignoreFile));
                    entries = new DirectoryInfo(directory).GetFileSystemInfos();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (FileSystemInfo entry in entries)
                {
                    bool isDirectory = entry is DirectoryInfo;
                    string relative = relativeDirectory.Length == 0 ? entry.Name : $"{relativeDirectory}/{entry.Name}";
                    if (IsExcluded(files, relative) || IsExcluded(search, relative) || useIgnoreFiles && ignore.IsIgnored(relative, isDirectory))
                        continue;
                    if (!isDirectory)
                        yield return entry.FullName;
                    // Links can lead back to a folder above.
                    else if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        directories.Push(entry.FullName);
                }
            }
        }
    }
}

public sealed record SearchMatch(string Path, int Line, int Column, int Length, string Text);

public sealed record SearchQuery(string Text, bool IsRegex, bool MatchCase, bool WholeWord, string Include)
{
    /// <exception cref="ArgumentException">The regular expression is not valid.</exception>
    public Regex CreateRegex()
    {
        string pattern = IsRegex ? Text : Regex.Escape(Text);
        if (WholeWord)
            pattern = $@"\b(?:{pattern})\b";
        return new Regex(pattern, (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }

    public IEnumerable<SearchMatch> Search(string path, Regex regex)
    {
        if (new FileInfo(path) is not { Exists: true, Length: < 20 << 20 })
            yield break;
        TextFile file;
        try
        {
            file = TextFile.Load(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            yield break;
        }
        foreach (SearchMatch match in Search(path, file.Text, regex))
            yield return match;
    }

    public static IEnumerable<SearchMatch> Search(string path, string text, Regex regex)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            foreach (Match match in regex.Matches(line))
            {
                if (match.Length > 0)
                    yield return new SearchMatch(path, i, match.Index, match.Length, line);
            }
        }
    }

    public bool Includes(string relativePath) => string.IsNullOrWhiteSpace(Include) || Include.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(pattern => Glob.IsFileMatch(pattern, relativePath) || Glob.IsMatch(pattern.TrimEnd('/') + "/**", relativePath));
}

/// <summary>Finds names by some of their letters, as Quick Open does.</summary>
public static class FuzzyMatch
{
    /// <summary>Rates how well a text fits, or returns -1. Higher is better.</summary>
    public static int Score(string query, string text)
    {
        if (query.Length == 0)
            return 0;
        int whole = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (whole >= 0)
            return 1000 - Math.Min(whole, 300) - Math.Min(text.Length, 300) + (IsStart(text, whole) ? 300 : 0) + (text.Length == query.Length ? 500 : 0);
        int score = 0, position = 0;
        foreach (char c in query)
        {
            if (char.IsWhiteSpace(c))
                continue;
            int found = text.IndexOf(c.ToString(), position, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                return -1;
            score += found == position && position > 0 ? 8 : IsStart(text, found) ? 6 : 1;
            position = found + 1;
        }
        return Math.Max(0, score - text.Length / 20);
    }

    private static bool IsStart(string text, int index) => index == 0 || !char.IsLetterOrDigit(text[index - 1])
        || char.IsUpper(text[index]) && char.IsLower(text[index - 1]);
}
