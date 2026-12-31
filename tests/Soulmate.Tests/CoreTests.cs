using System.Drawing;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Soulmate.Core;
using TextMateSharp.Grammars;

namespace Soulmate.Tests;

public class JsoncTests
{
    [Fact]
    public void ReadsCommentsAndTrailingCommas() =>
        Assert.Equal(2, Jsonc.ParseObject("{ // one\n \"a\": [1, 2,], /* two */ }")["a"].Items().Count());

    [Theory]
    [InlineData("", "a", "{\"a\":1}")]
    [InlineData("{}", "a", "{\"a\":1}")]
    [InlineData("{ \"a\": 5 }", "a", "{\"a\":1}")]
    [InlineData("{ \"b\": { \"a\": 5 }, }", "a", "{\"b\":{\"a\":5},\"a\":1}")]
    [InlineData("{\n  \"b\": \"å\", // comment\n  \"a\": 5\n}", "a", "{\"b\":\"å\",\"a\":1}")]
    public void SetsAProperty(string text, string name, string expected)
    {
        string result = Jsonc.SetProperty(text, name, 1);
        Assert.Equal(JsonNode.Parse(expected)!.ToJsonString(), Jsonc.ParseObject(result).ToJsonString());
        Assert.Equal(text.Contains("comment"), result.Contains("// comment"));
    }

    [Theory]
    [InlineData("{ \"a\": 1, \"b\": 2 }", "{\"b\":2}")]
    [InlineData("{ \"b\": 2, \"a\": 1 }", "{\"b\":2}")]
    [InlineData("{ \"a\": 1 }", "{}")]
    [InlineData("{ \"b\": 1 }", "{\"b\":1}")]
    public void RemovesAProperty(string text, string expected) =>
        Assert.Equal(expected, Jsonc.ParseObject(Jsonc.SetProperty(text, "a", null, true)).ToJsonString());
}

public class GlobTests
{
    [Theory]
    [InlineData("**/node_modules", "a/b/node_modules", true)]
    [InlineData("**/node_modules", "node_modules", true)]
    [InlineData("**/node_modules", "my_node_modules", false)]
    [InlineData("**/*.{ts,js}", "src/a.js", true)]
    [InlineData("*.ts", "src/a.ts", false)]
    [InlineData("src/**", "src/a/b.txt", true)]
    [InlineData("**/[a-c]?.txt", "x/b1.txt", true)]
    [InlineData("**/[!a-c]?.txt", "x/b1.txt", false)]
    public void Matches(string pattern, string path, bool expected) => Assert.Equal(expected, Glob.IsMatch(pattern, path));
}

public class WorkspaceTests
{
    [Fact]
    public void KeepsEverythingWhenSavedElsewhere()
    {
        using TemporaryFolder root = new();
        Directory.CreateDirectory(Path.Combine(root.Path, "one"));
        Directory.CreateDirectory(Path.Combine(root.Path, "two"));
        string file = root.Write("a.code-workspace", """
            {
                // A comment
                "folders": [{ "path": "one", "name": "First", "custom": 1 }, { "uri": "vscode-remote://ssh/x", "name": "Remote" }],
                "settings": { "editor.tabSize": 3 },
                "extensions": { "recommendations": ["a.b"] },
            }
            """);
        Workspace workspace = Workspace.Load(file);
        Assert.Equal("First", Assert.Single(workspace.Folders).Name);
        Assert.Equal("a (Workspace)", workspace.Name);
        workspace.AddFolder(Path.Combine(root.Path, "two"));
        Assert.True(workspace.IsModified);

        string target = Path.Combine(root.Path, "sub", "b.code-workspace");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        workspace.SaveAs(target);
        string text = File.ReadAllText(target);
        JsonObject json = Jsonc.ParseObject(text);
        Assert.Contains("// A comment", text);
        Assert.Equal(3, json["folders"].Items().Count());
        Assert.Contains(json["folders"].Items(), item => item.GetString("path") == "../one" && item["custom"].AsInt() == 1 && item.GetString("name") == "First");
        Assert.Contains(json["folders"].Items(), item => item.GetString("uri") == "vscode-remote://ssh/x");
        Assert.Equal(3, json["settings"].Get("editor.tabSize").AsInt());
        Assert.NotNull(json["extensions"]);
        Workspace again = Workspace.Load(target);
        Assert.Equal(workspace.Folders.Select(folder => folder.Path), again.Folders.Select(folder => folder.Path));
        Assert.False(workspace.IsModified);
    }

