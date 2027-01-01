using System.Text.Json.Nodes;
using DrSounds.WFC;
using NuGet.Packaging;
using NuGet.Versioning;
using Soulmate.Core;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Soulmate.UITests;

public class WindowTests
{
    private const string TypeScript = "// Greets somebody.\r\ninterface Person {\r\n    name: string;\r\n    age: number;\r\n}\r\n\r\nexport function greet(person: Person): string {\r\n    const text = `Hello, ${person.name}!`;\r\n    return text;\r\n}\r\n\r\nconst wrong: number = \"text\";\r\nconsole.log(greet({ name: \"Ada\", age: 36 }), wrong);\r\n";

    private static TestFolder CreateSample()
    {
        TestFolder folder = new();
        folder.Write("src/greet.ts", TypeScript);
        folder.Write("src/tool.py", "import sys\n\n\ndef main(name: str) -> int:\n    \"\"\"Say hello.\"\"\"\n    print(f\"Hello {name}\")\n    return 0\n");
        folder.Write("README.md", "# Sample\n\nSome *text* with `code`.\n");
        folder.Write("package.json", "{\n  \"name\": \"sample\",\n  \"scripts\": { \"start\": \"node .\" }\n}\n");
        folder.Write(".vscode/settings.json", "{\n    // Two spaces here.\n    \"editor.detectIndentation\": false,\n    \"editor.tabSize\": 2\n}\n");
        return folder;
    }

    [Fact]
    public void ShowsAWorkspaceInTheOfficeTheme()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            Assert.Empty(frame.Ide.Problems);
            (await Harness.Capture(frame, "empty")).Dispose();
            EditorDocument document = frame.OpenFile(Path.Combine(folder.Path, "src", "greet.ts"))!;
            Assert.Equal("typescript", document.Language.Id);
            Assert.Equal(TypeScript, document.CurrentText);
            Assert.False(document.IsModified);
            Assert.Equal(2, document.View!.Editor.TabWidth);
            Assert.Contains("sample", frame.Text);
            await Harness.Until(() => frame.Ide.Problems.Any(entry => entry.Problem.Code == "2322"), "the type error");
            frame.OpenFile(Path.Combine(folder.Path, "src", "tool.py"));
            frame.OpenFile(Path.Combine(folder.Path, "src", "greet.ts"));
            Assert.Equal(2, frame.Ide.Documents.Count);
            Assert.True(frame.Explorer.Reveal(document.FilePath!));
            await Harness.Until(() => frame.ProblemList.Count > 0, "the list of problems");
            (await Harness.Capture(frame, "blue")).Dispose();
            int comment = document.View.Editor.GetStyleAt(0), keyword = document.View.Editor.GetStyleAt(document.View.Editor.Lines[1].Position);
            Assert.NotEqual(ScintillaNET.Style.Default, comment);
            Assert.NotEqual(ScintillaNET.Style.Default, keyword);
            Assert.NotEqual(comment, keyword);

            frame.Ide.Settings.Set("workbench.colorTheme", "Monokai");
            frame.Ide.ApplySettings();
            Assert.True(frame.Ide.HasColorTheme);
            Assert.NotNull(WFCVisualManager.GetSkin());
            (await Harness.Capture(frame, "monokai")).Dispose();

