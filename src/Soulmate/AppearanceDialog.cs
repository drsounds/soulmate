using System.IO.Compression;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    internal static IReadOnlyList<string> AppearanceStyles => OfficeThemes.Select(item => item.Name).ToArray();
}

/// <summary>Allows plugins to contribute visual managers to the appearance selector.</summary>
public static class AppearanceVisualStyles
{
    private sealed record Registration(Func<WFCVisualManager> Create);
    private static readonly Dictionary<string, Registration> Factories = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(WFCAspectContext context, string name, Func<WFCVisualManager> create)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(create);
        Registration registration = new(create);
        lock (Factories)
        {
            if (MainFrame.AppearanceStyles.Contains(name, StringComparer.OrdinalIgnoreCase) || !Factories.TryAdd(name, registration))
                throw new ArgumentException("A visual style with that name is already registered.", nameof(name));
        }
        void Remove()
        {
            lock (Factories)
            {
                if (Factories.TryGetValue(name, out Registration? current) && ReferenceEquals(current, registration))
                    Factories.Remove(name);
            }
        }
        try { context.OnUndo(Remove); }
        catch { Remove(); throw; }
    }

    public static IReadOnlyList<string> Names
    {
        get { lock (Factories) return [.. Factories.Keys]; }
    }

    /// <summary>Creates a registered manager, or returns null if the name is not registered.</summary>
    public static WFCVisualManager? Create(string name)
    {
        Registration? registration;
        lock (Factories) Factories.TryGetValue(name, out registration);
        return registration?.Create();
    }
}

