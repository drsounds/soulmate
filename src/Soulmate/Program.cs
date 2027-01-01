using System.Text;
using DrSounds.Soulmate.Core.Concept.Project;
using DrSounds.Soulmate.Internal.Packages.Service.Updates;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>The command line, like that of VS Code: soulmate [paths] [-g file:line:column] [-n] [--user-data-dir folder] [--extensions-dir folder].</summary>
public sealed record CommandLine(IReadOnlyList<(string Path, TextPosition? Position)> Paths, bool NewWindow, string? UserData, string? Extensions)
{
    public static CommandLine Parse(IReadOnlyList<string> arguments)
    {
        List<(string, TextPosition?)> paths = [];
        bool newWindow = false, goTo = false;
        string? userData = null, extensions = null;
        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            string? Value(string name) => argument.StartsWith(name + "=") ? argument[(name.Length + 1)..] : argument == name && i + 1 < arguments.Count ? arguments[++i] : null;
            if (argument is "-n" or "--new-window")
                newWindow = true;
            else if (argument is "-g" or "--goto")
                goTo = true;
            else if (Value("--user-data-dir") is { } folder)
                userData = Path.GetFullPath(folder);
            else if (Value("--extensions-dir") is { } other)
                extensions = Path.GetFullPath(other);
            else if (!argument.StartsWith('-'))
            {
                (string path, TextPosition? position) = goTo ? SplitPosition(argument) : (argument, null);
                paths.Add((Path.GetFullPath(path), position));
            }
        }
        return new CommandLine(paths, newWindow, userData, extensions);
    }

    /// <summary>Splits "file:line:column". The colon after a drive letter is no separator.</summary>
    public static (string Path, TextPosition? Position) SplitPosition(string text)
    {
        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(text, @"^(.+?):(\d{1,8})(?::(\d{1,8}))?$");
        return match.Success ? (match.Groups[1].Value, new TextPosition(Math.Max(0, int.Parse(match.Groups[2].Value) - 1),
            match.Groups[3].Success ? Math.Max(0, int.Parse(match.Groups[3].Value) - 1) : 0)) : (text, null);
    }
}

public sealed class SoulmateApp : WFCApp
{
    private readonly CommandLine commandLine;
    private readonly AppPaths paths;

    public SoulmateApp(CommandLine commandLine)
    {
        this.commandLine = commandLine;
        paths = new AppPaths(commandLine.UserData, commandLine.Extensions);
        ProfileDirectory = Path.Combine(paths.UserData, "Layout");
    }

    /// <summary>The installer of a new version, which runs when the window has closed.</summary>
    internal string? PendingSetup { get; set; }

    public override bool InitInstance()
    {
        PackageService packages = new(paths);
        Services.Register(packages);
        Concepts.Register(new ProjectConcept());
        // Before the files of the plugins are in use.
        packages.ApplyPending();
        Plugins.Directories.Add(Path.Combine(AppContext.BaseDirectory, "Plugins"));
        Plugins.Directories.Add(paths.Plugins);
        Plugins.LoadPlugins();
        return true;
    }

    protected override WFCFrame CreateFrame() => new MainFrame(new Ide(paths), commandLine) { App = this };

    /// <summary>Creates the main window behind all others and almost transparent, for tests.</summary>
    public MainFrame CreateHiddenFrame()
    {
        InitInstance();
        return new(new Ide(paths), commandLine)
        {
            App = this, ShowInactive = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Opacity = 0.01
        };
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ApplicationConfiguration.Initialize();
        // The model posts to the thread of the user interface, which has no context before the first window.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        SoulmateApp app = new(CommandLine.Parse(arguments));
        app.Run();
        // It waits until this process has ended, and starts Soulmate again.
        if (app.PendingSetup is { } setup)
            System.Diagnostics.Process.Start(setup, "/S /UPDATE");
    }
}
