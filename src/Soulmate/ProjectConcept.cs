using DrSounds.WFC;
using System.Security;
using System.Text.Json;

namespace DrSounds.Soulmate.Core.Concept.Project;

/// <summary>A type offered by the New dialogs. Plugins may derive their own types.</summary>
public abstract class DocType(string title, string description, Icon? icon = null, string category = "General", string defaultFileName = "")
{
    public string Title { get; } = title;
    public string Description { get; } = description;
    public Icon? Icon { get; } = icon;
    public string Category { get; } = category;
    public string DefaultFileName { get; } = defaultFileName;
}

/// <summary>A file created as text, or by a WFC document template.</summary>
public class FileType(string title, string description, string extension, string content = "", string? languageId = null, Icon? icon = null,
    WFCDocTemplate? template = null, string category = "General", string? defaultFileName = null)
    : DocType(title, description, icon ?? template?.Icon, category, defaultFileName ?? "NewFile" + extension)
{
    public string Extension { get; } = extension;
    public string Content { get; } = content;
    public string? LanguageId { get; } = languageId;
    public WFCDocTemplate? Template { get; } = template;
    public virtual string CreateContent(string name) => Content;
}

/// <summary>A project template. Paths in its output are relative to the project folder.</summary>
public class ProjectType(string title, string description, Func<string, IReadOnlyDictionary<string, string>> createFiles, Icon? icon = null,
    string category = "General", string defaultFileName = "Project", string? startFile = null)
    : DocType(title, description, icon, category, defaultFileName)
{
    public virtual IReadOnlyDictionary<string, string> CreateFiles(string name) => createFiles(name);
    public virtual string? StartFile => startFile;
}

/// <summary>Catalog of built-in and plugin-contributed project and file templates.</summary>
public sealed class ProjectConcept : WFCConcept
{
    private readonly List<ProjectType> projects =
    [
        new("Empty Project", "An empty folder with VS Code settings.", _ => new Dictionary<string, string>()),
        new("C# Console", "A .NET console application.", name => new Dictionary<string, string>
        {
            [name + ".csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n",
            ["Program.cs"] = "Console.WriteLine(\"Hello, world!\");\n"
        }, category: "C#", defaultFileName: "ConsoleApp", startFile: "Program.cs"),
        new("Node.js", "A Node.js application.", name => new Dictionary<string, string>
        {
            ["package.json"] = "{\n  \"name\": " + JsonSerializer.Serialize(NodeName(name)) + ",\n  \"version\": \"1.0.0\",\n  \"private\": true,\n  \"scripts\": { \"start\": \"node index.js\" }\n}\n",
            ["index.js"] = "console.log('Hello, world!');\n"
        }, category: "JavaScript", defaultFileName: "NodeApp", startFile: "index.js"),
        new("Web Site", "A simple HTML, CSS, and JavaScript site.", name => new Dictionary<string, string>
        {
            ["index.html"] = "<!doctype html>\n<html lang=\"en\">\n<head>\n  <meta charset=\"utf-8\">\n  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n  <title>" + SecurityElement.Escape(name) + "</title>\n  <link rel=\"stylesheet\" href=\"style.css\">\n</head>\n<body>\n  <h1>Hello, world!</h1>\n  <script src=\"script.js\"></script>\n</body>\n</html>\n",
            ["style.css"] = "body {\n  font-family: sans-serif;\n}\n",
            ["script.js"] = ""
        }, category: "Web", defaultFileName: "WebSite", startFile: "index.html")
    ];
    private readonly List<FileType> files =
    [
        new("Text File", "An empty text file.", ".txt", languageId: "plaintext"),
        new("JSON File", "An empty JSON object.", ".json", "{\n}\n", "json"),
        new("Markdown File", "An empty Markdown document.", ".md", languageId: "markdown", defaultFileName: "README.md"),
        new("C# File", "An empty C# source file.", ".cs", languageId: "csharp", category: "C#", defaultFileName: "Class.cs"),
        new("JavaScript File", "An empty JavaScript source file.", ".js", languageId: "javascript", category: "Web", defaultFileName: "script.js"),
        new("TypeScript File", "An empty TypeScript source file.", ".ts", languageId: "typescript", category: "Web", defaultFileName: "script.ts"),
        new("HTML File", "A basic HTML page.", ".html", "<!doctype html>\n<html lang=\"en\">\n<head>\n  <meta charset=\"utf-8\">\n  <title>New page</title>\n</head>\n<body>\n</body>\n</html>\n", "html", category: "Web", defaultFileName: "index.html"),
        new("CSS File", "An empty stylesheet.", ".css", languageId: "css", category: "Web", defaultFileName: "style.css")
    ];

    public IReadOnlyList<ProjectType> ProjectTypes => projects.AsReadOnly();
    public IReadOnlyList<FileType> FileTypes => files.AsReadOnly();

    protected override void OnActivate(WFCAspectContext context) { }

    private static string NodeName(string name)
    {
        string normalized = new(name.ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '-').ToArray());
        return normalized.Trim('-', '_') is { Length: > 0 } result ? result : "node-app";
    }

    public void Register(ProjectType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (projects.Contains(type))
            throw new InvalidOperationException("The project type is already registered.");
        projects.Add(type);
    }

    public void Register(FileType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (files.Contains(type))
            throw new InvalidOperationException("The file type is already registered.");
        files.Add(type);
    }

    /// <summary>Registers a plugin's contribution for the lifetime of its aspect.</summary>
    public void Register(WFCAspectContext context, ProjectType type)
    {
        ArgumentNullException.ThrowIfNull(context);
        Register(type);
        context.OnUndo(() => projects.Remove(type));
    }

    /// <summary>Registers a plugin's type and WFC template for the lifetime of its aspect.</summary>
    public void Register(WFCAspectContext context, FileType type)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(type);
        if (files.Contains(type))
            throw new InvalidOperationException("The file type is already registered.");
        if (type.Template is { } template)
            context.AddDocTemplate(template);
        Register(type);
        context.OnUndo(() => files.Remove(type));
    }
}