/// <summary>Applies optional WFC styling and the current frame colors to an ordinary dialog.</summary>
public static class AppearanceDialogFrame
{
    public static void Apply(Form dialog, Ide ide)
    {
        if (ide.Settings.GetBool("soulmate.themedDialogs"))
            WFCVisualStyle.ApplyToWindow(dialog);

        void Update()
        {
            if (!dialog.IsHandleCreated || dialog.IsDisposed || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                return;
            bool enabled = ide.Settings.GetBool("soulmate.themedFrame") && ide.Settings.GetBool("soulmate.themedDialogs");
            WFCColorTable colors = WFCVisualManager.GetInstance().ColorTable;
            Set(dialog.Handle, 35, enabled ? Rgb(colors.FrameGradientBegin) : uint.MaxValue);
            Set(dialog.Handle, 34, enabled ? Rgb(colors.FrameBorder) : uint.MaxValue);
            Set(dialog.Handle, 36, enabled ? Rgb(colors.FrameText) : uint.MaxValue);
        }

        void OnHandleCreated(object? sender, EventArgs e) => Update();
        void OnDisposed(object? sender, EventArgs e)
        {
            ide.SettingsChanged -= Update;
            ide.ThemeChanged -= Update;
            dialog.HandleCreated -= OnHandleCreated;
            dialog.Disposed -= OnDisposed;
        }
        ide.SettingsChanged += Update;
        ide.ThemeChanged += Update;
        dialog.HandleCreated += OnHandleCreated;
        dialog.Disposed += OnDisposed;
        Update();
    }

    private static uint Rgb(Color color) => (uint)(color.R | color.G << 8 | color.B << 16);

    private static void Set(nint handle, int attribute, uint color)
    {
        try { _ = DwmSetWindowAttribute(handle, attribute, ref color, sizeof(uint)); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref uint value, int size);
}

/// <summary>Edits appearance settings and user color schemes.</summary>
public sealed class AppearanceDialog : Form
{
    private readonly MainFrame main;
    private readonly ComboBox themes = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox styles = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox tint = new() { Text = "Tint toolbars with the color theme", AutoSize = true };
    private readonly CheckBox frame = new() { Text = "Styled title bar and borders", AutoSize = true };
    private readonly CheckBox dialogs = new() { Text = "Styled dialog frames", AutoSize = true };
    private readonly Button edit = new() { Text = "Edit..." };
    private readonly Button delete = new() { Text = "Delete" };
    private bool busy;

    private sealed record Choice(string Name, ThemeInfo? Theme, string? Setting = null)
    {
        public override string ToString() => Name;
    }

    /// <summary>Opens the appearance manager owned by <paramref name="main"/>.</summary>
    public static DialogResult Show(MainFrame main)
    {
        using AppearanceDialog dialog = new(main);
        return dialog.ShowDialog(main);
    }

    public AppearanceDialog(MainFrame main)
    {
        this.main = main;
        Text = "Appearance";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(600, 370);
        Size = new Size(710, 410);
        ShowInTaskbar = false;

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Color theme:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(themes, 1, 0);
        FlowLayoutPanel actions = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        Button create = new() { Text = "New copy..." };
        Button install = new() { Text = "Install..." };
        actions.Controls.AddRange([create, edit, delete, install]);
        layout.Controls.Add(actions, 1, 1);
        layout.Controls.Add(new Label { Text = "Visual style:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        layout.Controls.Add(styles, 1, 2);
        FlowLayoutPanel flags = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flags.Controls.AddRange([tint, frame, dialogs]);
        layout.Controls.Add(flags, 1, 3);
        Label hint = new() { AutoSize = true, MaximumSize = new Size(560, 0), Text = "Settings are saved for the user; workspace settings may override them." };
        layout.Controls.Add(hint, 1, 4);
        FlowLayoutPanel bottom = new() { AutoSize = true, Dock = DockStyle.Right, FlowDirection = FlowDirection.LeftToRight };
        Button apply = new() { Text = "Apply", AutoSize = true };
        Button close = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        bottom.Controls.AddRange([apply, close]);
        layout.Controls.Add(bottom, 1, 6);
        CancelButton = close;

        styles.Items.AddRange([.. MainFrame.AppearanceStyles, .. AppearanceVisualStyles.Names]);
        string style = main.Ide.Settings.GetString("soulmate.officeTheme");
        if (!styles.Items.Contains(style))
            styles.Items.Add(style);
        styles.SelectedItem = style;
        tint.Checked = main.Ide.Settings.GetBool("soulmate.tintToolbars");
        frame.Checked = main.Ide.Settings.GetBool("soulmate.themedFrame");
        dialogs.Checked = main.Ide.Settings.GetBool("soulmate.themedDialogs");
        Populate(main.Ide.Settings.GetString("workbench.colorTheme"));
        themes.SelectedIndexChanged += (_, _) => UpdateButtons();
        create.Click += async (_, _) => await EditSchemeAsync(false);
        edit.Click += async (_, _) => await EditSchemeAsync(true);
        delete.Click += async (_, _) => await DeleteAsync();
        install.Click += async (_, _) => await InstallAsync();
        apply.Click += (_, _) => ApplySettings();
        UpdateButtons();
        AppearanceDialogFrame.Apply(this, main.Ide);
    }

    private void Populate(string? selected)
    {
        themes.Items.Clear();
        themes.Items.Add(new Choice("No color theme (visual style only)", null));
        foreach (ThemeInfo theme in main.Ide.Languages.Themes.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase))
            themes.Items.Add(new Choice($"{theme.Label} ({(theme.IsDark ? "dark" : "light")})", theme));
        Choice? choice = themes.Items.Cast<Choice>().FirstOrDefault(c => c.Theme is { } t && (t.Id == selected || t.Label == selected));
        if (choice is null && !string.IsNullOrEmpty(selected))
        {
            choice = new Choice($"{selected} (not installed)", null, selected);
            themes.Items.Add(choice);
        }
        themes.SelectedItem = choice ?? themes.Items[0];
    }

    private ExtensionInfo? UserExtension(ThemeInfo? theme) => theme is null ? null : main.Ide.Store.Extensions.FirstOrDefault(e =>
        !e.IsBuiltIn && !e.DataOnly && ColorSchemes.IsUserScheme(e) && Workspace.IsInside(e.Directory, theme.Path)
        && Workspace.IsInside(main.Ide.Store.InstallDirectory, e.Directory));

    private void UpdateButtons()
    {
        bool user = UserExtension((themes.SelectedItem as Choice)?.Theme) is not null;
        edit.Enabled = delete.Enabled = user && !busy;
    }

    private void ApplySettings()
    {
        try
        {
            SettingsService settings = main.Ide.Settings;
            Choice? choice = themes.SelectedItem as Choice;
            string? id = choice?.Theme is { } theme ? (string.IsNullOrEmpty(theme.Id) ? theme.Label : theme.Id) : choice?.Setting;
            settings.Set("workbench.colorTheme", string.IsNullOrEmpty(id) ? null : JsonValue.Create(id));
            settings.Set("soulmate.officeTheme", JsonValue.Create(styles.SelectedItem?.ToString() ?? ""));
            settings.Set("soulmate.tintToolbars", JsonValue.Create(tint.Checked));
            settings.Set("soulmate.themedFrame", JsonValue.Create(frame.Checked));
            settings.Set("soulmate.themedDialogs", JsonValue.Create(dialogs.Checked));
            main.Ide.ApplySettings();
        }
        catch (Exception ex) { Error(ex); }
    }

    private async Task EditSchemeAsync(bool existing)
    {
        if (busy) return;
        try
        {
            ThemeInfo? theme = (themes.SelectedItem as Choice)?.Theme;
            if (existing && UserExtension(theme) is null) return;
            ColorScheme scheme = theme is null ? new ColorScheme { Name = "My color scheme" } : ColorScheme.From(theme);
            if (!existing) scheme.Name += " copy";
            using SchemeEditor editor = new(scheme, existing);
            AppearanceDialogFrame.Apply(editor, main.Ide);
            if (editor.ShowDialog(this) != DialogResult.OK) return;
            SaveScheme(editor.Scheme, existing ? UserExtension(theme) : null, existing ? theme : null);
            await ReloadAsync(editor.Scheme.Name);
        }
        catch (Exception ex) { Error(ex); }
    }

    private void SaveScheme(ColorScheme scheme, ExtensionInfo? existing, ThemeInfo? source = null)
    {
        string name = scheme.Name.Trim();
        string slug = string.Concat(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-');
        if (slug.Length == 0) throw new ArgumentException("The name must contain a letter or a digit.");
        string directory = Path.Combine(main.Ide.Store.InstallDirectory, $"{ColorSchemes.Publisher}.{slug}-1.0.0");
        if (existing is null)
        {
            CreateScheme(directory, slug, name, scheme);
            return;
        }
        if (existing is not null && !string.Equals(Path.GetFullPath(directory), Path.GetFullPath(existing.Directory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This scheme cannot be saved in place. Create a copy instead.");
        string manifest = Path.Combine(directory, "package.json"), theme = Path.Combine(directory, "themes", "color-theme.json");
        byte[]? oldManifest = File.Exists(manifest) ? File.ReadAllBytes(manifest) : null;
        byte[]? oldTheme = File.Exists(theme) ? File.ReadAllBytes(theme) : null;
        JsonObject? manifestData = null, themeData = null;
        if (existing is not null)
        {
            if (oldManifest is null || oldTheme is null || !string.Equals(Path.GetFullPath(source!.Path), Path.GetFullPath(theme), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This scheme is not in the editable format. Create a copy instead.");
            manifestData = Jsonc.ReadObject(manifest);
            themeData = Jsonc.ReadObject(theme);
            if (themeData["include"] is not null || themeData["settings"] is not null || themeData["tokenColors"] is JsonValue)
                throw new InvalidDataException("This scheme uses features that cannot be edited in place. Create a copy instead.");
            JsonNode[] entries = [.. manifestData["contributes"].Get("themes").Items()
                .Where(item => string.Equals(existing.Resolve(item.GetString("path")), theme, StringComparison.OrdinalIgnoreCase))];
            if (entries.Length == 0) throw new InvalidDataException("This scheme is not in the editable format. Create a copy instead.");
            foreach (JsonNode entry in entries) entry["uiTheme"] = scheme.IsDark ? "vs-dark" : "vs";
        }
        try
        {
            ColorSchemes.Save(main.Ide.Store.InstallDirectory, scheme);
            if (themeData is not null && manifestData is not null)
            {
                JsonObject saved = Jsonc.ReadObject(theme);
                if (themeData["colors"] is JsonObject originalColors && saved["colors"] is JsonObject savedColors)
                {
                    foreach ((string key, JsonNode? value) in originalColors)
                    {
                        if (!savedColors.ContainsKey(key) && ColorTheme.ParseColor(value.AsString()) is null)
                            savedColors[key] = value?.DeepClone();
                    }
                }
                foreach (string key in new[] { "name", "type", "colors", "tokenColors" })
                    themeData[key] = saved[key]?.DeepClone();
                File.WriteAllText(theme, themeData.ToJsonString(Jsonc.WriteOptions));
                File.WriteAllText(manifest, manifestData.ToJsonString(Jsonc.WriteOptions));
            }
        }
        catch
        {
            if (oldManifest is not null) File.WriteAllBytes(manifest, oldManifest);
            if (oldTheme is not null) File.WriteAllBytes(theme, oldTheme);
            throw;
        }
    }

    private static void CreateScheme(string directory, string slug, string name, ColorScheme scheme)
    {
        JsonObject colors = new();
        foreach ((string key, string value) in scheme.Colors)
        {
            if (ColorTheme.ParseColor(value) is null) throw new ArgumentException($"{key}: invalid color.");
            colors[key] = value;
        }
        JsonObject theme = new() { ["name"] = name, ["type"] = scheme.IsDark ? "dark" : "light",
            ["colors"] = colors, ["tokenColors"] = scheme.TokenColors.DeepClone() };
        JsonObject manifest = new()
        {
            ["name"] = slug, ["publisher"] = ColorSchemes.Publisher, ["version"] = "1.0.0", ["displayName"] = name,
            ["description"] = "A color theme of the user.", ["engines"] = new JsonObject { ["vscode"] = "^1.0.0" },
            ["contributes"] = new JsonObject { ["themes"] = new JsonArray(new JsonObject
            {
                ["label"] = name, ["uiTheme"] = scheme.IsDark ? "vs-dark" : "vs", ["path"] = "./themes/color-theme.json"
            }) }
        };
        Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        if (!CreateDirectory(directory, 0))
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 80 or 183)
                throw new InvalidOperationException("A scheme with this name or a similar name already exists. Choose another name.");
            throw new Win32Exception(error);
        }
        try
        {
            string themesDirectory = Path.Combine(directory, "themes");
            Directory.CreateDirectory(themesDirectory);
            WriteNew(Path.Combine(themesDirectory, "color-theme.json"), theme);
            WriteNew(Path.Combine(directory, "package.json"), manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another process may have added files, so leave the directory for inspection.
            throw new IOException($"The scheme was not fully created. Check \"{directory}\" before retrying.", ex);
        }
    }

    private static void WriteNew(string path, JsonObject value)
    {
        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using StreamWriter writer = new(stream);
        writer.Write(value.ToJsonString(Jsonc.WriteOptions));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, nint securityAttributes);

    private async Task DeleteAsync()
    {
        if (busy || (themes.SelectedItem as Choice)?.Theme is not { } theme || UserExtension(theme) is not { } extension) return;
        if (MessageBox.Show(this, $"Delete \"{extension.DisplayName}\" and its extension folder?", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            Directory.Delete(extension.Directory, true);
            await ReloadAsync(null);
        }
        catch (Exception ex) { Error(ex); }
    }

    private async Task InstallAsync()
    {
        if (busy) return;
        using OpenFileDialog file = new() { Title = "Install color theme", Filter = "Themes and extensions|*.vsix;*.json;*.tmTheme|All files|*.*" };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (Path.GetExtension(file.FileName).Equals(".vsix", StringComparison.OrdinalIgnoreCase))
            {
                if (MessageBox.Show(this, "Extensions may run code. Install only extensions you trust. Continue?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                using (ZipArchive archive = ZipFile.OpenRead(file.FileName))
                {
                    ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals("extension/package.json", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("The extension has no package.json.");
                    const int maximumManifest = 1024 * 1024;
                    if (entry.Length > maximumManifest) throw new InvalidDataException("The extension manifest is too large.");
                    using StreamReader reader = new(entry.Open());
                    char[] buffer = new char[maximumManifest + 1];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    if (count > maximumManifest) throw new InvalidDataException("The extension manifest is too large.");
                    JsonObject manifest = Jsonc.ParseObject(new string(buffer, 0, count));
                    string id = $"{manifest.GetString("publisher") ?? "undefined"}.{manifest.GetString("name") ?? ""}";
                    string directory = main.Ide.Store.InstallDirectory;
                    if (Directory.Exists(directory) && Directory.EnumerateDirectories(directory).Any(folder =>
                        ExtensionInfo.TryLoad(folder)?.Id.Equals(id, StringComparison.OrdinalIgnoreCase) == true))
                        throw new InvalidOperationException("This extension is already installed. Use the Extensions manager to update it.");
                }
                main.Ide.Store.Install(file.FileName);
                await ReloadAsync(null);
            }
            else
            {
                string name = Path.GetFileNameWithoutExtension(file.FileName);
                if (name.EndsWith("-color-theme", StringComparison.OrdinalIgnoreCase)) name = name[..^"-color-theme".Length];
                JsonObject json = Path.GetExtension(file.FileName).Equals(".tmTheme", StringComparison.OrdinalIgnoreCase) ? new() : Jsonc.ReadObject(file.FileName);
                ColorScheme scheme = ColorScheme.From(new ThemeInfo(json.GetString("name") ?? name, name, "vs", file.FileName));
                if (scheme.Colors.Count == 0 && scheme.TokenColors.Count == 0) throw new InvalidDataException("The file is not a color theme.");
                scheme.IsDark = json.GetString("type") is { } type ? type is "dark" or "hc"
                    : ColorTheme.ParseColor(scheme.Colors.GetValueOrDefault("editor.background")) is { } back && back.GetBrightness() < 0.5f;
                SaveScheme(scheme, null);
                await ReloadAsync(scheme.Name);
            }
        }
        catch (Exception ex) { Error(ex); }
    }

    private async Task ReloadAsync(string? selected)
    {
        busy = true;
        Enabled = false;
        try
        {
            await main.Ide.ReloadExtensionsAsync();
            if (!IsDisposed) Populate(selected ?? main.Ide.Settings.GetString("workbench.colorTheme"));
        }
        finally
        {
            busy = false;
            if (!IsDisposed) { Enabled = true; UpdateButtons(); }
        }
    }

    private void Error(Exception ex) => MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
}

internal sealed class SchemeEditor : Form
{
    private readonly TextBox name = new() { Dock = DockStyle.Fill };
    private readonly CheckBox dark = new() { Text = "Dark theme", AutoSize = true };
    private readonly DataGridView colors = new() { Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false };
    private readonly TextBox tokens = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = System.Windows.Forms.ScrollBars.Both, AcceptsReturn = true, AcceptsTab = true, WordWrap = false, Font = new Font("Consolas", 10) };
    public ColorScheme Scheme { get; private set; }

    public SchemeEditor(ColorScheme scheme, bool existing)
    {
        Scheme = scheme;
        Text = existing ? "Edit color scheme" : "New color scheme";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(750, 600);
        MinimumSize = new Size(500, 400);
        ShowInTaskbar = false;
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Name:", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
        layout.Controls.Add(name, 1, 0);
        layout.Controls.Add(dark, 1, 1);
        name.Text = scheme.Name;
        name.ReadOnly = existing;
        dark.Checked = scheme.IsDark;
        TabControl tabs = new() { Dock = DockStyle.Fill };
        TabPage ui = new("UI colors");
        TabPage token = new("Token colors (JSON)");
        colors.Columns.Add("key", "Color ID");
        colors.Columns.Add("value", "Color (#RRGGBB or #RRGGBBAA)");
        foreach ((string key, string value) in scheme.Colors.OrderBy(pair => pair.Key))
            colors.Rows.Add(key, value);
        ui.Controls.Add(colors);
        FlowLayoutPanel colorActions = new() { Dock = DockStyle.Top, AutoSize = true };
        Button pickColor = new() { Text = "Choose color...", AutoSize = true };
        colorActions.Controls.Add(pickColor);
        ui.Controls.Add(colorActions);
        pickColor.Click += (_, _) => ChooseColor();
        tokens.Text = scheme.TokenColors.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        token.Controls.Add(tokens);
        tabs.TabPages.AddRange([ui, token]);
        layout.Controls.Add(tabs, 0, 2);
        layout.SetColumnSpan(tabs, 2);
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Right };
        Button save = new() { Text = "Save", AutoSize = true };
        Button cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange([save, cancel]);
        layout.Controls.Add(buttons, 1, 3);
        CancelButton = cancel;
        save.Click += (_, _) => Save();
    }

    private void ChooseColor()
    {
        colors.EndEdit();
        if (colors.CurrentRow is not { } row) return;
        Color previous = ColorTheme.ParseColor(Convert.ToString(row.Cells[1].Value)) ?? Color.White;
        using ColorDialog picker = new() { Color = Color.FromArgb(previous.R, previous.G, previous.B), FullOpen = true };
        if (picker.ShowDialog(this) == DialogResult.OK)
            row.Cells[1].Value = ColorScheme.ToHex(Color.FromArgb(previous.A, picker.Color));
    }

    private void Save()
    {
        try
        {
            colors.EndEdit();
            if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("Enter a name for the scheme.");
            JsonArray rules = JsonNode.Parse(tokens.Text) as JsonArray ?? throw new ArgumentException("Token colors must be a JSON array.");
            ColorScheme result = new() { Name = name.Text.Trim(), IsDark = dark.Checked, TokenColors = rules };
            foreach (DataGridViewRow row in colors.Rows)
            {
                if (row.IsNewRow) continue;
                string key = Convert.ToString(row.Cells[0].Value)?.Trim() ?? "";
                string value = Convert.ToString(row.Cells[1].Value)?.Trim() ?? "";
                if (key.Length == 0 || ColorTheme.ParseColor(value) is null) throw new ArgumentException("Each color needs an ID and a valid hexadecimal color.");
                if (!result.Colors.TryAdd(key, value)) throw new ArgumentException($"The color ID \"{key}\" appears twice.");
            }
            Scheme = result;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
