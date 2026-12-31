using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Soulmate.Core;

namespace Soulmate.Tests;

/// <summary>Talks to the language servers of VSCodium in Deno.</summary>
[Trait("Category", "Integration")]
public class LanguageServerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(25);

    [Theory]
    [InlineData("json", "{ \"a\": 1, }}", "{ \"a\":1 }")]
    [InlineData("css", "a { colr: ; }", "a{color:red}")]
    [InlineData("html", "", "<div><p>x</p></div>")]
    public async Task ServersCheckAndFormat(string language, string wrong, string unformatted)
    {
        using TemporaryFolder root = new();
        SettingsService settings = new(Path.Combine(root.Path, "settings.json"));
        Workspace workspace = Workspace.OpenFolder(root.Path);
        ExtensionStore store = new(Path.Combine(root.Path, "extensions"));
        store.Scan(TestPaths.BuiltIn);
        settings.AddDefaults(ExtensionHost.ConfigurationDefaults(store.Extensions));
        settings.Load(workspace);
        ConcurrentQueue<string> log = new();
        TaskCompletionSource<IReadOnlyList<Problem>> problems = new();
        LanguageServerInfo info = LanguageServers.FindBuiltIn(TestPaths.BuiltIn, TestPaths.Deno).Single(item => item.Languages.Contains(language));
        using LanguageServer server = new(info, workspace.Folders, section => settings.GetSection(section), log.Enqueue);
        server.ProblemsChanged += (_, _, found) =>
        {
            if (found.Count > 0)
                problems.TrySetResult(found);
        };
        string path = Path.Combine(root.Path, "a." + language), other = Path.Combine(root.Path, "b." + language);
        await server.Ready.WaitAsync(Limit);
        if (wrong.Length > 0)
        {
            server.Open(path, language, wrong);
            Assert.NotEmpty(await problems.Task.WaitAsync(Limit));
        }
        server.Open(other, language, unformatted);
        IReadOnlyList<TextEdit> edits = await server.FormatAsync(other, 2, true, default).WaitAsync(Limit);
        Assert.Contains("\n", Lsp.Apply(unformatted, edits).Trim());
    }

    [Fact]
    public async Task TypeScriptUnderstandsCode()
    {
        using TemporaryFolder root = new();
        string text = "class Person { name = 'x'; greet() { return this.name; } }\nconst p = new Person();\np.\nconst n: number = 'text';\n";
        string path = root.Write("a.ts", text);
        ConcurrentQueue<string> log = new();
        TaskCompletionSource<Problem> problem = new();
        using TypeScriptServer server = new(TestPaths.Deno, LanguageServers.FindTypeScript(TestPaths.BuiltIn)!, root.Path, log.Enqueue);
        server.ProblemsChanged += (_, _, found) =>
        {
            if (found.FirstOrDefault(item => item.Code == "2322") is { } wrong)
                problem.TrySetResult(wrong);
        };
        server.Open(path, "typescript", text);
        IReadOnlyList<CompletionEntry> completions = await server.CompleteAsync(path, new(2, 2), '.', default).WaitAsync(Limit);
        Assert.Contains(completions, entry => entry.Label == "greet");
        Assert.Contains("Person", await server.HoverAsync(path, new(1, 6), default).WaitAsync(Limit));
        Assert.Equal(new TextPosition(0, 6), (await server.DefinitionAsync(path, new(1, 15), default).WaitAsync(Limit))[0].Range.Start);
        Assert.Contains((await server.SymbolsAsync(path, default).WaitAsync(Limit)), symbol => symbol is { Name: "greet", Depth: 1 });
        Assert.Equal(3, (await problem.Task.WaitAsync(Limit)).Range.Start.Line);

        // After a change, positions are those of the new text.
        server.Change(path, "\n\n" + text.Replace("p.\n", "p;\n"));
        var renamed = await server.RenameAsync(path, new(2, 7), "Human", default).WaitAsync(Limit);
        Assert.Equal(2, Assert.Single(renamed).Value.Count);
    }
}

