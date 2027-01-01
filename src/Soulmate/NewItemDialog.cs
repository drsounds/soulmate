using Soulmate.Core;

namespace Soulmate;

internal sealed record NewItemChoice(object Type, string Title, string Description, string Category, Icon Icon, string DefaultName);

/// <summary>Chooses a project or a file template and its name and location.</summary>
internal sealed class NewItemDialog : Form
{
    private readonly TreeView categories = new() { Name = "TemplateCategories", Dock = DockStyle.Fill, HideSelection = false };
    private readonly ListView choices = new() { Name = "TemplateChoices", Dock = DockStyle.Fill, View = View.List, MultiSelect = false, HideSelection = false };
    private readonly ImageList images = new() { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(32, 32) };
    private readonly TextBox name = new() { Name = "ItemName", Dock = DockStyle.Fill };
    private readonly TextBox location = new() { Name = "ItemLocation", Dock = DockStyle.Fill };
    private readonly Label description = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly CheckBox newWindow = new() { Name = "OpenInNewWindow", Text = "Open in a new window", Checked = true, AutoSize = true };
    private readonly IReadOnlyList<NewItemChoice> all;
    private readonly bool project;
    private string? lastDefaultName;

    public NewItemDialog(string title, bool project, IEnumerable<NewItemChoice> items, string initialLocation)
    {
        this.project = project;
        all = [.. items];
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        MinimumSize = new Size(620, 420);
        Size = new Size(760, 550);
        choices.SmallImageList = images;
        location.Text = initialLocation;

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        TableLayoutPanel browser = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        browser.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        browser.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72));
        browser.Controls.Add(categories, 0, 0);
        browser.Controls.Add(choices, 1, 0);
        layout.Controls.Add(browser);
        layout.Controls.Add(description);

        TableLayoutPanel fields = new() { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 2 };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.Controls.Add(new Label { Text = "&Name:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        fields.Controls.Add(name, 1, 0);
        fields.SetColumnSpan(name, 2);
        fields.Controls.Add(new Label { Text = "&Location:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        fields.Controls.Add(location, 1, 1);
        Button browse = new() { Text = "Browse...", AutoSize = true };
        browse.Click += (_, _) => Browse();
        fields.Controls.Add(browse, 2, 1);
        layout.Controls.Add(fields);
        if (project)
            layout.Controls.Add(newWindow);
        else
            layout.Controls.Add(new Label { Text = "Leave location empty to create an untitled file.", AutoSize = true });
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        Button cancel = new() { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        Button create = new() { Name = "CreateItem", Text = project ? "Create" : "Add", AutoSize = true };
        create.Click += (_, _) => Accept();
        buttons.Controls.AddRange([cancel, create]);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = create;
        CancelButton = cancel;

        foreach (string category in all.Select(item => item.Category).Distinct(StringComparer.OrdinalIgnoreCase))
            categories.Nodes.Add(category);
        categories.AfterSelect += (_, _) => ShowCategory();
        choices.SelectedIndexChanged += (_, _) => SelectionChanged();
        choices.DoubleClick += (_, _) => Accept();
        if (categories.Nodes.Count > 0)
            categories.SelectedNode = categories.Nodes[0];
    }

    public NewItemChoice? Selected => choices.SelectedItems.Count == 0 ? null : choices.SelectedItems[0].Tag as NewItemChoice;
    public string ItemName => name.Text;
    public string DirectoryPath => location.Text.Trim();
    public bool OpenInNewWindow => newWindow.Checked;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (choices.Items.Count == 0 && categories.SelectedNode is not null)
            ShowCategory();
        if (choices.Items.Count > 0 && choices.SelectedItems.Count == 0)
            choices.Items[0].Selected = true;
        SelectionChanged();
    }

    private void ShowCategory()
    {
        choices.Items.Clear();
        images.Images.Clear();
        foreach (NewItemChoice choice in all.Where(item => item.Category.Equals(categories.SelectedNode?.Text, StringComparison.OrdinalIgnoreCase)))
        {
            images.Images.Add(choice.Icon);
            choices.Items.Add(new ListViewItem(choice.Title, images.Images.Count - 1) { Tag = choice });
        }
        if (choices.Items.Count > 0)
            choices.Items[0].Selected = true;
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        NewItemChoice? choice = Selected;
        description.Text = choice?.Description ?? "";
        if (choice is not null && (string.IsNullOrEmpty(name.Text) || name.Text == lastDefaultName))
            name.Text = choice.DefaultName;
        lastDefaultName = choice?.DefaultName;
    }

    private void Browse()
    {
        using FolderBrowserDialog dialog = new() { Description = "Choose a location", UseDescriptionForTitle = true };
        if (Directory.Exists(location.Text))
            dialog.SelectedPath = location.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK)
            location.Text = dialog.SelectedPath;
    }

    private void Accept()
    {
        if (Selected is null)
            return;
        if (!ProjectFolder.IsValidName(ItemName))
        {
            MessageBox.Show(this, "Enter a valid name.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            name.Focus();
            return;
        }
        if (project && DirectoryPath.Length == 0)
        {
            MessageBox.Show(this, "Choose a location.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            location.Focus();
            return;
        }
        try
        {
            if (DirectoryPath.Length > 0)
                _ = Path.GetFullPath(DirectoryPath);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            MessageBox.Show(this, exception.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            images.Dispose();
        base.Dispose(disposing);
    }
}
