using System.Text.Json.Nodes;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    /// <summary>Answers what extensions ask of the window. Runs on the thread of the user interface.</summary>
    private async Task<JsonNode?> HandleExtensionRequestAsync(string method, JsonNode? parameters)
    {
        string Text(string name) => parameters.GetString(name) ?? "";
        EditorDocument Document() => FindDocument(ExtensionHost.FromUri(Text("uri"))) ?? throw new InvalidOperationException($"{Text("uri")} is not open.");
        switch (method)
        {
            case "showMessage":
                return await ShowMessageAsync(parameters);
            case "showQuickPick":
                return await ShowQuickPickAsync(parameters);
            case "showInputBox":
                return await AskAsync(Text("prompt"), Text("value"), parameters.GetString("placeholder"), parameters.Get("password").AsBool() == true);
            case "showOpenDialog":
                return ShowOpenDialog(parameters);
            case "showSaveDialog":
                using (SaveFileDialog dialog = new() { Title = Text("title"), Filter = ReadFilter(parameters.Get("filters")), FileName = Path.GetFileName(parameters.GetString("path")) ?? "", InitialDirectory = Path.GetDirectoryName(parameters.GetString("path")) ?? "" })
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            case "applyEdit":
                return ApplyEdits(Lsp.ReadWorkspaceEdit(parameters));
            case "insertSnippet":
            {
                if (Document().View is not { } view)
                    return false;
                TextRange range = Lsp.ReadRange(parameters.Get("range"));
                view.InsertText(Text("snippet"), true, view.GetPosition(range.Start), view.GetPosition(range.End));
                return true;
            }
            case "showDocument":
            {
                string path = ExtensionHost.FromUri(Text("uri"));
                EditorDocument document = OpenLocation(path, parameters.Get("selection") is { } selection ? Lsp.ReadRange(selection) : null)
                    ?? throw new FileNotFoundException($"{path} could not be opened.");
                return Describe(document.Key, document.Language.Id, document.CurrentText);
            }
            case "readDocument":
            {
                string path = ExtensionHost.FromUri(Text("uri"));
                if (FindDocument(path) is { } open)
                    return Describe(open.Key, open.Language.Id, open.CurrentText);
                TextFile file = await Task.Run(() => TextFile.Load(path));
                return Describe(path, Ide.Languages.Detect(path, "", Ide.Settings.Get("files.associations", path)).Id, file.Text);
            }
            case "newDocument":
            {
                EditorDocument document = NewFile(Text("text"), parameters.GetString("languageId")) ?? throw new InvalidOperationException("The document could not be created.");
                return Describe(document.Key, document.Language.Id, document.CurrentText);
            }
            case "saveDocument":
                return await SaveAsync(Document());
            case "saveAll":
                await SaveAllAsync();
                return Ide.Documents.All(document => !document.IsModified);
            case "setLanguage":
                SetLanguage(Document(), Text("languageId"));
                return null;
            case "getLanguages":
                return ToArray(Ide.Languages.Languages.Select(language => language.Id));
            case "getCommands":
                return ToArray(CommandTable.All.Select(command => command.Id).Concat(ContributedCommands().Select(command => command.Id)).Distinct());
            case "executeCommand":
                // Commands of extensions stay in the host, so what is unknown here is unknown everywhere.
                return await RunOwnCommandAsync(Text("id"), parameters.Get("args") as JsonArray) is (true, var result) ? result
                    : throw new InvalidOperationException($"The command {Text("id")} does not exist.");
            case "findFiles":
                return await Task.Run(() => FindFiles(parameters));
            case "updateSetting":
                UpdateSetting(Text("name"), parameters.Get("value"), parameters.Get("target").AsInt() ?? 1);
                return null;
            case "readClipboard":
                return Clipboard.ContainsText() ? Clipboard.GetText() : "";
            case "writeClipboard":
                if (Text("text") is { Length: > 0 } copied)
                    Clipboard.SetText(copied);
                else
                    Clipboard.Clear();
                return null;
            case "openExternal":
                OpenUrl(Text("uri"));
                return true;
            case "output":
                if (parameters.Get("clear").AsBool() == true)
                    Ide.Write(Text("channel"), null);
                if (parameters.GetString("text") is { Length: > 0 } written)
                    Ide.WritePart(Text("channel"), written);
                if (parameters.Get("show").AsBool() == true)
                    ShowOutput(Text("channel"), false);
                return null;
            case "statusBarItem":
                SetExtensionItem(parameters.Get("id").AsInt() ?? 0, Text("text"), parameters.GetString("tooltip"), parameters.Get("visible").AsBool() == true,
                    parameters.GetString("command"), parameters.Get("arguments")?.DeepClone() as JsonArray);
                return null;
            case "statusMessage":
                IdleMessage = Text("text") is { Length: > 0 } message ? message : "Ready";
                return null;
            case "setSelection":
                if (Document().View is { } selected && parameters.Get("selections").Items().FirstOrDefault() is { } place)
                    selected.Editor.SetSelection(selected.GetPosition(Lsp.ReadPosition(place.Get("active"))), selected.GetPosition(Lsp.ReadPosition(place.Get("anchor"))));
                return null;
            case "reveal":
                if (Document().View is { } revealed)
                    revealed.Editor.ScrollRange(revealed.GetPosition(Lsp.ReadRange(parameters.Get("range")).Start), revealed.GetPosition(Lsp.ReadRange(parameters.Get("range")).End));
                return null;
            case "setContext":
                customContext[Text("key")] = parameters.Get("value") is { } value ? value.AsBool() ?? (object?)value.AsString() ?? (object?)value.AsNumber() ?? value.ToJsonString() : null;
                return null;
            default:
                throw new NotSupportedException($"Soulmate does not support {method} yet.");
        }
    }

    private static JsonObject Describe(string key, string languageId, string text) => new() { ["uri"] = ExtensionHost.ToUri(key), ["languageId"] = languageId, ["text"] = text };

    private async Task<JsonNode?> ShowMessageAsync(JsonNode? parameters)
    {
        string level = parameters.GetString("level") ?? "information", message = parameters.GetString("message") ?? "";
        string[] items = [.. parameters.Get("items").Strings()];
        if (parameters.Get("modal").AsBool() != true)
            return await notifications.ShowAsync(level, message, items) is { } index ? index : null;
        TaskDialogPage page = new()
        {
            Caption = "Soulmate", Heading = message, Text = parameters.GetString("detail"), AllowCancel = true,
            Icon = level switch { "error" => TaskDialogIcon.Error, "warning" => TaskDialogIcon.Warning, _ => TaskDialogIcon.Information }
        };
        TaskDialogButton[] buttons = [.. items.Select(item => new TaskDialogButton(item))];
        foreach (TaskDialogButton button in buttons)
            page.Buttons.Add(button);
        page.Buttons.Add(items.Length > 0 ? TaskDialogButton.Cancel : TaskDialogButton.OK);
        int chosen = Array.IndexOf(buttons, TaskDialog.ShowDialog(this, page));
        return chosen < 0 ? null : chosen;
    }

    private async Task<JsonNode?> ShowQuickPickAsync(JsonNode? parameters)
    {
        QuickItem[] items = [.. parameters.Get("items").Items().Select((item, index) => (Item: item, Index: index)).Where(entry => entry.Item.Get("separator").AsBool() != true)
            .Select(entry => new QuickItem(entry.Item.GetString("label") ?? "", string.Join("  ", new[] { entry.Item.GetString("description"), entry.Item.GetString("detail") }.Where(part => !string.IsNullOrEmpty(part))), entry.Index)
            { Checked = entry.Item.Get("picked").AsBool() == true })];
        bool many = parameters.Get("many").AsBool() == true;
        object? result = await ShowPickAsync(new QuickPick(Ide, text => Filter(items, text)) { AllowsSeveral = many, Placeholder = parameters.GetString("placeholder") ?? "" });
        return result switch
        {
            // Those that the filter hides stay chosen.
            QuickItem[] => new JsonArray([.. items.Where(item => item.Checked).Select(item => (JsonNode)(int)item.Value!)]),
            QuickItem item => (int)item.Value!,
            _ => null
        };
    }

    private JsonNode? ShowOpenDialog(JsonNode? parameters)
    {
        string title = parameters.GetString("title") ?? "Open", directory = parameters.GetString("directory") ?? "";
        bool many = parameters.Get("many").AsBool() == true;
        if (parameters.Get("folders").AsBool() == true)
        {
            using FolderBrowserDialog folders = new() { Description = title, UseDescriptionForTitle = true, InitialDirectory = directory, Multiselect = many };
            return folders.ShowDialog(this) == DialogResult.OK ? ToArray(folders.SelectedPaths) : null;
        }
        using OpenFileDialog dialog = new() { Title = title, Multiselect = many, InitialDirectory = directory, Filter = ReadFilter(parameters.Get("filters")) };
        return dialog.ShowDialog(this) == DialogResult.OK ? ToArray(dialog.FileNames) : null;
    }

    private static string ReadFilter(JsonNode? filters) => string.Join("|", (filters as JsonObject ?? new JsonObject())
        .Select(filter => $"{filter.Key.Replace('|', ' ')}|{string.Join(";", filter.Value.Strings().Select(extension => "*." + extension))}").Append("All files (*.*)|*.*"));

    private JsonArray FindFiles(JsonNode? parameters)
    {
        JsonNode? include = parameters.Get("include"), exclude = parameters.Get("exclude");
        bool Matches(JsonNode? pattern, string path)
        {
            string root = pattern.GetString("base") ?? Ide.Workspace.GetFolder(path)?.Path ?? "";
            return Workspace.IsInside(root, path) && Glob.IsMatch(pattern.GetString("pattern") ?? "**", Path.GetRelativePath(root, path).Replace('\\', '/'));
        }
        // As in VS Code, findFiles does not read .gitignore.
        return ToArray(FileIndex.Enumerate(Ide.Workspace, Ide.Settings, useIgnoreFiles: false).Where(path => Matches(include, path) && (exclude is null || !Matches(exclude, path)))
            .Take(parameters.Get("maximum").AsInt() ?? 100000));
    }

    private void UpdateSetting(string name, JsonNode? value, int target)
    {
        SettingsTarget place = target switch { 2 => SettingsTarget.Workspace, 3 => SettingsTarget.Folder, _ => SettingsTarget.User };
        if (place != SettingsTarget.User && Ide.Workspace.IsEmpty)
            place = SettingsTarget.User;
        Ide.Settings.Set(name, value?.DeepClone(), place);
        Ide.ApplySettings();
        CheckOpenFiles();
    }
}