    [Fact]
    public void SavesAFolderAsAWorkspace()
    {
        using TemporaryFolder root = new();
        Workspace workspace = Workspace.OpenFolder(root.Path);
        string file = Path.Combine(root.Path, "x.code-workspace");
        workspace.SaveAs(file);
        Assert.Equal(".", Jsonc.ReadObject(file)["folders"].Items().Single().GetString("path"));
        Assert.Equal(root.Path, Workspace.Load(file).Folders.Single().Path);
    }
}

public class SettingsTests
{
    [Fact]
    public void LayersOverrideEachOther()
    {
        using TemporaryFolder root = new();
        string user = root.Write("user/settings.json", """{ "editor.tabSize": 2, "files.exclude": { "**/a": true }, "[python]": { "editor.tabSize": 8 } }""");
        root.Write("work/.vscode/settings.json", """{ "editor.tabSize": 6, "files.exclude": { "**/b": true }, "soulmate.languageServers": { "evil": {} } }""");
        SettingsService settings = new(user);
        Workspace workspace = Workspace.OpenFolder(Path.Combine(root.Path, "work"));
        settings.Load(workspace);
        string file = Path.Combine(root.Path, "work", "x.py");
        Assert.Equal(6, settings.GetInt("editor.tabSize", 0, file));
        Assert.Equal(8, settings.GetInt("editor.tabSize", 0, file, "python"));
        JsonObject exclude = (JsonObject)settings.Get("files.exclude", file)!;
        Assert.True(exclude.ContainsKey("**/a") && exclude.ContainsKey("**/b") && exclude.ContainsKey("**/.git"));
        // A folder must not be able to start programs.
        Assert.Empty((JsonObject)settings.Get("soulmate.languageServers", file)!);
        Assert.Empty((JsonObject)settings.GetAll()["soulmate.languageServers"]!);

        settings.Set("editor.tabSize", 7, SettingsTarget.Workspace);
        Assert.Equal(7, settings.GetInt("editor.tabSize", 0, file));
        settings.Set("editor.tabSize", null, SettingsTarget.Workspace);
        Assert.Equal(2, settings.GetInt("editor.tabSize", 0, file));
        Assert.Equal(2, settings.GetSection("editor").Get("tabSize").AsInt());
    }
}

public class WhenClauseTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("editorTextFocus && !readonly", true)]
    [InlineData("editorLangId == 'json' || editorLangId == css", true)]
    [InlineData("editorLangId =~ /^(html|CSS)$/i && (missing || editorTextFocus)", true)]
    [InlineData("editorLangId != css", false)]
    [InlineData("missing", false)]
    public void Evaluates(string clause, bool expected) => Assert.Equal(expected, WhenClause.Evaluate(clause,
        name => name switch { "editorTextFocus" => true, "editorLangId" => "css", _ => null }));
}

public class SnippetTests
{
    [Fact]
    public void ExpandsStopsAndVariables()
    {
        var (text, stops) = Snippet.Expand("for (${1:item} of ${2:list}) {\n\t$1;$0\n} ${TM_FILENAME} \\$x ${3|a,b|}", name => name == "TM_FILENAME" ? "f.js" : null);
        Assert.Equal("for (item of list) {\n\titem;\n} f.js $x a", text);
        Assert.Equal([(5, 4), (13, 4), (text.Length - 1, 1), (27, 0)], stops);
    }
}