/// <summary>Runs extensions in Deno.</summary>
[Trait("Category", "Integration")]
public class ExtensionHostTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(25);

    private sealed class Host : IAsyncDisposable
    {
        public TemporaryFolder Root { get; } = new();
        public ConcurrentQueue<string> Log { get; } = new();
        public ConcurrentQueue<(string Method, JsonNode? Parameters)> Calls { get; } = new();
        public ExtensionHost Client { get; private set; } = null!;
        public Func<string, JsonNode?, JsonNode?> Answer { get; set; } = (_, _) => null;

        public async Task StartAsync(params ExtensionInfo[] extensions)
        {
            string work = Path.Combine(Root.Path, "work");
            Directory.CreateDirectory(work);
            SettingsService settings = new(Root.Write("settings.json", """{ "demo.name": "World" }"""));
            Workspace workspace = Workspace.OpenFolder(work);
            settings.AddDefaults(ExtensionHost.ConfigurationDefaults(extensions));
            settings.Load(workspace);
            Client = new ExtensionHost(new ExtensionHostOptions
            {
                DenoPath = TestPaths.Deno, ScriptPath = TestPaths.HostScript, StorageDirectory = Path.Combine(Root.Path, "storage"),
                Workspace = workspace, Settings = settings, Extensions = extensions
            }, (method, parameters) =>
            {
                Calls.Enqueue((method, parameters));
                return Task.FromResult(Answer(method, parameters));
            });
            Client.Log += (level, message) => Log.Enqueue($"{level}: {message}");
            await Client.StartAsync().WaitAsync(Limit);
        }

        public ExtensionInfo Create(string name, string manifest, string code, string file = "main.js")
        {
            Root.Write($"{name}/package.json", manifest);
            Root.Write($"{name}/{file}", code);
            return ExtensionInfo.TryLoad(Path.Combine(Root.Path, name))!;
        }

        public async ValueTask DisposeAsync()
        {
            await Client.StopAsync();
            Root.Dispose();
        }
    }

    [Fact]
    public async Task RunsCommandsAndProviders()
    {
        await using Host host = new();
        TaskCompletionSource<IReadOnlyList<Problem>> problems = new();
        ExtensionInfo extension = host.Create("demo", """
            { "name": "demo", "publisher": "test", "version": "1.0.0", "main": "./main", "activationEvents": ["onLanguage:demo"],
              "contributes": { "commands": [{ "command": "demo.hello", "title": "Hello" }],
                "configuration": { "properties": { "demo.name": { "type": "string", "default": "Nobody" }, "demo.count": { "type": "number", "default": 3 } } } } }
            """, """
            const vscode = require("vscode"), path = require("node:path");
            exports.activate = (context) => {
              const config = vscode.workspace.getConfiguration("demo");
              context.subscriptions.push(vscode.commands.registerCommand("demo.hello", async (extra) => {
                const choice = await vscode.window.showInformationMessage(`Hello ${config.get("name")} ${config.count}${extra}`, "Yes", "No");
                return { choice, folder: path.basename(vscode.workspace.workspaceFolders[0].uri.fsPath) };
              }));
              const diagnostics = vscode.languages.createDiagnosticCollection("demo");
              const check = (document) => diagnostics.set(document.uri, [new vscode.Diagnostic(document.lineAt(1).range, "Second line", vscode.DiagnosticSeverity.Warning)]);
              vscode.workspace.textDocuments.forEach(check);
              vscode.languages.registerHoverProvider("demo", { provideHover: (document, position) => new vscode.Hover(new vscode.MarkdownString("Word: ").appendText(document.getText(document.getWordRangeAtPosition(position)))) });
              vscode.languages.registerCompletionItemProvider({ language: "demo" }, { provideCompletionItems: () => [new vscode.CompletionItem("alpha", vscode.CompletionItemKind.Keyword)] }, ".");
              vscode.languages.registerDocumentFormattingEditProvider("demo", { provideDocumentFormattingEdits: (document) => [vscode.TextEdit.insert(new vscode.Position(0, 0), "> ")] });
              console.log("from the extension");
              process.stdout.write("not the protocol");
            };
            """);
        host.Answer = (method, _) => method == "showMessage" ? 1 : null;
        await host.StartAsync(extension);
        host.Client.ProblemsChanged += (_, _, found) => problems.TrySetResult(found);

        // The command activates the extension by itself.
        JsonNode? result = await host.Client.ExecuteCommandAsync("demo.hello", ["!"]).WaitAsync(Limit);
        Assert.Equal(("No", "work"), (result.GetString("choice"), result.GetString("folder")));
        Assert.Equal("Hello World 3!", host.Calls.First(call => call.Method == "showMessage").Parameters.GetString("message"));
        Assert.Contains("demo.hello", host.Client.Commands);

        string file = Path.Combine(host.Root.Path, "work", "a.demo");
        host.Client.Open(file, "demo", "one two\nthree");
        Assert.Equal("Word: two", await host.Client.HoverAsync(file, new(0, 5), default).WaitAsync(Limit));
        Assert.Equal("alpha", Assert.Single(await host.Client.CompleteAsync(file, new(0, 3), null, default).WaitAsync(Limit)).Label);
        Assert.Equal("> ", Assert.Single(await host.Client.FormatAsync(file, 4, true, default).WaitAsync(Limit)).NewText);
        Assert.Equal(LanguageFeatures.Hover | LanguageFeatures.Completion | LanguageFeatures.Formatting, host.Client.GetFeatures("demo", file));
        Assert.Equal(LanguageFeatures.None, host.Client.GetFeatures("other", file));
        host.Client.Change(file, "changed\nthree");
        Assert.Equal("Word: changed", await host.Client.HoverAsync(file, new(0, 1), default).WaitAsync(Limit));
        Assert.Contains("info: from the extension", host.Log);
    }

    [Fact]
    public async Task ReportsProblemsOfADocument()
    {
        await using Host host = new();
        TaskCompletionSource<Problem> problem = new();
        await host.StartAsync(host.Create("demo", """{ "name": "demo", "publisher": "test", "version": "1.0.0", "main": "main.mjs", "activationEvents": ["onLanguage:demo"] }""", """
            import * as vscode from "vscode";
            export function activate() {
              const list = vscode.languages.createDiagnosticCollection("m");
              vscode.workspace.onDidChangeTextDocument(({ document }) => list.set(document.uri, [new vscode.Diagnostic(new vscode.Range(0, 0, 0, 1), document.getText())]));
            }
            """, "main.mjs"));
        host.Client.ProblemsChanged += (_, _, found) => problem.TrySetResult(found[0]);
        string file = Path.Combine(host.Root.Path, "work", "å b.demo");
        host.Client.Open(file, "demo", "x");
        await host.Client.ActivateAsync("onLanguage:demo").WaitAsync(Limit);
        host.Client.Change(file, "text å");
        Assert.Equal(new Problem(new(new(0, 0), new(0, 1)), ProblemSeverity.Error, "text å", "m"), await problem.Task.WaitAsync(Limit));
    }

    [Fact]
    public async Task TreeDataProviderReturnsItemsAndCommandArguments()
    {
        await using Host host = new();
        TaskCompletionSource<(int Id, string ViewId)> registered = new();
        await host.StartAsync(host.Create("demo", """
            { "name": "demo", "publisher": "test", "version": "1.0.0", "main": "main.js", "activationEvents": ["*"] }
            """, """
            const vscode = require("vscode");
            exports.activate = () => {
              vscode.commands.registerCommand("demo.select", (item) => item.name);
              vscode.window.registerTreeDataProvider("demo.view", {
                getChildren: (element) => element ? [] : [{ name: "root" }],
                getTreeItem: (element) => {
                  const item = new vscode.TreeItem(element.name, vscode.TreeItemCollapsibleState.None);
                  item.command = { command: "demo.select", arguments: [element] };
                  return item;
                }
              });
            };
            """));
        host.Client.TreeViewRegistered += (id, viewId) => registered.TrySetResult((id, viewId));
        await host.Client.ActivateAsync("onStartupFinished").WaitAsync(Limit);

        (int id, string viewId) = await registered.Task.WaitAsync(Limit);
        Assert.Equal("demo.view", viewId);
        JsonObject item = Assert.IsType<JsonObject>(Assert.Single(await host.Client.GetTreeChildrenAsync(id)));
        Assert.Equal("root", item.GetString("label"));
        Assert.False(item.Get("collapsible").AsBool());
        Assert.Equal("demo.select", item.Get("command").AsString());
        JsonArray arguments = Assert.IsType<JsonArray>(item["arguments"]);
        Assert.Equal("root", (await host.Client.ExecuteCommandAsync("demo.select", arguments))?.AsString());
    }

    [Fact]
    public async Task OneBadExtensionDoesNotStopTheOthers()
    {
        await using Host host = new();
        string Manifest(string name) => $$"""{ "name": "{{name}}", "publisher": "t", "version": "1.0.0", "main": "main.js", "activationEvents": ["*"], "contributes": { "commands": [{ "command": "{{name}}.run", "title": "x" }] } }""";
        await host.StartAsync(
            host.Create("bad", Manifest("bad"), "exports.activate = () => { setTimeout(() => { throw new Error('late'); }, 1); Promise.reject(new Error('lost')); throw new Error('early'); };"),
            host.Create("exits", Manifest("exits"), "exports.activate = () => process.exit(1);"),
            host.Create("good", Manifest("good"), "exports.activate = () => require('vscode').commands.registerCommand('good.run', () => new Promise((done) => setTimeout(() => done(42), 50)));"));
        await host.Client.ActivateAsync("onStartupFinished").WaitAsync(Limit);
        Assert.Equal(42, (await host.Client.ExecuteCommandAsync("good.run").WaitAsync(Limit)).AsInt());
        Assert.Contains(host.Log, line => line.Contains("t.bad could not be started") && line.Contains("early"));
        await Assert.ThrowsAsync<JsonRpcException>(() => host.Client.ExecuteCommandAsync("bad.run").WaitAsync(Limit));
    }

    /// <summary>A real extension from the registry, with its dependencies bundled.</summary>
    [Fact]
    [Trait("Category", "Network")]
    public async Task PrettierFromOpenVsxFormats()
    {
        await using Host host = new();
        using HttpClient http = new();
        ExtensionRegistry registry = new(http, "https://open-vsx.org");
        Assert.Contains(await registry.SearchAsync("prettier"), item => item.Id == "esbenp.prettier-vscode");
        ExtensionStore store = new(Path.Combine(host.Root.Path, "extensions"));
        ExtensionInfo prettier = await registry.InstallAsync("esbenp.prettier-vscode", store).WaitAsync(Limit);
        await host.StartAsync(prettier);
        await host.Client.ActivateAsync("onStartupFinished").WaitAsync(Limit);
        string file = host.Root.Write("work/a.js", "const a={b:1}\nfoo( a )");
        host.Client.Open(file, "javascript", File.ReadAllText(file));
        for (int i = 0; i < 100 && !host.Client.GetFeatures("javascript", file).HasFlag(LanguageFeatures.Formatting); i++)
            await Task.Delay(100);
        Assert.True(host.Client.GetFeatures("javascript", file).HasFlag(LanguageFeatures.Formatting), string.Join('\n', host.Log));
        IReadOnlyList<TextEdit> edits = await host.Client.FormatAsync(file, 2, true, default).WaitAsync(Limit);
        string formatted = Lsp.Apply(File.ReadAllText(file), edits);
        Assert.True(formatted == "const a = { b: 1 };\nfoo(a);\n", formatted + "\n" + string.Join('\n', host.Log.Concat(host.Calls.Select(call => call.Method + " " + call.Parameters?.ToJsonString()))));
    }
}
