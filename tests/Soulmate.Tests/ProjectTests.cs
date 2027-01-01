using System.Text.Json;
using System.Text.Json.Nodes;
using Soulmate.Core;

namespace Soulmate.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("soulmate-project-tests-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    private static Dictionary<string, string> Files(string path) => new() { [path] = "text" };

    [Fact]
    public void CreatesAFolderWithVSCodeFiles()
    {
        string directory = ProjectFolder.Create(root, "App", Files("src/main.js"));

        Assert.Equal("text", File.ReadAllText(Path.Combine(directory, "src", "main.js")));
        Assert.Empty(Jsonc.ReadObject(Path.Combine(directory, ".vscode", "settings.json")));
        Assert.True(File.Exists(Path.Combine(directory, ".vscode", "extensions.json")));
    }

    [Fact]
    public void DoesNotOverwriteOrWriteOutside()
    {
        Assert.Throws<ArgumentException>(() => ProjectFolder.Create(root, "..", new Dictionary<string, string>()));
        Assert.Throws<ArgumentException>(() => ProjectFolder.Create(root, "a/b", new Dictionary<string, string>()));
        Assert.Throws<ArgumentException>(() => ProjectFolder.Create(root, "App", Files("../outside.txt")));
        if (!OperatingSystem.IsWindows())
            Assert.Throws<ArgumentException>(() => ProjectFolder.Create(root, "App", Files("../app/outside.txt")));
        Assert.Throws<ArgumentException>(() => ProjectFolder.Create(root, "CON.txt", new Dictionary<string, string>()));
        Assert.Throws<ArgumentException>(() => ProjectFolder.Create(root, "App", Files(".")));
        Assert.False(Directory.Exists(Path.Combine(root, "App")));
        ProjectFolder.Create(root, "App", new Dictionary<string, string>());
        Assert.Throws<IOException>(() => ProjectFolder.Create(root, "App", new Dictionary<string, string>()));
    }

    [Fact]
    public void SettingsFileKeepsCommentsAndOtherValues()
    {
        string path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, "{\n    // Kept\n    \"editor.tabSize\": 2,\n    \"editor.wordWrap\": \"on\"\n}\n");
        JsonSettingsFile file = new(path);

        file.Set("editor.tabSize", 2);
        Assert.False(file.IsModified);
        file.Set("editor.wordWrap", null);
        file.Set("editor.fontSize", 16);
        file.Save();

        string text = File.ReadAllText(path);
        Assert.Contains("// Kept", text);
        Assert.DoesNotContain("wordWrap", text);
        Assert.Equal(16, new JsonSettingsFile(path).Get("editor.fontSize").AsInt());
        Assert.False(file.IsModified);
    }

    [Fact]
    public void SettingsFileThatIsNotValidIsNotRead()
    {
        string path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, "{ not json");
        Assert.ThrowsAny<JsonException>(() => new JsonSettingsFile(path));
        File.WriteAllText(path, "null");
        Assert.ThrowsAny<JsonException>(() => new JsonSettingsFile(path));
        Assert.Equal("null", File.ReadAllText(path));
    }

    [Fact]
    public void CatalogDescribesDefaults()
    {
        IReadOnlyList<SettingDescription> catalog = SettingsCatalog.Build([]);

        Assert.Equal("boolean", catalog.Single(item => item.Name == "editor.folding").Type);
        Assert.Contains("relative", catalog.Single(item => item.Name == "editor.lineNumbers").Choices);
    }

    [Fact]
    public void ColorSchemesAreSavedAsExtensions()
    {
        ColorScheme scheme = new() { Name = "My Dark", IsDark = true };
        scheme.Colors["editor.background"] = "#101010";
        ColorSchemes.Save(root, scheme);

        ExtensionInfo extension = ExtensionInfo.TryLoad(Path.Combine(root, "soulmate-user.my-dark-1.0.0"))!;
        Assert.True(ColorSchemes.IsUserScheme(extension));
        Assert.Equal("My Dark", extension.DisplayName);
        scheme.Name = "my-dark";
        Assert.Throws<ArgumentException>(() => ColorSchemes.Save(root, scheme));
        scheme.Colors["editor.background"] = "red";
        Assert.Throws<ArgumentException>(() => ColorSchemes.Save(root, scheme));
    }

    [Fact]
    public void ImportsAColorTheme()
    {
        string path = Path.Combine(root, "night-color-theme.json");
        File.WriteAllText(path, """{ "colors": { "editor.background": "#000000" }, "tokenColors": [] }""");

        ColorScheme scheme = ColorSchemes.Import(Path.Combine(root, "extensions"), path);

        Assert.Equal("night", scheme.Name);
        Assert.True(scheme.IsDark);
    }

    [Fact]
    public void DoesNotOverwriteAnUnrelatedExtensionDirectory()
    {
        string directory = Directory.CreateDirectory(Path.Combine(root, "soulmate-user.custom-1.0.0")).FullName;
        File.WriteAllText(Path.Combine(directory, "package.json"), "not a package");
        Assert.Throws<IOException>(() => ColorSchemes.Save(root, new ColorScheme { Name = "Custom" }));
        Assert.Equal("not a package", File.ReadAllText(Path.Combine(directory, "package.json")));
    }
}