public class TaskTests
{
    [Fact]
    public void ReadsTasksAndLaunchConfigurations()
    {
        using TemporaryFolder root = new();
        root.Write(".vscode/tasks.json", """
            { "version": "2.0.0", "tasks": [
                { "label": "build", "type": "shell", "command": "echo", "args": ["${workspaceFolder}", "a b"], "group": { "kind": "build", "isDefault": true }, "problemMatcher": "$msCompile" },
                { "label": "run", "type": "process", "command": "x", "windows": { "command": "win.exe" }, "options": { "cwd": "${workspaceFolder}/sub", "env": { "A": "${input:v}" } } } ] }
            """);
        root.Write("package.json", """{ "scripts": { "test": "x" } }""");
        root.Write(".vscode/launch.json", """{ "configurations": [ { "name": "Node", "type": "node", "request": "launch", "program": "${workspaceFolder}/a.js", "args": ["1"] }, { "name": "Attach", "type": "node", "request": "attach" } ] }""");
        Workspace workspace = Workspace.OpenFolder(root.Path);
        IReadOnlyList<TaskInfo> tasks = TaskInfo.Load(workspace);
        Assert.Equal(["build", "run", "npm: test"], tasks.Select(task => task.Label));
        Assert.True(tasks[0].IsDefault);
        VariableResolver variables = new() { Folder = workspace.Folders[0], Workspace = workspace, GetInput = _ => "asked" };
        Assert.Equal($"echo {root.Path} 'a b'; exit $LASTEXITCODE", tasks[0].CreateStartInfo(variables).ArgumentList[^1]);
        var run = tasks[1].CreateStartInfo(variables);
        Assert.Equal(("win.exe", Path.Combine(root.Path, "sub"), "asked"), (run.FileName, run.WorkingDirectory, run.Environment["A"]));

        IReadOnlyList<LaunchInfo> launches = LaunchInfo.Load(workspace);
        Assert.Equal([root.Path + "/a.js", "1"], launches[0].CreateStart(variables).Process!.ArgumentList);
        Assert.Throws<NotSupportedException>(() => launches[1].CreateStart(variables));
    }

    [Theory]
    [InlineData("$msCompile", @"C:\a\b.cs(3,7): error CS1002: ; expected [C:\a\a.csproj]", "b.cs", 2, 6, "; expected")]
    [InlineData("$tsc", "src/x.ts(10,5): error TS2322: Type 'a' is bad.", "x.ts", 9, 4, "Type 'a' is bad.")]
    [InlineData("$gcc", "main.c:4:2: warning: unused", "main.c", 3, 1, "unused")]
    public void FindsProblems(string matcher, string line, string file, int row, int column, string message)
    {
        TaskInfo task = new("t", new WorkspaceFolder(@"C:\a", "a"), new JsonObject { ["problemMatcher"] = matcher });
        var found = Assert.Single(ProblemMatcher.Create(task, new VariableResolver())).Read("\x1b[31m" + line + "\x1b[0m");
        Assert.NotNull(found);
        Assert.Equal(file, Path.GetFileName(found.Value.Path));
        Assert.Equal((new TextPosition(row, column), message), (found.Value.Problem.Range.Start, found.Value.Problem.Message));
    }

    [Fact]
    public void FindsProblemsOverSeveralLines()
    {
        TaskInfo task = new("t", null, new JsonObject { ["problemMatcher"] = "$eslint-stylish" });
        ProblemMatcher matcher = ProblemMatcher.Create(task, new VariableResolver())[0];
        Assert.Null(matcher.Read(@"C:\a\x.js"));
        Assert.Equal(1, matcher.Read("  2:4  error  Bad thing  no-bad")!.Value.Problem.Range.Start.Line);
        Assert.Equal(ProblemSeverity.Warning, matcher.Read("  3:4  warning  Worse  no-worse")!.Value.Problem.Severity);
    }
}

public class LspTests
{
    [Theory]
    [InlineData(@"C:\a b\å#.txt", "file:///c%3A/a%20b/%C3%A5%23.txt")]
    [InlineData(@"\\server\share\x.txt", "file://server/share/x.txt")]
    public void ConvertsPaths(string path, string uri)
    {
        Assert.Equal(uri, Lsp.ToUri(path));
        Assert.Equal(path, Lsp.ToPath(uri));
    }

