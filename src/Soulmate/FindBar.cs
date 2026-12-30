using System.Text.RegularExpressions;
using DrSounds.WFC;
using ScintillaNET;
using Soulmate.Core;

namespace Soulmate;

/// <summary>Finds and replaces text in one editor, on a toolbar above the text.</summary>
public sealed class FindBar : UserControl
{
    private const int MaximumMatches = 20000;
    private readonly EditorView view;
    private readonly ToolStrip findStrip = CreateStrip(), replaceStrip = CreateStrip();
    private readonly ToolStripTextBox findBox = new() { AutoSize = false, Width = 260, BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle };
    private readonly ToolStripTextBox replaceBox = new() { AutoSize = false, Width = 260, BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle };
    private readonly ToolStripButton caseButton = new("Aa") { CheckOnClick = true, ToolTipText = "Match Case" };
    private readonly ToolStripButton wordButton = new("ab|") { CheckOnClick = true, ToolTipText = "Match Whole Word" };
    private readonly ToolStripButton regexButton = new(".*") { CheckOnClick = true, ToolTipText = "Use Regular Expression" };
    private readonly ToolStripLabel countLabel = new("") { AutoSize = false, Width = 110, TextAlign = ContentAlignment.MiddleLeft };
    private List<(int Start, int Length)> matches = [];

    public FindBar(EditorView view)
    {
        this.view = view;
        findBox.Size = replaceBox.Size = new Size(LogicalToDeviceUnits(260), findBox.Height);
        countLabel.Width = LogicalToDeviceUnits(110);
        ToolStripButton previous = new("Previous", Icons.Get("back")) { DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = "Previous Match (Shift+F3)" };
        ToolStripButton next = new("Next", Icons.Get("forward")) { DisplayStyle = ToolStripItemDisplayStyle.Image, ToolTipText = "Next Match (F3)" };
        ToolStripButton close = new("✕") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Close (Esc)" };
        previous.Click += (_, _) => FindNext(true);
        next.Click += (_, _) => FindNext(false);
        close.Click += (_, _) => view.HideFind();
        findStrip.Items.AddRange([new ToolStripLabel("Find:") { AutoSize = false, Width = LogicalToDeviceUnits(60), TextAlign = ContentAlignment.MiddleRight }, findBox,
            caseButton, wordButton, regexButton, new ToolStripSeparator(), previous, next, countLabel, close]);
        ToolStripButton replace = new("Replace"), replaceAll = new("Replace All");
        replace.Click += (_, _) => Replace();
        replaceAll.Click += (_, _) => ReplaceAll();
        replaceStrip.Items.AddRange([new ToolStripLabel("Replace:") { AutoSize = false, Width = LogicalToDeviceUnits(60), TextAlign = ContentAlignment.MiddleRight }, replaceBox, replace, replaceAll]);
        Controls.Add(replaceStrip);
        Controls.Add(findStrip);
        findBox.TextChanged += (_, _) => Search(true);
        foreach (ToolStripButton option in new[] { caseButton, wordButton, regexButton })
            option.CheckedChanged += (_, _) => Search(true);
    }

    private static ToolStrip CreateStrip() => new() { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, CanOverflow = true };

    public TextBoxBase? FocusedTextBox => findBox.Focused ? findBox.TextBox : replaceBox.Focused ? replaceBox.TextBox : null;

    public void ApplyTheme(ColorTheme theme)
    {
        foreach (ToolStripTextBox box in new[] { findBox, replaceBox })
        {
            box.BackColor = theme.Get("input.background") is { } back ? theme.Opaque(back) : SystemColors.Window;
            box.ForeColor = theme.Get("input.foreground") is { } fore ? theme.Opaque(fore) : theme.Foreground;
        }
    }

    public void Open(bool replace)
    {
        replaceStrip.Visible = replace;
        Visible = true;
        Height = findStrip.PreferredSize.Height + (replace ? replaceStrip.PreferredSize.Height : 0);
        string selected = view.Editor.SelectedText;
        if (selected.Length > 0 && !selected.Contains('\n'))
            findBox.Text = selected;
        findBox.Focus();
        findBox.SelectAll();
        Search(false);
    }

