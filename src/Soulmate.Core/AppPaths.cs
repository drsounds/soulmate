namespace Soulmate.Core;

/// <summary>Where the application keeps its files, and finds those that come with it.</summary>
public sealed class AppPaths
{
    /// <param name="userData">The folder of --user-data-dir, or null for the usual one.</param>
    /// <param name="extensions">The folder of --extensions-dir, or null.</param>
    public AppPaths(string? userData = null, string? extensions = null)
    {
        UserData = Path.GetFullPath(userData ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Soulmate"));
        Extensions = Path.GetFullPath(extensions ?? (userData is not null ? Path.Combine(userData, "extensions") : Path.Combine(Home, ".soulmate", "extensions")));
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string UserData { get; }
    public string Extensions { get; }
    public string SettingsFile => Path.Combine(UserData, "User", "settings.json");
    public string KeybindingsFile => Path.Combine(UserData, "User", "keybindings.json");
    public string SnippetsDirectory => Path.Combine(UserData, "User", "snippets");
    /// <summary>The plugins of the user: .dll files that extend the window.</summary>
    public string Plugins => Path.Combine(UserData, "Plugins");
    public string StateFile => Path.Combine(UserData, "state.json");
    /// <summary>The extensions of VSCodium. Their themes and grammars are also used here.</summary>
    public static string VSCodiumUserExtensions => Path.Combine(Home, ".vscode-oss", "extensions");

    /// <summary>The built-in extensions of VSCodium: those that come with the application, or those of an installed VSCodium.</summary>
    public static string? FindBuiltInExtensions(string? configured = null)
    {
        string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VSCodium");
        string shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VSCodium");
        IEnumerable<string> roots = [configured ?? "", Path.Combine(AppContext.BaseDirectory, "vscodium"), programs, shared];
        return roots.Where(root => root.Length > 0)
            .SelectMany(root => new[] { Path.Combine(root, "extensions"), Path.Combine(root, "resources", "app", "extensions") })
            .FirstOrDefault(path => Directory.Exists(Path.Combine(path, "theme-defaults")));
    }

    /// <summary>Deno: the configured one, the one that comes with the application, or the one on the PATH.</summary>
    public static string? FindDeno(string? configured = null)
    {
        IEnumerable<string> candidates = [configured ?? "", Path.Combine(AppContext.BaseDirectory, "deno", "deno.exe"),
            Path.Combine(Home, ".deno", "bin", "deno.exe"),
            .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(folder => Path.Combine(folder.Trim('"'), "deno.exe"))];
        return candidates.FirstOrDefault(File.Exists);
    }
}