    [Fact]
    public void AppliesEdits()
    {
        TextRange At(int l1, int c1, int l2, int c2) => new(new(l1, c1), new(l2, c2));
        Assert.Equal("xyA\r\nCd!", Lsp.Apply("ab\r\ncd", [new(At(0, 0, 0, 0), "x"), new(At(0, 0, 0, 0), "y"), new(At(0, 0, 0, 2), "A"),
            new(At(1, 0, 1, 1), "C"), new(At(5, 0, 5, 0), "!")]));
    }
}

public class ExtensionTests
{
    [Fact]
    public void InstallsAndRemovesAVsix()
    {
        using TemporaryFolder root = new();
        string vsix = CreateVsix(root, "extension/package.json", """{ "name": "Demo", "publisher": "Me", "version": "1.2.3", "displayName": "%name%" }""",
            "extension/package.nls.json", """{ "name": "Shown" }""");
        ExtensionStore store = new(Path.Combine(root.Path, "ext"));
        ExtensionInfo extension = store.Install(vsix);
        Assert.Equal(("me.demo", "Shown"), (extension.Id, extension.DisplayName));
        store.Install(vsix);
        store.Scan(null);
        Assert.Single(store.Extensions);
        store.Uninstall("me.demo");
        store.Scan(null);
        Assert.Empty(store.Extensions);
    }

    [Fact]
    public void RefusesPathsOutsideOfTheExtension()
    {
        using TemporaryFolder root = new();
        string vsix = CreateVsix(root, "extension/package.json", """{ "name": "a", "publisher": "b", "version": "1" }""", "extension/../../evil.txt", "x");
        ExtensionStore store = new(Path.Combine(root.Path, "ext"));
        Assert.Throws<InvalidDataException>(() => store.Install(vsix));
        Assert.False(File.Exists(Path.Combine(root.Path, "evil.txt")));
        Assert.Empty(Directory.GetDirectories(store.InstallDirectory));
    }

    private static string CreateVsix(TemporaryFolder root, params string[] entries)
    {
        string path = Path.Combine(root.Path, "x.vsix");
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        for (int i = 0; i < entries.Length; i += 2)
        {
            using StreamWriter writer = new(archive.CreateEntry(entries[i]).Open());
            writer.Write(entries[i + 1]);
        }
        return path;
    }
}

public class HighlightingTests
{
    private static LanguageRegistry LoadLanguages()
    {
        ExtensionStore store = new(Path.Combine(Path.GetTempPath(), "soulmate-none"));
        store.Scan(TestPaths.BuiltIn);
        LanguageRegistry languages = new();
        languages.Load(store.Extensions);
        return languages;
    }

    [Fact]
    public void DetectsLanguages()
    {
        LanguageRegistry languages = LoadLanguages();
        Assert.Equal("csharp", languages.Detect("a.cs").Id);
        Assert.Equal("dockerfile", languages.Detect(@"C:\x\Dockerfile").Id);
        Assert.Equal("jsonc", languages.Detect("a.code-workspace").Id);
        Assert.Equal("shellscript", languages.Detect("run", "#!/bin/bash").Id);
        Assert.Equal("ruby", languages.Detect(@"C:\x\a.foo", "", Jsonc.Parse("""{ "*.foo": "ruby" }""")).Id);
        Assert.Equal("plaintext", languages.Detect("a.unknown").Id);
        Assert.Equal("//", languages.Get("csharp").LineComment);
    }

    [Fact]
    public void ColorsWithTheThemesOfVSCodium()
    {
        LanguageRegistry languages = LoadLanguages();
        ColorTheme theme = ColorTheme.Load(languages.Themes.Single(item => item.Id == "Dark+" || item.Id == "Default Dark+"));
        SyntaxHighlighter highlighter = new(languages, theme);
        IGrammar grammar = highlighter.GetGrammar(languages.Get("csharp"))!;
        List<StyledToken> first = [], second = [];
        IStateStack? state = highlighter.TokenizeLine(grammar, "public class A { /* one", null, first);
        highlighter.TokenizeLine(grammar, "two */ string x = \"y\";", state, second);
        Color blue = ColorTheme.ParseColor("#569CD6")!.Value, green = ColorTheme.ParseColor("#6A9955")!.Value, orange = ColorTheme.ParseColor("#CE9178")!.Value;
        Assert.Equal(blue, first[0].Style.Foreground);
        Assert.Equal(green, first[^1].Style.Foreground);
        Assert.Equal(green, second[0].Style.Foreground);
        Assert.Contains(second, token => token.Style.Foreground == orange);
        Assert.Equal(23, first.Sum(token => token.Length));
    }

