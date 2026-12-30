using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Soulmate.Core;

/// <summary>Glob patterns with the rules of VS Code: *, **, ?, {a,b}, and [a-z].</summary>
public static class Glob
{
    private static readonly ConcurrentDictionary<string, Regex> Cache = new();

    /// <param name="pattern">The pattern.</param>
    /// <param name="path">A path relative to the folder.</param>
    public static bool IsMatch(string pattern, string path) =>
        Cache.GetOrAdd(pattern, Compile).IsMatch(path.Replace('\\', '/').TrimStart('/'));

    /// <summary>Matches a file association, where a pattern without a slash is for the file name alone.</summary>
    public static bool IsFileMatch(string pattern, string path)
    {
        path = path.Replace('\\', '/');
        return pattern.Contains('/') ? IsMatch(pattern.TrimStart('/'), path) || IsMatch("**/" + pattern.TrimStart('/'), path)
            : IsMatch(pattern, path[(path.LastIndexOf('/') + 1)..]);
    }

    private static Regex Compile(string pattern)
    {
        StringBuilder regex = new("^");
        int braces = 0;
        pattern = pattern.Replace('\\', '/').TrimStart('/');
        if (pattern.StartsWith("./"))
            pattern = pattern[2..];
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            switch (c)
            {
                case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                    i++;
                    bool atStart = i < 2 || pattern[i - 2] is '/' or '{' or ',';
                    if (atStart && i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        regex.Append("(?:[^/]+/)*");
                    }
                    else
                        regex.Append(".*");
                    break;
                case '*': regex.Append("[^/]*"); break;
                case '?': regex.Append("[^/]"); break;
                case '{': braces++; regex.Append("(?:"); break;
                case '}' when braces > 0: braces--; regex.Append(')'); break;
                case ',' when braces > 0: regex.Append('|'); break;
                case '[' when pattern.IndexOf(']', i + 1) is var end and > 0:
                    string set = pattern[(i + 1)..end];
                    regex.Append('[').Append(set.StartsWith('!') ? "^" + Escape(set[1..]) : Escape(set)).Append(']');
                    i = end;
                    break;
                default: regex.Append(Regex.Escape(c.ToString())); break;
            }
        }
        while (braces-- > 0)
            regex.Append(')');
        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        static string Escape(string set) => set.Replace("\\", "\\\\").Replace("[", "\\[");
    }
}
