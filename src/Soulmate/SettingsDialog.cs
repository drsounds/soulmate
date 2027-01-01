using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using Soulmate.Core;

namespace Soulmate;

/// <summary>Modal editors for user settings and a folder's VS Code configuration.</summary>
public static class SettingsDialogs
{
    /// <summary>Shows user settings. Returns true if any file was saved. Settings are applied as they are saved.</summary>
    public static bool ShowUser(MainFrame owner) => Show(owner, null);

    /// <summary>Shows project settings, allowing a folder to be selected in a multi-folder workspace.</summary>
    /// <returns>True if any file was saved. Settings are applied as they are saved.</returns>
    public static bool ShowProject(MainFrame owner)
    {
        IReadOnlyList<WorkspaceFolder> folders = owner.Ide.Workspace.Folders;
        if (folders.Count == 0)
        {
            MessageBox.Show(owner, "Open a folder before editing project settings.", "Project Settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        WorkspaceFolder folder = folders[0];
        if (folders.Count > 1)
        {
            using Form picker = new() { Text = "Select Project Folder", StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(460, 110) };
            ComboBox choices = new() { Left = 12, Top = 12, Width = 436, DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (WorkspaceFolder item in folders)
                choices.Items.Add($"{item.Name} — {item.Path}");
            choices.SelectedIndex = 0;
            Button ok = new() { Text = "OK", DialogResult = DialogResult.OK, Left = 292, Top = 55, Width = 75 };
            Button cancel = new() { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 373, Top = 55, Width = 75 };
            picker.Controls.AddRange([choices, ok, cancel]);
            picker.AcceptButton = ok;
            picker.CancelButton = cancel;
            AppearanceDialogFrame.Apply(picker, owner.Ide);
            if (picker.ShowDialog(owner) != DialogResult.OK)
                return false;
            folder = folders[choices.SelectedIndex];
        }
        return Show(owner, folder);
    }

    private static bool Show(MainFrame owner, WorkspaceFolder? folder)
    {
        try
        {
            using SettingsDialog dialog = new(owner, folder);
            dialog.ShowDialog(owner);
            return dialog.Saved;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(owner, exception.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }
}

internal sealed class SettingsDialog : Form
{
    private readonly Ide ide;
    private readonly bool project;
    private readonly string settingsPath;
    private JsonSettingsFile settings;
    private string? settingsSnapshot;
    private Dictionary<string, JsonNode?> original;
    private readonly List<SettingDescription> catalog;
    private readonly ListBox list = new() { Name = "SettingsList", Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox search = new() { Name = "SettingsSearch", Dock = DockStyle.Top, PlaceholderText = "Search settings" };
    private readonly Label heading = new() { Dock = DockStyle.Top, Height = 50, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly Label detail = new() { Dock = DockStyle.Top, Height = 88 };
    private readonly TextBox value = new() { Dock = DockStyle.Top };
    private readonly ComboBox choice = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, Visible = false };
    private readonly CheckBox boolean = new() { Name = "BooleanValue", Dock = DockStyle.Top, Text = "Enabled", Visible = false };
    private readonly Button set = new() { Text = "Set Value", AutoSize = true };
    private readonly Button reset = new() { Name = "ResetSetting", Text = "Reset", AutoSize = true };
    private readonly Button editJson = new() { Text = "Edit settings.json…", AutoSize = true };
    private readonly Dictionary<string, RawPage> rawPages = new(StringComparer.Ordinal);
    private SettingDescription? selected;
    private bool loading, editorDirty;

    public bool Saved { get; private set; }

    public SettingsDialog(MainFrame owner, WorkspaceFolder? folder)
    {
        ide = owner.Ide;
        project = folder is not null;
        settingsPath = project ? Path.Combine(folder!.VSCodeDirectory, "settings.json") : owner.Ide.Settings.UserFile;
        settingsSnapshot = Read(settingsPath);
        settings = new JsonSettingsFile(settingsPath);
        original = Snapshot(settings);
        catalog = [.. SettingsCatalog.Build(owner.Ide.Store.Extensions)];
        Text = project ? $"Project Settings — {folder!.Name}" : "User Settings";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(920, 660);
        MinimumSize = new Size(680, 460);
        ShowInTaskbar = false;

        TabControl tabs = new() { Dock = DockStyle.Fill };
        TabPage settingsTab = new("Settings");
        tabs.TabPages.Add(settingsTab);
        SplitContainer split = new() { Size = new Size(850, 500), Dock = DockStyle.Fill, SplitterDistance = 300 };
        split.Panel1.Controls.Add(list);
        split.Panel1.Controls.Add(search);
        Panel editor = new() { Dock = DockStyle.Fill, Padding = new Padding(12), AutoScroll = true };
        FlowLayoutPanel actions = new() { Dock = DockStyle.Top, Height = 45 };
        actions.Controls.AddRange([set, reset, editJson]);
        editor.Controls.Add(actions);
        editor.Controls.Add(boolean);
        editor.Controls.Add(choice);
        editor.Controls.Add(value);
        editor.Controls.Add(detail);
        editor.Controls.Add(heading);
        split.Panel2.Controls.Add(editor);
        settingsTab.Controls.Add(split);
        if (project)
        {
            foreach (string name in new[] { "tasks", "launch", "extensions" })
            {
                string path = Path.Combine(folder!.VSCodeDirectory, name + ".json");
                RawPage page = new(path);
                rawPages.Add(path, page);
                TabPage tab = new(name + ".json");
                tab.Controls.Add(page.Editor);
                tab.Controls.Add(new Label { Text = "Edit JSON with comments. Changes are validated before saving.", Dock = DockStyle.Top, Height = 25 });
                tabs.TabPages.Add(tab);
            }
        }
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        Button cancel = new() { Text = "Cancel", AutoSize = true };
        Button ok = new() { Text = "OK", AutoSize = true };
        Button apply = new() { Name = "ApplySettings", Text = "Apply", AutoSize = true };
        buttons.Controls.AddRange([cancel, ok, apply]);
        Controls.Add(tabs);
        Controls.Add(buttons);
        CancelButton = cancel;
        cancel.Click += (_, _) => Close();
        ok.Click += (_, _) => { if (Save()) { DialogResult = DialogResult.OK; Close(); } };
        apply.Click += (_, _) => Save();
        search.TextChanged += (_, _) => Populate();
        list.SelectedIndexChanged += (_, _) => SelectSetting();
        value.TextChanged += (_, _) => { if (!loading) editorDirty = true; };
        choice.SelectedIndexChanged += (_, _) => { if (!loading) editorDirty = true; };
        boolean.CheckedChanged += (_, _) => { if (!loading) editorDirty = true; };
        set.Click += (_, _) => Stage();
        reset.Click += (_, _) => { if (selected is not null) { settings.Set(selected.Name, null); ShowSelected(); } };
        editJson.Click += (_, _) => EditSettingsJson();
        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK && (settings.IsModified || editorDirty || rawPages.Values.Any(page => page.Modified))
                && MessageBox.Show(this, "Discard unsaved changes?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                e.Cancel = true;
        };
        Populate();
        AppearanceDialogFrame.Apply(this, ide);
    }

    private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
    private static Dictionary<string, JsonNode?> Snapshot(JsonSettingsFile file) =>
        file.Names.ToDictionary(name => name, name => file.Get(name)?.DeepClone(), StringComparer.Ordinal);

    private void Populate()
    {
        if (editorDirty && !Stage())
            return;
        string? previous = selected?.Name;
        IEnumerable<SettingDescription> entries = catalog.Concat(settings.Names.Where(name => catalog.All(item => item.Name != name))
            .Select(name => SettingDescription.FromValue(name, "Other", settings.Get(name))));
        loading = true;
        list.Items.Clear();
        foreach (SettingDescription entry in entries.OrderBy(item => item.Category).ThenBy(item => item.Name))
            if ($"{entry.Category} {entry.Name} {entry.Description}".Contains(search.Text, StringComparison.OrdinalIgnoreCase))
                list.Items.Add(entry);
        list.DisplayMember = nameof(SettingDescription.Name);
        int index = Enumerable.Range(0, list.Items.Count).FirstOrDefault(i => ((SettingDescription)list.Items[i]).Name == previous, -1);
        list.SelectedIndex = index >= 0 ? index : list.Items.Count > 0 ? 0 : -1;
        loading = false;
        selected = list.SelectedItem as SettingDescription;
        ShowSelected();
    }

    private void SelectSetting()
    {
        if (loading)
            return;
        if (editorDirty && !Stage())
        {
            loading = true;
            list.SelectedItem = selected;
            loading = false;
            return;
        }
        selected = list.SelectedItem as SettingDescription;
        ShowSelected();
    }

    private void ShowSelected()
    {
        loading = true;
        editorDirty = false;
        SettingDescription? entry = selected;
        bool allowed = entry is not null && !(project && SettingsService.IsUserOnly(entry.Name));
        bool complex = entry?.Type is not ("string" or "number" or "integer" or "boolean");
        JsonNode? current = entry is null ? null : settings.Contains(entry.Name) ? settings.Get(entry.Name) : entry.Default;
        heading.Text = entry is null ? "No settings found" : $"{entry.Category}  ›  {entry.Name}";
        detail.Text = entry is null ? "" : $"{entry.Description}\r\n{(settings.Contains(entry.Name) ? "Configured" : "Not configured (showing default)")}"
            + (allowed ? complex ? "\r\nEdit complex values in the JSONC editor to preserve comments." : "" : "\r\nThis setting can only be changed in user settings.");
        value.Visible = allowed && !complex && entry!.Type != "boolean" && (entry.Type != "string" || entry.Choices.Count == 0);
        choice.Visible = allowed && !complex && entry!.Type == "string" && entry.Choices.Count > 0;
        if (choice.Visible) value.Visible = false;
        boolean.Visible = allowed && entry!.Type == "boolean";
        set.Enabled = allowed && !complex;
        reset.Enabled = allowed && settings.Contains(entry!.Name);
        value.Text = entry?.Type == "string" ? current.AsString() ?? "" : current?.ToJsonString() ?? "";
        choice.Items.Clear();
        if (entry is not null)
        {
            choice.Items.AddRange(entry.Choices.Cast<object>().ToArray());
            string? existing = current.AsString();
            if (existing is not null && !choice.Items.Contains(existing))
                choice.Items.Add(existing);
            choice.SelectedItem = existing;
        }
        boolean.Checked = current.AsBool() == true;
        loading = false;
    }

    private bool Stage()
    {
        if (!editorDirty || selected is null)
            return true;
        try
        {
            JsonNode? node = selected.Type switch
            {
                "boolean" => JsonValue.Create(boolean.Checked),
                "string" => JsonValue.Create(choice.Visible ? choice.SelectedItem?.ToString() ?? throw new JsonException("Select a value.") : value.Text),
                "number" or "integer" => Jsonc.Parse(value.Text),
                _ => throw new JsonException("Edit this value in the JSONC editor.")
            };
            if (selected.Type is "number" or "integer" && node?.GetValueKind() != JsonValueKind.Number)
                throw new JsonException("Enter a valid JSON number.");
            settings.Set(selected.Name, node);
            ShowSelected();
            return true;
        }
        catch (JsonException exception)
        {
            MessageBox.Show(this, exception.Message, "Invalid setting", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void EditSettingsJson()
    {
        if (editorDirty && !Stage())
            return;
        if (settings.IsModified)
        {
            MessageBox.Show(this, "Apply or reset your pending settings before opening the JSONC editor.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            RawPage page = new(settingsPath);
            using Form dialog = new() { Text = settingsPath, StartPosition = FormStartPosition.CenterParent, Size = new Size(800, 600), ShowInTaskbar = false };
            Button save = new() { Text = "Save", Dock = DockStyle.Bottom, Height = 35 };
            dialog.Controls.Add(page.Editor);
            dialog.Controls.Add(save);
            dialog.FormClosing += (_, e) =>
            {
                if (page.Modified && MessageBox.Show(dialog, "Discard unsaved changes?", "Settings", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    e.Cancel = true;
            };
            AppearanceDialogFrame.Apply(dialog, ide);
            save.Click += (_, _) =>
            {
                try
                {
                    if (page.Modified)
                    {
                        page.Validate();
                        page.Save();
                        Saved = true;
                        settingsSnapshot = Read(settingsPath);
                        settings = new JsonSettingsFile(settingsPath);
                        original = Snapshot(settings);
                        ide.ApplySettings();
                        Populate();
                    }
                    dialog.Close();
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                { MessageBox.Show(dialog, exception.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            dialog.ShowDialog(this);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, exception.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private bool Save()
    {
        if (!Stage())
            return false;
        try
        {
            RawPage[] changed = [.. rawPages.Values.Where(page => page.Modified)];
            foreach (RawPage page in changed)
                page.Validate();
            if (settings.IsModified)
            {
                if (Read(settingsPath) != settingsSnapshot)
                    throw new IOException($"{settingsPath} has changed on disk. Reopen the dialog before saving.");
                if (settingsSnapshot is { } text && !string.IsNullOrWhiteSpace(text.TrimStart('\uFEFF')) && Jsonc.Parse(text) is not JsonObject)
                    throw new JsonException($"{settingsPath} must contain a JSON object.");
            }
            foreach (RawPage page in changed)
                page.CheckUnchanged();
            if (settings.IsModified)
            {
                string text = settingsSnapshot ?? "";
                foreach (string name in original.Keys.Union(settings.Names).ToArray())
                {
                    if (!settings.Contains(name))
                        text = RemoveProperty(text, name);
                    else if (!original.TryGetValue(name, out JsonNode? old) || !JsonNode.DeepEquals(old, settings.Get(name)))
                        text = Jsonc.SetProperty(text, name, settings.Get(name));
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!);
                File.WriteAllText(settingsPath, text);
                Saved = true;
                settingsSnapshot = Read(settingsPath);
                settings = new JsonSettingsFile(settingsPath);
                original = Snapshot(settings);
                ide.ApplySettings();
            }
            foreach (RawPage page in changed)
            {
                page.Save();
                Saved = true;
            }
            ShowSelected();
            return true;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Could not save settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    // Remove only the property and a comma, not the comments between neighboring properties.
    private static string RemoveProperty(string text, string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text.TrimStart('\uFEFF'));
        Utf8JsonReader reader = new(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("The file does not contain a JSON object.");
        int previousEnd = -1;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            int start = (int)reader.TokenStartIndex;
            bool match = reader.ValueTextEquals(name);
            if (!reader.Read())
                throw new JsonException("Missing property value.");
            reader.Skip();
            int end = (int)reader.BytesConsumed;
            if (!match)
            {
                previousEnd = end;
                continue;
            }
            int comma = FindComma(bytes, end, bytes.Length);
            if (comma < 0 && previousEnd >= 0)
                comma = FindComma(bytes, previousEnd, start);
            string comments = Comments(bytes.AsSpan(start, end - start));
            using MemoryStream result = new();
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i == start)
                {
                    byte[] kept = Encoding.UTF8.GetBytes(comments);
                    result.Write(kept);
                }
                if (i != comma && (i < start || i >= end))
                    result.WriteByte(bytes[i]);
            }
            return Encoding.UTF8.GetString(result.ToArray());
        }
        return text;
    }

    private static int FindComma(byte[] bytes, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            if (bytes[i] == '/' && i + 1 < end && bytes[i + 1] == '/')
            {
                i += 2;
                while (i < end && bytes[i] != '\n') i++;
                continue;
            }
            if (bytes[i] == '/' && i + 1 < end && bytes[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < end && !(bytes[i] == '*' && bytes[i + 1] == '/')) i++;
                i++;
                continue;
            }
            return bytes[i] == ',' ? i : -1;
        }
        return -1;
    }

    private static string Comments(ReadOnlySpan<byte> bytes)
    {
        StringBuilder result = new();
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == '"')
            {
                for (i++; i < bytes.Length; i++)
                {
                    if (bytes[i] == '\\') i++;
                    else if (bytes[i] == '"') break;
                }
            }
            else if (bytes[i] == '/' && i + 1 < bytes.Length && bytes[i + 1] is (byte)'/' or (byte)'*')
            {
                int start = i;
                bool line = bytes[++i] == '/';
                if (line)
                    while (i < bytes.Length && bytes[i] != '\n' && bytes[i] != '\r') i++;
                else
                {
                    i++;
                    while (i + 1 < bytes.Length && !(bytes[i] == '*' && bytes[i + 1] == '/')) i++;
                    i = Math.Min(i + 2, bytes.Length);
                }
                result.Append(Encoding.UTF8.GetString(bytes[start..i])).Append('\n');
                i--;
            }
        }
        return result.ToString();
    }

    private sealed class RawPage
    {
        private readonly string path;
        private string? snapshot;
        private string initial;
        public TextBox Editor { get; } = new() { Name = "JsonEditor", Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, AcceptsTab = true,
            ScrollBars = System.Windows.Forms.ScrollBars.Both, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 10) };
        public bool Modified => Editor.Text != initial;

        public RawPage(string path)
        {
            this.path = path;
            snapshot = Read(path);
            Editor.Text = snapshot ?? "{\r\n}\r\n";
            initial = Editor.Text;
        }

        public void Validate()
        {
            if (Jsonc.Parse(Editor.Text) is not JsonObject)
                throw new JsonException($"{path} must contain a JSON object.");
        }

        public void CheckUnchanged()
        {
            if (Read(path) != snapshot)
                throw new IOException($"{path} has changed on disk. Reopen the dialog before saving.");
        }

        public void Save()
        {
            CheckUnchanged();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, Editor.Text);
            snapshot = Read(path);
            initial = Editor.Text;
        }
    }
}