    [Fact]
    public void AllThemesLoad()
    {
        LanguageRegistry languages = LoadLanguages();
        Assert.True(languages.Themes.Count > 15);
        foreach (ThemeInfo info in languages.Themes)
        {
            ColorTheme theme = ColorTheme.Load(info);
            Assert.NotEmpty(theme.TokenColors);
            _ = new SyntaxHighlighter(languages, theme);
        }
    }

    [Fact]
    public void SlowLinesDoNotSpoilTheNextOnes()
    {
        LanguageRegistry languages = LoadLanguages();
        SyntaxHighlighter highlighter = new(languages, ColorTheme.Load(languages.Themes.Single(item => item.Id == "Dark+" || item.Id == "Default Dark+"))) { LineLimit = TimeSpan.FromTicks(1) };
        IGrammar grammar = highlighter.GetGrammar(languages.Get("typescript"))!;
        Color green = ColorTheme.ParseColor("#6A9955")!.Value;
        List<StyledToken> comment = [], code = [];
        IStateStack? state = highlighter.TokenizeLine(grammar, "// Greets somebody.", null, comment);
        highlighter.TokenizeLine(grammar, "interface Person {", state, code);
        Assert.Equal(green, comment[0].Style.Foreground);
        Assert.DoesNotContain(code, token => token.Style.Foreground == green);
        // Without any time left, the state stays as it was.
        for (int i = 0; i < 30; i++)
            highlighter.TokenizeLine(grammar, "// a", state, []);
        Assert.Same(state, highlighter.TokenizeLine(grammar, "/* a", state, []));
    }

    [Fact]
    public void AllGrammarsWork()
    {
        LanguageRegistry languages = LoadLanguages();
        SyntaxHighlighter highlighter = new(languages, ColorTheme.Load(languages.Themes[0]));
        LanguageInfo[] withGrammar = [.. languages.Languages.Where(language => language.ScopeName is not null)];
        Assert.True(withGrammar.Length > 40);
        List<string> failures = [];
        foreach (LanguageInfo language in withGrammar)
        {
            try
            {
                IStateStack? state = null;
                foreach (string line in new[] { "# a <b c=\"d\"> 'e' { f: 1 } // g", "", "```js", "<?xml version=\"1.0\"?><a:b c='d'>&amp;</a:b>", "key: [value, \"text\"] /* note */" })
                {
                    List<StyledToken> tokens = [];
                    state = highlighter.TokenizeLine(highlighter.GetGrammar(language)!, line, state, tokens);
                    Assert.Equal(line.Length, tokens.Sum(token => token.Length));
                }
            }
            catch (Exception exception)
            {
                failures.Add($"{language.Id}: {exception}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void ReadsCustomizations()
    {
        LanguageRegistry languages = LoadLanguages();
        ThemeInfo info = languages.Themes[0];
        ColorTheme theme = ColorTheme.Load(info, new JsonObject
        {
            ["titleBar.activeBackground"] = "#102030", [$"[{info.Label}]"] = new JsonObject { ["button.background"] = "#abc" }
        });
        Assert.Equal(Color.FromArgb(0x10, 0x20, 0x30), theme.Tint);
        Assert.Equal(Color.FromArgb(0xAA, 0xBB, 0xCC), theme.Accent);
    }

    [Fact]
    public void UsesEditorBackgroundForOfficeThemeWhenChromeColorsAreMissing()
    {
        using TemporaryFolder root = new();
        ThemeInfo info = new("Test", "test", "vs-dark", root.Write("theme.json", """
            { "colors": { "editor.background": "#102030" } }
            """));
        ColorTheme theme = ColorTheme.Load(info);

        Assert.Equal(Color.FromArgb(0x10, 0x20, 0x30), theme.Tint);
        Assert.Equal(theme.Tint, theme.Accent);
    }
}