    public new void TextChanged()
    {
        if (Visible)
            Search(false);
    }

    private Regex? CreateRegex()
    {
        if (findBox.Text.Length == 0)
            return null;
        try
        {
            return new SearchQuery(findBox.Text, regexButton.Checked, caseButton.Checked, wordButton.Checked, "").CreateRegex();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void Search(bool moveToMatch)
    {
        matches = [];
        Regex? regex = CreateRegex();
        string? problem = regex is null && findBox.Text.Length > 0 ? "Not valid" : null;
        if (regex is not null)
        {
            try
            {
                foreach (Match match in new Regex(regex.ToString(), regex.Options | RegexOptions.Multiline, regex.MatchTimeout).Matches(view.Editor.Text))
                {
                    if (match.Length > 0)
                        matches.Add((match.Index, match.Length));
                    if (matches.Count >= MaximumMatches)
                        break;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                problem = "Too slow";
            }
        }
        view.MarkMatches(matches);
        if (moveToMatch && matches.Count > 0)
        {
            int start = view.Editor.SelectionStart;
            int index = matches.FindIndex(match => match.Start >= start);
            Show(index < 0 ? 0 : index, false);
        }
        else
            countLabel.Text = problem ?? (matches.Count == 0 ? findBox.Text.Length > 0 ? "No results" : "" : $"{matches.Count} results");
    }

    public void FindNext(bool backwards)
    {
        if (findBox.Text.Length == 0)
        {
            Open(false);
            return;
        }
        Search(false);
        if (matches.Count == 0)
            return;
        int start = view.Editor.SelectionStart, end = view.Editor.SelectionEnd;
        int index = backwards ? matches.FindLastIndex(match => match.Start < start) : matches.FindIndex(match => match.Start >= Math.Max(end, start + (start == end ? 0 : 1)));
        Show(index < 0 ? backwards ? matches.Count - 1 : 0 : index, !ContainsFocus);
    }

    private void Show(int index, bool focus)
    {
        (int start, int length) = matches[index];
        view.Select(new TextRange(view.GetTextPosition(start), view.GetTextPosition(start + length)), focus);
        countLabel.Text = $"{index + 1} of {matches.Count}";
    }

    private string GetReplacement(Regex regex, string found) => regexButton.Checked ? regex.Replace(found, replaceBox.Text, 1) : replaceBox.Text;

    private void Replace()
    {
        Scintilla editor = view.Editor;
        if (CreateRegex() is not { } regex)
            return;
        int start = editor.SelectionStart;
        if (matches.Contains((start, editor.SelectionEnd - start)))
        {
            string replacement = GetReplacement(regex, editor.SelectedText);
            editor.SetTargetRange(start, editor.SelectionEnd);
            editor.ReplaceTarget(replacement);
            editor.SetEmptySelection(start + replacement.Length);
        }
        FindNext(false);
    }

    private void ReplaceAll()
    {
        if (CreateRegex() is not { } regex)
            return;
        Search(false);
        Scintilla editor = view.Editor;
        int count = matches.Count;
        editor.BeginUndoAction();
        foreach ((int start, int length) in Enumerable.Reverse(matches))
        {
            string replacement = GetReplacement(regex, editor.GetTextRange(start, length));
            editor.SetTargetRange(start, start + length);
            editor.ReplaceTarget(replacement);
        }
        editor.EndUndoAction();
        Search(false);
        countLabel.Text = $"{count} replaced";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                view.HideFind();
                return true;
            case Keys.Enter when replaceBox.Focused:
                Replace();
                return true;
            case Keys.Enter or Keys.Shift | Keys.Enter:
                FindNext(keyData.HasFlag(Keys.Shift));
                return true;
            case Keys.Control | Keys.Alt | Keys.Enter:
                ReplaceAll();
                return true;
            case Keys.Tab or Keys.Shift | Keys.Tab when replaceStrip.Visible:
                (findBox.Focused ? replaceBox : findBox).Focus();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