            frame.ShowPalette(">");
            await Harness.Until(() => frame.CurrentPick is not null, "the palette");
            Assert.Contains(frame.CurrentPick!.Items, item => item.Label.Contains("Open Folder"));
            (await Harness.Capture(frame.CurrentPick, "palette")).Dispose();
            frame.CurrentPick.Close();
        });
    }

    [Fact]
    public void OffersNewProjectAndFileCommands()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, frame =>
        {
            ToolStripMenuItem file = frame.MainMenuStrip!.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "&File");
            ToolStripMenuItem newMenu = file.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == "&New");
            string[] entries = [.. newMenu.DropDownItems.OfType<ToolStripMenuItem>().Select(item => item.Text)];
            Assert.Contains("&Text File", entries);
            Assert.Contains("&File...", entries);
            Assert.Contains("&Project...", entries);
            Assert.NotNull(CommandTable.Find("soulmate.newProject"));
            Assert.NotNull(CommandTable.Find("soulmate.newFile"));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void CreatesAFileFromTheNewFileDialog()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, frame =>
        {
            using System.Windows.Forms.Timer timer = new() { Interval = 100 };
            Exception? error = null;
            timer.Tick += (_, _) =>
            {
                if (Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "New File") is not { } dialog)
                    return;
                timer.Stop();
                try
                {
                    Assert.NotEmpty(((ListView)dialog.Controls.Find("TemplateChoices", true).Single()).SelectedItems.Cast<ListViewItem>());
                    ((TextBox)dialog.Controls.Find("ItemName", true).Single()).Text = "Generated.txt";
                    ((TextBox)dialog.Controls.Find("ItemLocation", true).Single()).Text = folder.Path;
                    ((Button)dialog.Controls.Find("CreateItem", true).Single()).PerformClick();
                }
                catch (Exception exception)
                {
                    error = exception;
                    dialog.Close();
                }
            };
            timer.Start();
            Assert.True(frame.ExecuteCommand(IdeCommand.NewFileDialog));
            Assert.Null(error);
            Assert.True(File.Exists(Path.Combine(folder.Path, "Generated.txt")));
            Assert.Equal("Generated.txt", frame.ActiveTextDocument?.Title);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void CreatesAProjectFromTheNewProjectDialog()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            using System.Windows.Forms.Timer timer = new() { Interval = 100 };
            Exception? error = null;
            timer.Tick += (_, _) =>
            {
                if (Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "New Project") is not { } dialog)
                    return;
                timer.Stop();
                try
                {
                    Assert.NotEmpty(((ListView)dialog.Controls.Find("TemplateChoices", true).Single()).SelectedItems.Cast<ListViewItem>());
                    ((TextBox)dialog.Controls.Find("ItemName", true).Single()).Text = "CreatedProject";
                    ((TextBox)dialog.Controls.Find("ItemLocation", true).Single()).Text = folder.Path;
                    ((CheckBox)dialog.Controls.Find("OpenInNewWindow", true).Single()).Checked = false;
                    ((Button)dialog.Controls.Find("CreateItem", true).Single()).PerformClick();
                }
                catch (Exception exception)
                {
                    error = exception;
                    dialog.Close();
                }
            };
            timer.Start();
            Assert.True(frame.ExecuteCommand(IdeCommand.NewProjectDialog));
            Assert.Null(error);
            string path = Path.Combine(folder.Path, "CreatedProject");
            await Harness.Until(() => frame.Ide.Workspace.Folders.Any(item => item.Path == path), "the new project");
            Assert.True(File.Exists(Path.Combine(path, ".vscode", "settings.json")));
        });
    }

    [Fact]
    public void SelectsTheUpdatedWfcVisualThemes()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, frame =>
        {
            ToolStripMenuItem view = frame.MainMenuStrip!.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "&View");
            ToolStripMenuItem theme = view.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == "&Theme");
            foreach ((string name, Type managerType) in new[]
            {
                ("Visual Studio 2008", typeof(WFCVisualManagerVS2008)),
                ("Visual Studio 2010", typeof(WFCVisualManagerVS2010)),
                ("Visual Studio 2012", typeof(WFCVisualManagerVS2012))
            })
            {
                ToolStripMenuItem item = theme.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == name);
                item.PerformClick();
                Assert.IsType(managerType, WFCVisualManager.GetInstance());
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void EditsAndSaves()
    {
        using TestFolder folder = CreateSample();
        string path = Path.Combine(folder.Path, "src", "greet.ts");
        Harness.Run(folder.Path, async frame =>
        {
            EditorDocument document = frame.OpenFile(path)!;
            EditorView view = document.View!;
            view.Select(new TextRange(new TextPosition(1, 0), new TextPosition(2, 0)));
            Assert.True(frame.ExecuteCommand(IdeCommand.ToggleComment));
            Assert.StartsWith("// interface Person", document.CurrentText.Split("\r\n")[1]);
            Assert.True(document.IsModified);
            frame.ExecuteCommand(IdeCommand.ToggleComment);
            Assert.Equal(TypeScript, document.CurrentText);
            view.Undo();
            view.Undo();
            Assert.False(document.IsModified);

            view.Editor.AppendText("// é\r\n");
            frame.ExecuteCommand(WFCCommand.FileSave);
            await Harness.Until(() => !document.IsModified, "the file to be saved");
            Assert.Equal(TypeScript + "// é\r\n", File.ReadAllText(path));

            // Another program changes the file.
            File.WriteAllText(path, "let other = 1;\n");
            await Harness.Until(() => document.CurrentText.StartsWith("let other"), "the change by another program");
            Assert.False(document.IsModified);

            // Quick Open finds a file by some letters.
            await Task.Delay(100);
            frame.ShowPalette("tolpy");
            await Harness.Until(() => frame.CurrentPick?.Items.Count > 0, "the files");
            Assert.Equal("tool.py", frame.CurrentPick!.Items[0].Label);
            frame.CurrentPick.Accept();
            await Harness.Until(() => frame.ActiveTextDocument?.Title == "tool.py", "the file to open");
            Assert.Equal("python", frame.ActiveTextDocument!.Language.Id);
            frame.ExecuteCommand(IdeCommand.GoBack);
            Assert.Equal("greet.ts", frame.ActiveTextDocument!.Title);

            Assert.True(frame.CloseEditor(document));
            Assert.Single(frame.Ide.Documents);
        });
    }

    [Fact]
    public void SavesAndOpensWorkspaces()
    {
        using TestFolder folder = CreateSample();
        folder.Write("../other/notes.txt", "Notes\n");
        string file = Path.Combine(folder.Path, "sample.code-workspace");
        Harness.Run(folder.Path, async frame =>
        {
            frame.Ide.Workspace.AddFolder(Path.Combine(folder.Path, "..", "other"));
            await frame.Ide.FoldersChangedAsync();
            Assert.Equal(2, frame.Explorer.Tree.Nodes.Count);
            Assert.True(frame.SaveWorkspaceAs(file));
            JsonObject saved = Jsonc.ReadObject(file);
            Assert.Equal([".", "../other"], saved["folders"].Items().Select(item => item.GetString("path")));
            Assert.True(await frame.OpenWorkspaceAsync(file));
            Assert.Equal(2, frame.Ide.Workspace.Folders.Count);
            Assert.Contains("sample (Workspace)", frame.Text);
        });
    }

    [Fact]
    public void RunsTasksAndReadsProblems()
    {
        using TestFolder folder = CreateSample();
        folder.Write(".vscode/tasks.json", """
            { "version": "2.0.0", "tasks": [
                { "label": "first", "type": "shell", "command": "echo one-${workspaceFolderBasename}" },
                { "label": "build", "type": "shell", "command": "echo 'src/greet.ts(3,5): error TS1000: Broken.'; exit 1", "dependsOn": "first",
                  "group": { "kind": "build", "isDefault": true }, "problemMatcher": "$tsc" } ] }
            """);
        Harness.Run(folder.Path, async frame =>
        {
            frame.ExecuteCommand(IdeCommand.RunBuildTask);
            await Harness.Until(() => frame.OutputText.GetText("Tasks").Contains("exit code 1"), "the task to end");
            string output = frame.OutputText.GetText("Tasks");
            Assert.Contains("one-sample", output);
            Assert.True(output.IndexOf("one-sample") < output.IndexOf("Broken"));
            ProblemEntry problem = Assert.Single(frame.Ide.Problems, entry => entry.Owner.StartsWith("task:"));
            Assert.Equal((2, 4), (problem.Problem.Range.Start.Line, problem.Problem.Range.Start.Character));
            Assert.True(Workspace.PathEquals(Path.Combine(folder.Path, "src", "greet.ts"), problem.Path));
        });
    }

    [Fact]
    public void SearchesTheWorkspace()
    {
        using TestFolder folder = CreateSample();
        folder.Write("node_modules/x/index.js", "// person\n");
        Harness.Run(folder.Path, async frame =>
        {
            frame.ShowSearch("person", null);
            await frame.Search.SearchAsync();
            // Twice in one line of greet.ts: function greet(person: Person).
            Assert.Equal(4, frame.Search.ResultCount);
            (await Harness.Capture(frame, "search")).Dispose();
        });
    }

    [Fact]
    public void RunsAnExtension()
    {
        using TestFolder folder = CreateSample();
        folder.Write("../data/extensions/test.hello-1.0.0/package.json", """
            { "name": "hello", "publisher": "test", "version": "1.0.0", "main": "./main.js", "engines": { "vscode": "^1.0.0" }, "activationEvents": [],
              "contributes": { "commands": [{ "command": "hello.insert", "title": "Insert Greeting", "category": "Hello" }], "keybindings": { "command": "hello.insert", "key": "ctrl+alt+h" } } }
            """);
        folder.Write("../data/extensions/test.hello-1.0.0/main.js", """
            const vscode = require("vscode");
            exports.activate = (context) => {
              const item = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Left);
              item.text = "$(heart) Hello item"; item.show();
              context.subscriptions.push(item, vscode.commands.registerCommand("hello.insert", async () => {
                const editor = vscode.window.activeTextEditor;
                await editor.edit((edit) => edit.insert(new vscode.Position(0, 0), "hello from " + editor.document.languageId + "\n"));
                const choice = await vscode.window.showQuickPick(["red", "green"]);
                await editor.edit((edit) => edit.insert(new vscode.Position(1, 0), choice + "\n"));
              }));
            };
            """);
        Harness.Run(folder.Path, async frame =>
        {
            EditorDocument document = frame.OpenFile(Path.Combine(folder.Path, "README.md"))!;
            await Harness.Until(() => frame.Ide.Extensions is not null, "the extension host");
            Assert.True(frame.HandleKey(Keys.Control | Keys.Alt | Keys.H));
            await Harness.Until(() => document.CurrentText.StartsWith("hello from markdown"), "the edit of the extension");
            await Harness.Until(() => frame.CurrentPick?.Items.Count == 2, "the question of the extension");
            (await Harness.Capture(frame, "extension")).Dispose();
            frame.CurrentPick!.Accept();
            await Harness.Until(() => document.CurrentText.Contains("\nred\n"), "the answer");
        });
    }

    [Fact]
    public void CompletesFindsAndReplaces()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            EditorDocument document = frame.OpenFile(Path.Combine(folder.Path, "src", "greet.ts"))!;
            EditorView view = document.View!;
            await Harness.Until(() => frame.Ide.Problems.Any(), "the language server");
            view.Editor.AppendText("greet({} as Person).toUp");
            view.Editor.SetEmptySelection(view.Editor.TextLength);
            await view.CompleteAsync();
            Assert.True(view.Editor.AutoCActive);
            (await Harness.Capture(frame, "completion")).Dispose();
            view.Editor.AutoCSelect("toUpperCase");
            view.Editor.AutoCComplete();
            await Harness.Until(() => document.CurrentText.Contains(".toUpperCase"), "the completed name");

            view.Select(new TextRange(new TextPosition(6, 17), new TextPosition(6, 17)));
            await view.ShowHoverAsync(view.Editor.CurrentPosition);
            Assert.True(view.Editor.CallTipActive);
            (await Harness.Capture(frame, "hover")).Dispose();
            view.Editor.CallTipCancel();

            view.Select(new TextRange(new TextPosition(6, 31), new TextPosition(6, 31)));
            frame.ExecuteCommand(IdeCommand.GoToDefinition);
            await Harness.Until(() => view.CaretPosition.Line == 1, "the definition of Person");
            frame.ExecuteCommand(IdeCommand.FormatDocument);
            await Harness.Until(() => document.CurrentText.Contains("\r\n  name: string;"), "the two spaces of settings.json");

            view.Select(new TextRange(new TextPosition(1, 10), new TextPosition(1, 16)));
            frame.ExecuteCommand(IdeCommand.Replace);
            (await Harness.Capture(frame, "replace")).Dispose();
            view.HideFind();
        });
    }

    [Fact]
    public void TypesBracketsAndSnippets()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, frame =>
        {
            EditorDocument document = frame.NewFile("", "csharp")!;
            EditorView view = document.View!;
            view.InsertText("for (${1:item} of ${2:list}) {\n\t$0\n}", true, 0, 0);
            Assert.Equal("for (item of list) {\r\n  \r\n}", document.CurrentText.ReplaceLineEndings("\r\n"));
            Assert.Equal("item", view.Editor.SelectedText);
            Assert.True(document.IsModified);
            view.Apply([new TextEdit(new TextRange(new TextPosition(0, 5), new TextPosition(0, 9)), "x"), new TextEdit(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), "// ")]);
            Assert.StartsWith("// for (x of list)", document.CurrentText);
            view.Undo();
            Assert.StartsWith("for (item of list)", document.CurrentText);
            return Task.CompletedTask;
        });
    }

    [Fact]
    [Trait("Category", "Network")]
    public void InstallsFromTheRegistry()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            frame.ShowPanel(frame.ExtensionList);
            frame.ExtensionList.Search("prettier");
            await Harness.Until(() => frame.ExtensionList.Count > 0, "the registry");
            (await Harness.Capture(frame, "extensions")).Dispose();
            await frame.ExtensionList.InstallAsync("dracula-theme.theme-dracula");
            Assert.Contains(frame.Ide.Languages.Themes, theme => theme.Label.Contains("Dracula"));
        });
    }

    [Fact]
    public void FlipsHidesAndMovesPanels()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            EditorDocument document = frame.OpenFile(Path.Combine(folder.Path, "src", "greet.ts"))!;
            await Harness.Until(() => frame.Outline.Tree.Nodes.Cast<TreeNode>().Any(node => node.Text == "Person"), "the outline");
            Assert.Equal((DockPlace.Left, DockPlace.Right), (frame.PlaceOf(frame.Explorer), frame.PlaceOf(frame.Outline)));
            frame.ShowPanel(frame.Search);
            int width = frame.Search.Width;
            (await Harness.Capture(frame, "panels")).Dispose();

            frame.ExecuteCommand(IdeCommand.FlipSideBars);
            Assert.Equal((DockPlace.Right, DockPlace.Left, DockPlace.Bottom), (frame.PlaceOf(frame.Explorer), frame.PlaceOf(frame.Outline), frame.PlaceOf(frame.ProblemList)));
            Assert.Equal(["Explorer", "Search", "Extensions"], TabsWith(frame, frame.Explorer));
            Assert.True(frame.Search.Visible);
            Assert.Equal(width, frame.Search.Width);
            Assert.Equal("right", Jsonc.ReadObject(frame.Ide.Paths.SettingsFile).GetString("workbench.sideBar.location"));
            (await Harness.Capture(frame, "panels-flipped")).Dispose();

            // Ctrl+B hides the primary side bar, wherever it is, and one panel brings back all.
            Assert.True(frame.HandleKey(Keys.Control | Keys.B));
            await Harness.Until(() => !frame.IsSideBarVisible(SideBar.Primary), "the side bar to hide");
            Assert.True(frame.IsSideBarVisible(SideBar.Secondary));
            frame.ShowPanel(frame.Explorer);
            Assert.True(frame.IsPanelVisible(frame.Search) && frame.ExtensionList.IsPaneVisible && frame.Explorer.Visible);

            frame.MovePanel(frame.Search, DockPlace.Left);
            Assert.Equal(["Outline", "Search"], TabsWith(frame, frame.Search));
            frame.MovePanel(frame.Search, DockPlace.Bottom);
            Assert.Equal(DockPlace.Bottom, frame.PlaceOf(frame.Search));
            frame.ToggleSideBar(SideBar.Secondary);
        });
        Harness.Run(folder.Path, frame =>
        {
            Assert.Equal((DockPlace.Right, DockPlace.Left, DockPlace.Bottom), (frame.PlaceOf(frame.Explorer), frame.PlaceOf(frame.Outline), frame.PlaceOf(frame.Search)));
            Assert.False(frame.IsSideBarVisible(SideBar.Secondary));
            frame.ToggleSideBar(SideBar.Secondary);
            Assert.True(frame.IsPanelVisible(frame.Outline));
            frame.FlipSideBars();
            Assert.Equal((DockPlace.Left, DockPlace.Right), (frame.PlaceOf(frame.Explorer), frame.PlaceOf(frame.Outline)));
            return Task.CompletedTask;
        });
    }

    private static DockItem Item(MainFrame frame, Control control) => frame.Docks.Find(control)!;
    private static IEnumerable<string> TabsWith(MainFrame frame, Control control) => Item(frame, control).Group!.Tabs.Select(item => DockTab.Of(item)!.Title);

    [Fact]
    public void DocksFilesAndPanelsAnywhere()
    {
        using TestFolder folder = CreateSample();
        string script = Path.Combine(folder.Path, "src", "greet.ts"), tool = Path.Combine(folder.Path, "src", "tool.py"), readme = Path.Combine(folder.Path, "README.md");
        Harness.Run(folder.Path, async frame =>
        {
            EditorView first = frame.OpenFile(script)!.View!, second = frame.OpenFile(tool)!.View!, third = frame.OpenFile(readme)!.View!;
            Assert.Equal(["greet.ts", "tool.py", "README.md"], TabsWith(frame, first));
            Assert.True(third.Visible && !first.Visible);

            // Files side by side, with a panel as a tab of one of them, and a file in a side bar.
            frame.SplitTab(Item(frame, third), DockZone.Right);
            Assert.True(third.Visible && second.Visible);
            Assert.True(third.PointToScreen(default).X >= second.PointToScreen(default).X + second.Width);
            Assert.True(frame.Docks.Layout.Move([Item(frame, frame.Outline)], Item(frame, third).Group!, DockZone.Fill));
            frame.MoveTab(Item(frame, first), frame.SideOf(SideBar.Primary));
            Assert.Equal(["README.md", "Outline"], TabsWith(frame, third));
            Assert.Equal(["Explorer", "Search", "Extensions", "greet.ts"], TabsWith(frame, first));
            Assert.Equal("greet.ts", frame.ActiveTextDocument!.Title);
            Assert.Equal(TypeScript, first.Editor.Text);
            (await Harness.Capture(frame, "docking")).Dispose();

            // A command for the editor brings it to the front, and new files open in the main view.
            frame.ShowPanel(frame.Outline);
            Assert.False(third.Visible);
            frame.OpenFile(readme);
            Assert.True(third.Visible && frame.ActiveEditor == third);
            frame.ShowPanel(frame.Outline);
            frame.ExecuteCommand(IdeCommand.Find);
            Assert.True(third.Visible);
            Assert.Equal(DockPlace.Main, frame.Docks.Layout.RegionOf(Item(frame, frame.NewFile()!.View!)).Place);
            Assert.True(frame.CloseEditor(frame.ActiveTextDocument!));
            Assert.Equal(3, frame.Ide.Documents.Count);

            // A window of its own.
            frame.MoveTab(Item(frame, second), DockPlace.Window);
            Assert.NotSame(frame, second.FindForm());
            Assert.True(second.Visible);
            frame.MoveTab(Item(frame, frame.ProblemList), DockPlace.Window);
            Assert.Equal(2, frame.OwnedForms.Count(form => form.Visible));
            (await Harness.Capture(second.FindForm()!, "docking-window")).Dispose();
            second.Editor.AppendText("# more\n");
            Assert.EndsWith("*", second.FindForm()!.Text);
            Assert.True(frame.Save(second.TextDocument!, tool));
            frame.MovePanel(frame.ProblemList, DockPlace.Main);
            Assert.Single(frame.OwnedForms, form => form.Visible);
            // A renamed file stays where it is.
            File.Move(tool, tool + "w");
            frame.FileMoved(tool, tool + "w");
            Assert.Equal(DockPlace.Window, frame.Docks.Layout.RegionOf(Item(frame, frame.FindDocument(tool + "w")!.View!)).Place);
        });
        Harness.Run(folder.Path, frame =>
        {
            DockPlace Place(string path) => frame.Docks.Layout.RegionOf(Item(frame, frame.OpenFile(path)!.View!)).Place;
            // The command line only names the folder, so the files open again as new ones, but the panels are where they were.
            Assert.Equal((DockPlace.Main, DockPlace.Main), (frame.PlaceOf(frame.Outline), frame.PlaceOf(frame.ProblemList)));
            Assert.Equal((DockPlace.Main, DockPlace.Main), (Place(script), Place(tool + "w")));
            frame.ExecuteCommand(IdeCommand.ResetLayout);
            Assert.Equal((DockPlace.Right, DockPlace.Bottom), (frame.PlaceOf(frame.Outline), frame.PlaceOf(frame.ProblemList)));
            Assert.Equal(2, frame.Docks.Layout.Main.Groups.Single().Tabs.Count());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void DragsTabsWithTheMouse()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            EditorView editor = frame.OpenFile(Path.Combine(folder.Path, "README.md"))!.View!;
            Assert.Equal(DockPlace.Left, frame.PlaceOf(frame.Explorer));

            // The first tab of the primary side bar goes to the right half of the editor.
            await Harness.DragFirstTab(frame.Explorer.Parent!, editor.PointToScreen(new Point(editor.Width - 20, editor.Height / 2)));
            await Harness.Until(() => frame.PlaceOf(frame.Explorer) == DockPlace.Main, "the panel beside the editor");
            Assert.Equal(["Explorer"], TabsWith(frame, frame.Explorer));
            Assert.True(frame.Explorer.Left + frame.Explorer.Parent!.Left > editor.Parent!.Left);

            // The file goes among the tabs of the panel, and then to the left edge of the window.
            await Harness.DragFirstTab(editor.Parent!, frame.Explorer.Parent!.PointToScreen(new Point(5, 8)));
            await Harness.Until(() => TabsWith(frame, editor).SequenceEqual(["README.md", "Explorer"]), "the two tabs");
            await Harness.DragFirstTab(editor.Parent!, frame.Docks.Area.PointToScreen(new Point(2, 200)));
            await Harness.Until(() => frame.Docks.Layout.RegionOf(Item(frame, editor)).Place == DockPlace.Left, "the file at the left side");
            Assert.Equal(["README.md"], TabsWith(frame, editor));
            (await Harness.Capture(frame, "docking-dragged")).Dispose();

            // Outside of the window, it gets its own.
            await Harness.DragFirstTab(editor.Parent!, frame.PointToScreen(new Point(300, -10)));
            await Harness.Until(() => editor.FindForm() != frame, "the window");
            Assert.True(frame.CloseEditor(editor.TextDocument!));
            Assert.Empty(frame.Docks.Layout.Windows);
        });
    }

    [Fact]
    public void MenusFade()
    {
        using TestFolder folder = CreateSample();
        Harness.Run(folder.Path, async frame =>
        {
            WFCMenuAnimationType previous = WFCPopupMenu.GetAnimationType();
            WFCPopupMenu.SetAnimationType(WFCMenuAnimationType.Fade);
            try
            {
                ToolStripMenuItem file = (ToolStripMenuItem)frame.MainMenuStrip!.Items[0];
                file.ShowDropDown();
                Assert.Equal(0, file.DropDown.Opacity);
                await Harness.Until(() => file.DropDown.Opacity == 1, "the menu to fade in");
                file.HideDropDown();
                await Harness.Until(() => !file.DropDown.Visible, "the menu to hide");

                EditorView editor = frame.OpenFile(Path.Combine(folder.Path, "README.md"))!.View!;
                foreach (Control group in new[] { editor.Parent!, frame.Explorer.Parent! })
                {
                    ContextMenuStrip menu = Harness.RightClickFirstTab(group);
                    Assert.Equal(0, menu.Opacity);
                    await Harness.Until(() => menu.Opacity == 1, "the tab menu to fade in");
                    Assert.Contains(menu.Items.OfType<ToolStripMenuItem>(), item => item.Text == "&Close");
                    menu.Close();
                    await Harness.Until(() => !menu.Visible, "the tab menu to hide");
                }
            }
            finally
            {
                WFCPopupMenu.SetAnimationType(previous);
            }
        });
    }

    [Fact]
    public void LoadsAPlugin()
    {
        using TestFolder folder = CreateSample();
        string plugins = Path.Combine(folder.Data, "Plugins");
        Directory.CreateDirectory(plugins);
        File.Copy(Path.Combine(AppContext.BaseDirectory, StatisticsId + ".dll"), Path.Combine(plugins, StatisticsId + ".dll"));
        // A folder with a broken plugin does not stop the application.
        folder.Write("../data/Plugins/Broken/Broken.dll", "nothing");
        Harness.Run(folder.Path, async frame =>
        {
            WFCPlugin plugin = Assert.Single(frame.App.Plugins.All);
            Assert.Null(plugin.Error);
            Assert.Single(frame.App.Plugins.LoadErrors);
            WFCDockablePane pane = Assert.Single(frame.Panels, pane => pane.Text == "Statistics");
            Assert.Equal(["Outline", "Statistics"], TabsWith(frame, pane));
            frame.OpenFile(Path.Combine(folder.Path, "README.md"));
            frame.ShowPanel(pane);
            Assert.Contains("Lines: 4", pane.Controls[0].Text);
            (await Harness.Capture(frame, "plugin")).Dispose();

            frame.MovePanel(pane, DockPlace.Left);
            Assert.True(frame.App.Plugins.SetEnabled(plugin, false));
            Assert.DoesNotContain(frame.Panels, pane => pane.Text == "Statistics");
            // A panel that is not there at the moment flips too.
            frame.FlipSideBars();
            Assert.True(frame.App.Plugins.SetEnabled(plugin, true));
            Assert.Equal(DockPlace.Right, frame.PlaceOf(Assert.Single(frame.Panels, pane => pane.Text == "Statistics")));
        });
    }

    private const string StatisticsId = "DrSounds.Soulmate.App.DrSounds.Statistics";

    private static void PackStatistics(string feed, string version)
    {
        PackageBuilder builder = new() { Id = StatisticsId, Version = new NuGetVersion(version), Title = "Statistics", Description = "Counts the lines, words, and characters of the active file." };
        builder.Authors.Add("DrSounds");
        builder.Files.Add(new PhysicalPackageFile { SourcePath = Path.Combine(AppContext.BaseDirectory, StatisticsId + ".dll"), TargetPath = $"lib/net10.0-windows7.0/{StatisticsId}.dll" });
        Directory.CreateDirectory(feed);
        using FileStream stream = File.Create(Path.Combine(feed, $"{StatisticsId}.{version}.nupkg"));
        builder.Save(stream);
    }

    [Fact]
    public void InstallsUpdatesAndRemovesAPluginFromNuGet()
    {
        using TestFolder folder = CreateSample();
        string feed = Path.Combine(folder.Data, "feed");
        PackStatistics(feed, "1.0.0");
        folder.Write("../data/User/settings.json", $$"""{ "soulmate.nuget.source": {{JsonValue.Create(feed).ToJsonString()}} }""");
        Harness.Run(folder.Path, async frame =>
        {
            Assert.False(frame.IsPanelVisible(frame.PluginList));
            frame.ShowPanel(frame.PluginList);
            frame.PluginList.Search("statistics");
            await Harness.Until(() => frame.PluginList.Count == 1, "the plugin in the feed");
            await frame.PluginList.InstallAsync(StatisticsId);
            Assert.Equal("Statistics is installed.", frame.PluginList.Status);
            Assert.Single(frame.Panels, pane => pane.Text == "Statistics");
            (await Harness.Capture(frame, "plugins")).Dispose();

            // The loaded version stays until the next start.
            PackStatistics(feed, "1.1.0");
            frame.PluginList.ShowUpdates();
            await Harness.Until(() => frame.PluginList.Status == "1 update", "the update");
            await frame.PluginList.InstallAsync(StatisticsId);
            Assert.Contains("after the next start", frame.PluginList.Status);

            await frame.PluginList.UninstallAsync(StatisticsId);
            Assert.Equal("Statistics is uninstalled.", frame.PluginList.Status);
            Assert.DoesNotContain(frame.Panels, pane => pane.Text == "Statistics");
        });
        // Only a new process can delete the files, because this one still uses them.
        Assert.True(File.Exists(Path.Combine(folder.Data, "Plugins", ".pending", StatisticsId + ".remove")));
    }

    [Fact]
    public void RemembersTheSession()
    {
        using TestFolder folder = CreateSample();
        string path = Path.Combine(folder.Path, "README.md");
        Harness.Run(folder.Path, frame =>
        {
            frame.OpenFile(path);
            return Task.CompletedTask;
        });
        JsonObject state = Jsonc.ReadObject(Path.Combine(folder.Data, "state.json"));
        Assert.Equal(folder.Path, state.GetString("workspace"), true);
        Assert.Equal([path], state["files"].Strings());
        Assert.Equal(path, state.GetString("activeFile"));
    }
}
