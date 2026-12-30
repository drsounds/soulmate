using System.Drawing.Printing;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DrSounds.WFC;
using ScintillaNET;
using Soulmate.Core;
using TextMateSharp.Grammars;

namespace Soulmate;

/// <summary>Edits a document with Scintilla, a native editor control. Grammars and themes of VS Code color the text.</summary>
public sealed class EditorView : WFCView
{
    private const int ProblemIndicator = 8, SearchIndicator = 20;
    private const int FirstOwnStyle = 40, LastStyle = 255;
    private const int HighlightLimit = 8 << 20;
    private readonly Ide ide;
    private readonly System.Windows.Forms.Timer changeTimer = new() { Interval = 250 };
    private readonly Dictionary<TokenStyle, int> styles = [];
    private readonly List<IStateStack?> lineStates = [];
    private readonly List<StyledToken> tokens = [];
    private readonly FindBar findBar;
    private EditorDocument? document;
    private IGrammar? grammar;
    private CancellationTokenSource? completionStop, hoverStop;
    private Dictionary<string, CompletionEntry> completions = [];
    private (string Open, string Close)[] pairs = [];
    private bool wrap, updating;

    public EditorView(Ide ide)
    {
        this.ide = ide;
        // Without this, Scintilla loses its text when the tabs create their windows again.
        Scintilla.SetDestroyHandleBehavior(true);
        Editor.Dock = DockStyle.Fill;
        Editor.BorderStyle = ScintillaNET.BorderStyle.None;
        findBar = new FindBar(this) { Dock = DockStyle.Top, Visible = false };
        Controls.Add(Editor);
        Controls.Add(findBar);
        ConfigureEditor();
        changeTimer.Tick += (_, _) => FlushChanges();
        ide.SettingsChanged += ApplySettings;
        ide.ThemeChanged += ApplyTheme;
        ide.ProblemsChanged += ShowProblems;
    }

    public Scintilla Editor { get; } = new();
    public bool IsInitialized { get; private set; }
    public EditorDocument? TextDocument => Document as EditorDocument;
    public LanguageInfo Language => TextDocument?.Language ?? ide.Languages.Get("plaintext");
    public bool WordWrap
    {
        get => wrap;
        set
        {
            wrap = value;
            Editor.WrapMode = value ? WrapMode.Word : WrapMode.None;
        }
    }

    /// <summary>Occurs when the caret or the selection moves.</summary>
    public event Action<EditorView>? SelectionChanged;
    public event Action<EditorView>? Closed;

    // --- Set up ----------------------------------------------------------------------------------

    private void ConfigureEditor()
    {
        Editor.LexerName = "";
        Editor.EolMode = Eol.CrLf;
        Editor.MultipleSelection = true;
        Editor.AdditionalSelectionTyping = true;
        Editor.MultiPaste = MultiPaste.Each;
        Editor.MouseSelectionRectangularSwitch = true;
        Editor.VirtualSpaceOptions = VirtualSpace.RectangularSelection;
        Editor.ScrollWidth = 1;
        Editor.ScrollWidthTracking = true;
        Editor.EndAtLastLine = false;
        Editor.TabIndents = true;
        Editor.BackspaceUnindents = false;
        Editor.MouseDwellTime = 450;
        Editor.AutoCSeparator = '\n';
        Editor.AutoCTypeSeparator = '\u0001';
        Editor.AutoCIgnoreCase = true;
        Editor.AutoCMaxHeight = 12;
        Editor.AutoCMaxWidth = 70;
        Editor.AutoCOrder = Order.PerformSort;
        Editor.AutomaticFold = AutomaticFold.Show | AutomaticFold.Click | AutomaticFold.Change;
        Editor.UsePopup(false);
        // SC_TECHNOLOGY_DIRECTWRITEDC, which the enumeration lacks: the text of DirectWrite without the flicker of Direct2D.
        Editor.Technology = (Technology)3;
        Editor.FontQuality = FontQuality.LcdOptimized;
        Editor.Margins[0].Type = MarginType.Number;
        Editor.Margins[1].Width = 0;
        Editor.Margins[2].Type = MarginType.Symbol;
        Editor.Margins[2].Mask = Marker.MaskFolders;
        Editor.Margins[2].Sensitive = true;
        // Letters with Ctrl that have no command would insert control characters.
        foreach (Keys key in Enumerable.Range((int)Keys.A, 26).Select(value => (Keys)value).Except([Keys.A, Keys.C, Keys.V, Keys.X, Keys.Y, Keys.Z]))
        {
            Editor.AssignCmdKey(Keys.Control | key, Command.Null);
            Editor.AssignCmdKey(Keys.Control | Keys.Shift | key, Command.Null);
        }
        Editor.AssignCmdKey(Keys.Control | Keys.Shift | Keys.Z, Command.Redo);

        Editor.StyleNeeded += (_, e) => Highlight(e.Position);
        Editor.SavePointLeft += (_, _) => SetModified(true);
        Editor.SavePointReached += (_, _) => SetModified(false);
        Editor.TextChanged += (_, _) =>
        {
            if (updating || !IsInitialized)
                return;
            changeTimer.Stop();
            changeTimer.Start();
            UpdateLineNumberWidth();
        };
        Editor.UpdateUI += (_, e) =>
        {
            if (e.Change.HasFlag(UpdateChange.Selection))
                UpdateSelection();
        };
        Editor.CharAdded += (_, e) => CharacterAdded((char)e.Char);
        Editor.AutoCSelection += (_, e) =>
        {
            if (!completions.TryGetValue(e.Text, out CompletionEntry? entry))
                return;
            Editor.AutoCCancel();
            BeginInvoke(() => Insert(entry, e.Position));
        };
        Editor.DwellStart += (_, e) => _ = ShowHoverAsync(e.Position, true);
        Editor.DwellEnd += (_, _) => CancelHover();
        Editor.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right)
                return;
            // As in VS Code, a right click outside of the selection moves the caret.
            int position = Editor.CharPositionFromPoint(e.X, e.Y);
            if (position < Editor.SelectionStart || position > Editor.SelectionEnd)
                Editor.SetEmptySelection(position);
        };
        Editor.AllowDrop = true;
    }

    public void SetContextMenu(ContextMenuStrip menu) => Editor.ContextMenuStrip = menu;

    public override void OnInitialUpdate()
    {
        base.OnInitialUpdate();
        document = TextDocument!;
        string text = document.TakeLoadedText();
        ReplaceText(text, true);
        document.SetModified(false);
        IsInitialized = true;
        ApplyLanguage();
        ide.Add(document);
        ShowProblems();
        Editor.Focus();
    }

    /// <summary>Replaces the whole text, such as after the file has changed on the disk.</summary>
    public void ReplaceText(string text, bool isSaved)
    {
        updating = true;
        int position = Editor.CurrentPosition, line = Editor.FirstVisibleLine;
        Editor.EolMode = DetectEol(text);
        Editor.Text = text;
        if (isSaved)
        {
            Editor.EmptyUndoBuffer();
            Editor.SetSavePoint();
        }
        Editor.SetEmptySelection(Math.Min(position, Editor.TextLength));
        Editor.FirstVisibleLine = line;
        updating = false;
        UpdateFolding();
        UpdateLineNumberWidth();
        if (IsInitialized)
            ide.Changed(document!);
    }

    private Eol DetectEol(string text)
    {
        int lineFeed = text.IndexOf('\n');
        if (lineFeed >= 0)
            return lineFeed > 0 && text[lineFeed - 1] == '\r' ? Eol.CrLf : Eol.Lf;
        return ide.Settings.GetString("files.eol", document?.FilePath) == "\n" ? Eol.Lf : Eol.CrLf;
    }

    /// <summary>Uses the language of the document after it has changed.</summary>
    public void ApplyLanguage()
    {
        pairs = [.. Language.AutoClosingPairs.Where(pair => pair.Open.Length == 1 && pair.Close.Length == 1)];
        ApplySettings();
        ApplyTheme();
        SelectionChanged?.Invoke(this);
    }

    public void ApplySettings()
    {
        if (document is null)
            return;
        string? path = document.FilePath;
        string language = Language.Id;
        SettingsService settings = ide.Settings;
        int tabSize = Math.Clamp(settings.GetInt("editor.tabSize", 4, path, language), 1, 16);
        bool spaces = settings.GetBool("editor.insertSpaces", path, language);
        if (settings.GetBool("editor.detectIndentation", path, language))
            (spaces, tabSize) = DetectIndentation(spaces, tabSize);
        Editor.UseTabs = !spaces;
        Editor.TabWidth = tabSize;
        Editor.IndentWidth = tabSize;
        WordWrap = settings.GetString("editor.wordWrap", path, language) is "on" or "bounded" or "wordWrapColumn";
        Editor.ViewWhitespace = settings.GetString("editor.renderWhitespace", path, language) is "all" or "boundary" or "trailing" ? WhitespaceMode.VisibleAlways : WhitespaceMode.Invisible;
        Editor.IndentationGuides = settings.GetBool("editor.guides.indentation", path, language) ? IndentView.LookBoth : IndentView.None;
#pragma warning disable CS0618 // The suggested property would also need a color for "none".
        Editor.CaretLineVisible = settings.GetString("editor.renderLineHighlight", path, language) is "line" or "all";
#pragma warning restore CS0618
        Editor.CaretStyle = CaretStyle.Line;
        Editor.CaretWidth = Math.Clamp(settings.GetInt("editor.cursorWidth", 2, path, language), 1, 20);
        Editor.Margins[2].Width = settings.GetBool("editor.folding", path, language) ? LogicalToDeviceUnits(14) : 0;
        int[] rulers = [.. settings.Get("editor.rulers", path, language).Items().Select(item => item.AsInt() ?? item["column"].AsInt() ?? 0).Where(column => column > 0)];
        Editor.EdgeMode = rulers.Length > 0 ? EdgeMode.MultiLine : EdgeMode.None;
        Editor.MultiEdgeClearAll();
        foreach (int column in rulers)
            Editor.MultiEdgeAddLine(column, ide.Theme.Get("editorRuler.foreground") is { } ruler ? ide.Theme.Opaque(ruler) : Color.LightGray);
        ApplyFont();
        UpdateLineNumberWidth();
    }

    private (bool Spaces, int Size) DetectIndentation(bool spaces, int tabSize)
    {
        int tabs = 0, previous = 0;
        Dictionary<int, int> steps = [];
        for (int i = 0; i < Math.Min(Editor.Lines.Count, 2000); i++)
        {
            string line = Editor.Lines[i].Text;
            int blanks = line.Length - line.TrimStart(' ').Length;
            if (line.StartsWith('\t'))
                tabs++;
            else if (line.Trim().Length > 0)
            {
                int step = Math.Abs(blanks - previous);
                if (step is >= 2 and <= 8)
                    steps[step] = steps.GetValueOrDefault(step) + 1;
                previous = blanks;
            }
        }
        int spaced = steps.Values.Sum();
        if (tabs > spaced)
            return (false, tabSize);
        return spaced > 0 ? (true, steps.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key).First().Key) : (spaces, tabSize);
    }

    private void ApplyFont()
    {
        string wanted = ide.Settings.GetString("editor.fontFamily", document?.FilePath, Language.Id);
        string name = wanted.Split(',').Select(part => part.Trim().Trim('\'', '"'))
            .FirstOrDefault(part => FontFamily.Families.Any(family => family.Name.Equals(part, StringComparison.OrdinalIgnoreCase))) ?? "Consolas";
        // VS Code measures in CSS pixels, of which there are 96 in an inch, and Scintilla in points.
        float size = Math.Clamp((float)(ide.Settings.Get("editor.fontSize", document?.FilePath, Language.Id).AsNumber() ?? 14), 6, 100) * 0.75f;
        foreach (Style style in Editor.Styles)
        {
            style.Font = name;
            style.SizeF = size;
        }
    }

    // --- Colors ----------------------------------------------------------------------------------

    public void ApplyTheme()
    {
        if (document is null)
            return;
        ColorTheme theme = ide.Theme;
        Color Get(Color fallback, params ReadOnlySpan<string> names) => theme.Get(names) is { } color ? theme.Opaque(color) : fallback;
        Color back = theme.Background, fore = theme.Foreground;
        styles.Clear();
        Editor.StyleResetDefault();
        Editor.Styles[Style.Default].BackColor = back;
        Editor.Styles[Style.Default].ForeColor = fore;
        Editor.StyleClearAll();
        ApplyFont();
        Editor.Styles[Style.LineNumber].ForeColor = Get(Color.Gray, "editorLineNumber.foreground");
        Editor.Styles[Style.LineNumber].BackColor = Get(back, "editorGutter.background");
        Editor.Styles[Style.IndentGuide].ForeColor = Get(theme.IsDark ? Color.FromArgb(64, 64, 64) : Color.LightGray, "editorIndentGuide.background1", "editorIndentGuide.background");
        Editor.Styles[Style.BraceLight].BackColor = Get(theme.IsDark ? Color.FromArgb(0x33, 0x50, 0x33) : Color.FromArgb(0xD0, 0xE8, 0xD0), "editorBracketMatch.background");
        Editor.Styles[Style.BraceLight].ForeColor = fore;
        Editor.Styles[Style.BraceBad].ForeColor = Get(Color.Red, "editorBracketHighlight.unexpectedBracket.foreground");
        Editor.Styles[Style.CallTip].BackColor = Get(theme.IsDark ? Color.FromArgb(0x25, 0x25, 0x26) : Color.FromArgb(0xF6, 0xF6, 0xF6), "editorHoverWidget.background", "editorWidget.background");
        Editor.Styles[Style.CallTip].ForeColor = Get(fore, "editorHoverWidget.foreground", "editorWidget.foreground");
        Editor.CaretForeColor = Get(fore, "editorCursor.foreground");
        Editor.CaretLineBackColor = Get(theme.IsDark ? Color.FromArgb(0x2A, 0x2A, 0x2A) : Color.FromArgb(0xF3, 0xF6, 0xFB), "editor.lineHighlightBackground");
        Editor.SelectionBackColor = Get(theme.IsDark ? Color.FromArgb(0x26, 0x4F, 0x78) : Color.FromArgb(0xAD, 0xD6, 0xFF), "editor.selectionBackground");
        Editor.SelectionInactiveBackColor = Get(theme.IsDark ? Color.FromArgb(0x3A, 0x3D, 0x41) : Color.FromArgb(0xE5, 0xEB, 0xF1), "editor.inactiveSelectionBackground");
        Editor.SelectionAdditionalBackColor = Editor.SelectionBackColor;
        Editor.WhitespaceTextColor = Get(Color.Silver, "editorWhitespace.foreground");
        Editor.AutocompleteListBackColor = Get(back, "editorSuggestWidget.background", "editorWidget.background");
        Editor.AutocompleteListTextColor = Get(fore, "editorSuggestWidget.foreground", "editorWidget.foreground");
        Editor.AutocompleteListSelectedBackColor = Get(SystemColors.Highlight, "editorSuggestWidget.selectedBackground", "list.activeSelectionBackground");
        Editor.AutocompleteListSelectedTextColor = Get(Readable(Editor.AutocompleteListSelectedBackColor), "editorSuggestWidget.selectedForeground", "list.activeSelectionForeground");

        Color margin = Get(back, "editorGutter.background"), marks = Get(Color.Gray, "editorGutter.foldingControlForeground", "editorLineNumber.foreground");
        Editor.SetFoldMarginColor(true, margin);
        Editor.SetFoldMarginHighlightColor(true, margin);
        foreach ((int number, MarkerSymbol symbol) in new[]
        {
            (Marker.Folder, MarkerSymbol.BoxPlus), (Marker.FolderOpen, MarkerSymbol.BoxMinus), (Marker.FolderEnd, MarkerSymbol.BoxPlusConnected),
            (Marker.FolderOpenMid, MarkerSymbol.BoxMinusConnected), (Marker.FolderMidTail, MarkerSymbol.TCorner), (Marker.FolderSub, MarkerSymbol.VLine),
            (Marker.FolderTail, MarkerSymbol.LCorner)
        })
        {
            Editor.Markers[number].Symbol = symbol;
            Editor.Markers[number].SetForeColor(margin);
            Editor.Markers[number].SetBackColor(marks);
        }

        foreach ((ProblemSeverity severity, Color color) in new[]
        {
            (ProblemSeverity.Error, Get(Color.Red, "editorError.foreground")), (ProblemSeverity.Warning, Get(Color.FromArgb(0xBF, 0x88, 0x03), "editorWarning.foreground")),
            (ProblemSeverity.Information, Get(Color.FromArgb(0x1A, 0x85, 0xFF), "editorInfo.foreground")), (ProblemSeverity.Hint, Get(Color.Gray, "editorHint.foreground"))
        })
        {
            Indicator indicator = Editor.Indicators[ProblemIndicator + (int)severity];
            indicator.Style = severity == ProblemSeverity.Hint ? IndicatorStyle.Dots : IndicatorStyle.SquiggleLow;
            indicator.ForeColor = color;
        }
        Indicator search = Editor.Indicators[SearchIndicator];
        search.Style = IndicatorStyle.StraightBox;
        search.ForeColor = Get(Color.Orange, "editor.findMatchHighlightBackground");
        search.Under = true;
        search.Alpha = 90;

        try
        {
            grammar = Editor.TextLength > HighlightLimit ? null : ide.Highlighter.GetGrammar(Language);
        }
        catch (Exception exception)
        {
            // Grammars come from strangers too.
            grammar = null;
            ide.Write("Soulmate", $"The grammar of {Language.Name} could not be read: {exception.Message}");
        }
        lineStates.Clear();
        ScrollBars.Apply(Editor, theme.IsDark);
        findBar.ApplyTheme(theme);
        Editor.StartStyling(0);
        Editor.ClearDocumentStyle();
        // That has also forgotten what can be folded.
        UpdateFolding();
        Highlight(Editor.Lines[Math.Min(Editor.Lines.Count - 1, Editor.FirstVisibleLine + Editor.LinesOnScreen)].EndPosition);
        Editor.Invalidate();
    }

    private static Color Readable(Color back) => back.GetBrightness() > 0.55f ? Color.Black : Color.White;

    /// <summary>Colors the text up to a position. Scintilla asks for it when the text becomes visible.</summary>
    private void Highlight(int end)
    {
        int line = Editor.LineFromPosition(Editor.GetEndStyled()), last = Editor.LineFromPosition(end);
        if (grammar is null)
        {
            Editor.StartStyling(Editor.Lines[line].Position);
            Editor.SetStyling(Math.Max(0, Editor.Lines[last].EndPosition - Editor.Lines[line].Position), Style.Default);
            return;
        }
        // Every line needs the state at the end of the line before it.
        line = Math.Min(line, lineStates.Count);
        if (line < lineStates.Count)
            lineStates.RemoveRange(line, lineStates.Count - line);
        Editor.StartStyling(Editor.Lines[line].Position);
        for (; line <= last; line++)
        {
            string text = Editor.Lines[line].Text;
            string content = text.TrimEnd('\r', '\n');
            tokens.Clear();
            IStateStack? state = line > 0 ? lineStates[line - 1] : null;
            try
            {
                state = ide.Highlighter.TokenizeLine(grammar, content, state, tokens);
            }
            catch (Exception exception)
            {
                ide.Write("Soulmate", $"The grammar of {Language.Name} failed: {exception.Message}");
                grammar = null;
                Editor.SetStyling(text.Length, Style.Default);
                return;
            }
            lineStates.Add(state);
            foreach (StyledToken token in tokens)
                Editor.SetStyling(token.Length, GetStyle(token.Style));
            if (text.Length > content.Length)
                Editor.SetStyling(text.Length - content.Length, Style.Default);
        }
    }

    private int GetStyle(TokenStyle token)
    {
        if (styles.TryGetValue(token, out int index))
            return index;
        index = FirstOwnStyle + styles.Count;
        // No theme has that many styles, but a document must still work.
        if (index > LastStyle)
            return Style.Default;
        Style style = Editor.Styles[index];
        style.ForeColor = token.Foreground;
        style.Bold = token.Bold;
        style.Italic = token.Italic;
        style.Underline = token.Underline;
        return styles[token] = index;
    }

    // --- Changes ---------------------------------------------------------------------------------

    private void SetModified(bool modified)
    {
        if (!updating && IsInitialized)
            document?.SetModified(modified);
    }

    /// <summary>Sends pending changes, so that positions are correct for the language services.</summary>
    public void FlushChanges()
    {
        if (!changeTimer.Enabled)
            return;
        changeTimer.Stop();
        ide.Changed(document!);
        UpdateFolding();
        findBar.TextChanged();
        Changed?.Invoke(this);
    }

    /// <summary>Occurs a moment after the text has changed.</summary>
    public event Action<EditorView>? Changed;

    public void PrepareForSaving()
    {
        if (document is null)
            return;
        bool trim = ide.Settings.GetBool("files.trimTrailingWhitespace", document.FilePath, Language.Id);
        bool finalNewLine = ide.Settings.GetBool("files.insertFinalNewline", document.FilePath, Language.Id);
        if (!trim && !finalNewLine)
            return;
        Editor.BeginUndoAction();
        if (trim)
        {
            for (int i = 0; i < Editor.Lines.Count; i++)
            {
                string text = Editor.Lines[i].Text.TrimEnd('\r', '\n');
                int kept = text.TrimEnd(' ', '\t').Length;
                if (kept < text.Length)
                    Editor.DeleteRange(Editor.Lines[i].Position + kept, text.Length - kept);
            }
        }
        if (finalNewLine && Editor.TextLength > 0 && Editor.GetCharAt(Editor.TextLength - 1) != '\n')
            Editor.AppendText(NewLine);
        Editor.EndUndoAction();
    }

    public string NewLine => Editor.EolMode switch { Eol.Lf => "\n", Eol.Cr => "\r", _ => "\r\n" };

    /// <summary>Applies the edits of a formatter or a rename, as one step for Undo.</summary>
    public void Apply(IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count == 0)
            return;
        (int Start, int End, string Text)[] changes = [.. edits.Select((edit, index) => (Start: GetPosition(edit.Range.Start), End: GetPosition(edit.Range.End), edit.NewText, index))
            .OrderByDescending(change => change.Start).ThenByDescending(change => change.index).Select(change => (change.Start, change.End, change.NewText))];
        int line = Editor.FirstVisibleLine;
        TextPosition caret = CaretPosition;
        Editor.BeginUndoAction();
        foreach ((int start, int end, string text) in changes)
        {
            string normalized = text.ReplaceLineEndings(NewLine);
            // Text that stays the same is left alone, which keeps the caret in its place.
            if (Editor.GetTextRange(start, end - start) == normalized)
                continue;
            Editor.SetTargetRange(start, end);
            Editor.ReplaceTarget(normalized);
        }
        Editor.EndUndoAction();
        // A formatter that replaces everything would move the caret to the end.
        if (changes.Any(change => change.Start == 0 && change.End > Editor.Lines[0].EndPosition))
            Editor.SetEmptySelection(GetPosition(caret));
        Editor.FirstVisibleLine = line;
        FlushChanges();
    }

    private void UpdateLineNumberWidth()
    {
        if (document is null)
            return;
        bool visible = ide.Settings.GetString("editor.lineNumbers", document.FilePath, Language.Id) != "off";
        int digits = Math.Max(3, Editor.Lines.Count.ToString().Length);
        int width = visible ? Editor.TextWidth(Style.LineNumber, new string('9', digits + 1)) + LogicalToDeviceUnits(6) : LogicalToDeviceUnits(4);
        if (Editor.Margins[0].Width != width)
            Editor.Margins[0].Width = width;
    }

    /// <summary>Folds by indentation, as VS Code does for languages without a folding provider.</summary>
    private void UpdateFolding()
    {
        const int foldBase = 1024, limit = 50000;
        int count = Editor.Lines.Count;
        if (count > limit || Editor.Margins[2].Width == 0 && IsInitialized)
            return;
        int nextIndent = 0;
        for (int i = count - 1; i >= 0; i--)
        {
            Line line = Editor.Lines[i];
            bool blank = string.IsNullOrWhiteSpace(line.Text);
            int indent = blank ? nextIndent : line.Indentation;
            FoldLevelFlags flags = blank ? FoldLevelFlags.White : nextIndent > indent ? FoldLevelFlags.Header : 0;
            int level = foldBase + Math.Min(indent, 3000);
            if (line.FoldLevel != level)
                line.FoldLevel = level;
            if (line.FoldLevelFlags != flags)
                line.FoldLevelFlags = flags;
            nextIndent = indent;
        }
    }

    // --- Positions -------------------------------------------------------------------------------

    public TextPosition GetTextPosition(int position)
    {
        int line = Editor.LineFromPosition(position);
        return new TextPosition(line, position - Editor.Lines[line].Position);
    }

    public int GetPosition(TextPosition position)
    {
        if (position.Line >= Editor.Lines.Count)
            return Editor.TextLength;
        Line line = Editor.Lines[Math.Max(0, position.Line)];
        return line.Position + Math.Clamp(position.Character, 0, line.Text.TrimEnd('\r', '\n').Length);
    }

    public TextPosition CaretPosition => GetTextPosition(Editor.CurrentPosition);

    public void Select(TextRange range, bool focus = true)
    {
        int start = GetPosition(range.Start), end = GetPosition(range.End);
        Editor.Lines[Editor.LineFromPosition(start)].EnsureVisible();
        Editor.SetSel(start, end);
        int line = Editor.DocLineFromVisible(0) + Editor.Lines[Editor.LineFromPosition(start)].DisplayIndex;
        if (line < Editor.FirstVisibleLine || line >= Editor.FirstVisibleLine + Editor.LinesOnScreen - 2)
            Editor.FirstVisibleLine = Math.Max(0, line - Editor.LinesOnScreen / 3);
        Editor.ScrollCaret();
        if (focus)
            Editor.Focus();
    }

    private void UpdateSelection()
    {
        int caret = Editor.CurrentPosition, brace = -1;
        if (caret > 0 && IsBrace(Editor.GetCharAt(caret - 1)))
            brace = caret - 1;
        else if (caret < Editor.TextLength && IsBrace(Editor.GetCharAt(caret)))
            brace = caret;
        int match = brace < 0 ? -1 : Editor.BraceMatch(brace);
        if (brace >= 0 && match < 0)
            Editor.BraceBadLight(brace);
        else
            Editor.BraceHighlight(brace, match);
        SelectionChanged?.Invoke(this);
        NotifySelection();

        static bool IsBrace(int c) => c is '(' or ')' or '[' or ']' or '{' or '}';
    }

    /// <summary>Tells extensions where the caret is.</summary>
    public void NotifySelection()
    {
        if (document is not null && ide.Active == this)
            ide.Extensions?.SetActiveEditor(ExtensionHost.ToUri(document.Key), GetTextPosition(Editor.AnchorPosition), CaretPosition, Editor.TabWidth, !Editor.UseTabs);
    }

    // --- Typing ----------------------------------------------------------------------------------

    private void CharacterAdded(char character)
    {
        if (updating || document is null)
            return;
        if (character == '\n' || character == '\r' && Editor.EolMode == Eol.Cr)
        {
            IndentNewLine();
            return;
        }
        if (Editor.Selections.Count == 1 && ide.Settings.GetString("editor.autoClosingBrackets", document.FilePath, Language.Id) != "never")
            CloseBracket(character);
        if (ide.Settings.GetBool("editor.quickSuggestions", document.FilePath, Language.Id) && (char.IsLetter(character) || character is '_' or '$' || IsTrigger(character)))
            _ = CompleteAsync(char.IsLetter(character) || character is '_' or '$' ? null : character);
    }

    private bool IsTrigger(char character) => ide.Extensions?.IsTrigger(character) == true || Language.Id switch
    {
        "typescript" or "typescriptreact" or "javascript" or "javascriptreact" => character is '.' or '"' or '\'' or '/' or '@' or '<',
        "html" => character is '.' or ':' or '<' or '"' or '=' or '/',
        "css" or "scss" or "less" => character is '/' or '-' or ':',
        "json" or "jsonc" => character is '"' or ':',
        _ => character == '.'
    };

    private void IndentNewLine()
    {
        int line = Editor.CurrentLine;
        if (line == 0 || ide.Settings.GetString("editor.autoIndent", document!.FilePath, Language.Id) == "none")
            return;
        string previous = Editor.Lines[line - 1].Text.TrimEnd('\r', '\n');
        string trimmed = previous.TrimEnd();
        int indent = Editor.Lines[line - 1].Indentation;
        bool opens = trimmed.Length > 0 && (trimmed[^1] is '{' or '[' or '(' || trimmed[^1] == ':' && Language.Id is "python" or "yaml");
        int caret = Editor.CurrentPosition;
        bool closes = caret < Editor.TextLength && Editor.GetCharAt(caret) is '}' or ']' or ')';
        if (opens && closes && trimmed[^1] is '{' or '[' or '(' && closes)
        {
            // Between two brackets, the closing one gets a line of its own.
            Editor.InsertText(caret, NewLine);
            Editor.Lines[line + 1].Indentation = indent;
        }
        Editor.Lines[line].Indentation = indent + (opens ? Editor.IndentWidth : 0);
        Editor.SetEmptySelection(Editor.Lines[line].IndentPosition);
        Editor.ChooseCaretX();
    }

    private void CloseBracket(char character)
    {
        int caret = Editor.CurrentPosition;
        int next = caret < Editor.TextLength ? Editor.GetCharAt(caret) : ' ';
        // Typing a closing character moves over the one that was inserted.
        if (next == character && pairs.Any(pair => pair.Close[0] == character))
        {
            bool isQuote = pairs.Any(pair => pair.Open == pair.Close && pair.Open[0] == character);
            string line = Editor.Lines[Editor.CurrentLine].Text;
            bool balanced = isQuote || line.Count(c => c == character) > line.Count(c => pairs.Any(pair => pair.Close[0] == character && pair.Open[0] == c));
            if (balanced)
            {
                Editor.DeleteRange(caret, 1);
                return;
            }
        }
        foreach ((string open, string close) in pairs)
        {
            if (open[0] != character)
                continue;
            if (!char.IsWhiteSpace((char)next) && next is not (')' or ']' or '}' or ';' or ',' or '>' or '<'))
                return;
            // An apostrophe in a word is no quote.
            if (open == close && caret > 1 && char.IsLetterOrDigit((char)Editor.GetCharAt(caret - 2)))
                return;
            Editor.InsertText(caret, close);
            return;
        }
    }

    // --- Suggestions -----------------------------------------------------------------------------

    public async Task CompleteAsync(char? trigger = null)
    {
        if (document is null || Editor.ReadOnly)
            return;
        completionStop?.Cancel();
        CancellationTokenSource stop = completionStop = new();
        try
        {
            // More letters often follow at once.
            await Task.Delay(trigger is null ? 80 : 20, stop.Token);
            if (Editor.AutoCActive)
                return;
            FlushChanges();
            int caret = Editor.CurrentPosition, start = Editor.WordStartPosition(caret, true);
            TextPosition position = CaretPosition;
            string key = document.Key;
            List<CompletionEntry> found = [];
            Task<IReadOnlyList<CompletionEntry>>[] requests = [.. ide.ClientsFor(document, LanguageFeatures.Completion)
                .Select(client => client.CompleteAsync(key, position, trigger, stop.Token))];
            foreach (Task<IReadOnlyList<CompletionEntry>> request in requests)
            {
                try
                {
                    found.AddRange(await request.WaitAsync(TimeSpan.FromSeconds(8), stop.Token));
                }
                catch (Exception exception) when (exception is JsonRpcException or TimeoutException)
                {
                    ide.Write("Languages", exception.Message);
                }
            }
            string prefix = Editor.GetTextRange(start, caret - start);
            if (trigger is null)
            {
                found.AddRange(ide.Languages.GetSnippets(Language.Id, SnippetFiles()).Select(snippet =>
                    new CompletionEntry(snippet.Prefix, snippet.Body, true, snippet.Description, 15, "~" + snippet.Prefix, snippet.Prefix)));
                if (requests.Length == 0)
                    found.AddRange(WordsLike(prefix));
            }
            if (stop.IsCancellationRequested || IsDisposed || Editor.CurrentPosition < caret || !Editor.Focused || document.Key != key)
                return;
            // The user may have typed on while the servers were thinking.
            caret = Editor.CurrentPosition;
            if (Editor.WordStartPosition(caret, true) != start)
                return;
            prefix = Editor.GetTextRange(start, caret - start);
            completions = [];
            foreach (CompletionEntry entry in found.Where(entry => entry.FilterText.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                string label = entry.Label.Replace('\n', ' ').Replace('\u0001', ' ').Trim();
                if (label.Length > 0)
                    completions.TryAdd(label, entry);
            }
            if (completions.Count == 0)
                return;
            Editor.CallTipCancel();
            Editor.AutoCShow(prefix.Length, string.Join('\n', completions.Keys));
        }
        catch (OperationCanceledException)
        {
            // The user has typed on.
        }
    }

    private IEnumerable<CompletionEntry> WordsLike(string prefix) => prefix.Length < 2 || Editor.TextLength > 1 << 20 ? [] :
        Regex.Matches(Editor.Text, $@"\b{Regex.Escape(prefix)}\w+", RegexOptions.IgnoreCase).Select(match => match.Value).Distinct().Take(100)
            .Select(word => new CompletionEntry(word, word, false, null, 1, word, word));

    private IEnumerable<string> SnippetFiles()
    {
        IEnumerable<string> List(string directory, string pattern) => Directory.Exists(directory) ? Directory.GetFiles(directory, pattern) : [];
        return List(ide.Paths.SnippetsDirectory, Language.Id + ".json").Concat(List(ide.Paths.SnippetsDirectory, "*.code-snippets"))
            .Concat(ide.Workspace.Folders.SelectMany(folder => List(folder.VSCodeDirectory, "*.code-snippets")));
    }

    public IReadOnlyList<SnippetInfo> GetSnippets() => [.. ide.Languages.GetSnippets(Language.Id, SnippetFiles())];

    private void Insert(CompletionEntry entry, int start)
    {
        int end = Editor.CurrentPosition;
        if (entry.Range is { } range && range.Start.Line == CaretPosition.Line)
            start = Math.Min(start, GetPosition(range.Start));
        InsertText(entry.InsertText, entry.IsSnippet, start, end);
    }

    public void InsertText(string text, bool isSnippet, int start, int end)
    {
        IReadOnlyList<(int Start, int Length)> stops = [(text.Length, 0)];
        if (isSnippet)
        {
            string indent = Regex.Match(Editor.Lines[Editor.LineFromPosition(start)].Text, @"^[ \t]*").Value;
            string body = text.Replace("\r\n", "\n");
            if (!Editor.UseTabs)
                body = body.Replace("\t", new string(' ', Editor.IndentWidth));
            string selected = Editor.SelectedText;
            (text, stops) = Snippet.Expand(body.Replace("\n", NewLine + indent), name => name switch
            {
                "TM_FILENAME" => Path.GetFileName(document?.Key), "TM_FILENAME_BASE" => Path.GetFileNameWithoutExtension(document?.Key),
                "TM_DIRECTORY" => Path.GetDirectoryName(document?.FilePath), "TM_FILEPATH" => document?.FilePath,
                "TM_SELECTED_TEXT" => selected.Length > 0 ? selected : null, "TM_CURRENT_LINE" => Editor.Lines[Editor.CurrentLine].Text.Trim(),
                "TM_LINE_NUMBER" => (Editor.CurrentLine + 1).ToString(), "CLIPBOARD" => Clipboard.ContainsText() ? Clipboard.GetText() : "",
                "CURRENT_YEAR" => DateTime.Now.ToString("yyyy"), "CURRENT_MONTH" => DateTime.Now.ToString("MM"), "CURRENT_DATE" => DateTime.Now.ToString("dd"),
                "CURRENT_HOUR" => DateTime.Now.ToString("HH"), "CURRENT_MINUTE" => DateTime.Now.ToString("mm"), "CURRENT_SECOND" => DateTime.Now.ToString("ss"),
                "LINE_COMMENT" => Language.LineComment, "BLOCK_COMMENT_START" => Language.BlockComment?.Start, "BLOCK_COMMENT_END" => Language.BlockComment?.End,
                "UUID" => Guid.NewGuid().ToString(), _ => null
            });
        }
        else
            text = text.ReplaceLineEndings(NewLine);
        Editor.BeginUndoAction();
        Editor.SetTargetRange(start, end);
        Editor.ReplaceTarget(text);
        Editor.EndUndoAction();
        int length = isSnippet ? stops[0].Start : text.Length;
        Editor.SetSel(start + length, start + length + (isSnippet ? stops[0].Length : 0));
        snippetStops.Clear();
        // The other stops are measured from the end of the text, because the text before them is about to change.
        if (stops.Count > 1)
        {
            foreach ((int at, int size) in stops.Skip(1))
                snippetStops.Enqueue((Editor.TextLength - (start + at), size));
        }
    }

    private readonly Queue<(int FromEnd, int Length)> snippetStops = new();

    /// <summary>Keys that belong to the editor rather than to Scintilla.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Editor.Focused)
        {
            if (keyData == Keys.Tab && snippetStops.Count > 0 && !Editor.AutoCActive)
            {
                (int fromEnd, int length) = snippetStops.Dequeue();
                int position = Math.Clamp(Editor.TextLength - fromEnd, 0, Editor.TextLength);
                Editor.SetSel(position, Math.Min(Editor.TextLength, position + length));
                return true;
            }
            if (keyData == Keys.Escape)
            {
                snippetStops.Clear();
                if (findBar.Visible && !Editor.AutoCActive && !Editor.CallTipActive && Editor.Selections.Count == 1)
                {
                    HideFind();
                    return true;
                }
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // --- Hover and problems ----------------------------------------------------------------------

    private void CancelHover()
    {
        hoverStop?.Cancel();
        if (Editor.CallTipActive)
            Editor.CallTipCancel();
    }

    public async Task ShowHoverAsync(int position, bool byMouse = false)
    {
        if (document is null || position < 0 || !IsHandleCreated || byMouse && (!ide.Settings.GetBool("editor.hover.enabled") || Editor.AutoCActive || Form.ActiveForm != FindForm()))
            return;
        hoverStop?.Cancel();
        CancellationTokenSource stop = hoverStop = new();
        TextPosition at = GetTextPosition(position);
        List<string> parts = [.. ide.GetProblems(document.Key).Where(problem => Contains(problem.Range, at))
            .Select(problem => $"{problem.Message}{(problem.Source is null ? "" : $"  [{problem.Source}{(problem.Code is null ? "" : " " + problem.Code)}]")}").Distinct()];
        try
        {
            FlushChanges();
            string key = document.Key;
            if (await ide.AskAsync(document, LanguageFeatures.Hover, client => client.HoverAsync(key, at, stop.Token), text => text is { Length: > 0 }) is { } hover)
                parts.Add(hover);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (parts.Count > 0 && !stop.IsCancellationRequested && !IsDisposed && !Editor.AutoCActive)
            Editor.CallTipShow(position, WrapText(string.Join("\n\n", parts), 100, 24));

        static bool Contains(TextRange range, TextPosition position) => range.Start.CompareTo(position) <= 0 && range.End.CompareTo(position) >= 0;
    }

    private static string WrapText(string text, int width, int maximumLines)
    {
        List<string> lines = [];
        foreach (string line in text.Split('\n'))
        {
            string rest = line.TrimEnd();
            while (rest.Length > width)
            {
                int cut = rest.LastIndexOf(' ', width);
                cut = cut < width / 3 ? width : cut;
                lines.Add(rest[..cut]);
                rest = rest[cut..].TrimStart();
            }
            lines.Add(rest);
        }
        return string.Join('\n', lines.Count > maximumLines ? [.. lines.Take(maximumLines), "..."] : lines);
    }

    private void ShowProblems()
    {
        if (document is null || !IsInitialized)
            return;
        for (int severity = 1; severity <= 4; severity++)
        {
            Editor.IndicatorCurrent = ProblemIndicator + severity;
            Editor.IndicatorClearRange(0, Editor.TextLength);
        }
        foreach (Problem problem in ide.GetProblems(document.Key))
        {
            int start = GetPosition(problem.Range.Start), end = GetPosition(problem.Range.End);
            if (end <= start)
                end = Math.Min(Editor.TextLength, start + 1);
            Editor.IndicatorCurrent = ProblemIndicator + (int)problem.Severity;
            Editor.IndicatorFillRange(start, Math.Max(0, end - start));
        }
    }

    public void MarkMatches(IEnumerable<(int Start, int Length)> matches)
    {
        Editor.IndicatorCurrent = SearchIndicator;
        Editor.IndicatorClearRange(0, Editor.TextLength);
        foreach ((int start, int length) in matches)
            Editor.IndicatorFillRange(start, length);
    }

    // --- Commands --------------------------------------------------------------------------------

    public void ShowFind(bool replace) => findBar.Open(replace);
    public void FindNext(bool backwards) => findBar.FindNext(backwards);
    public void HideFind()
    {
        findBar.Visible = false;
        MarkMatches([]);
        Editor.Focus();
    }

    public void ToggleLineComment()
    {
        if (Language.LineComment is not { } comment)
        {
            ToggleBlockComment();
            return;
        }
        int first = Editor.LineFromPosition(Editor.SelectionStart), last = Editor.LineFromPosition(Editor.SelectionEnd);
        if (last > first && Editor.SelectionEnd == Editor.Lines[last].Position)
            last--;
        int[] lines = [.. Enumerable.Range(first, last - first + 1).Where(line => first == last || !string.IsNullOrWhiteSpace(Editor.Lines[line].Text))];
        if (lines.Length == 0)
            return;
        bool remove = lines.All(line => Editor.Lines[line].Text.TrimStart().StartsWith(comment));
        int column = lines.Min(line => Editor.Lines[line].IndentPosition - Editor.Lines[line].Position);
        // Inserting text would lose the selection.
        int start = Editor.SelectionStart, fromEnd = Editor.TextLength - Editor.SelectionEnd, indent = Editor.Lines[first].Position + column;
        bool selected = Editor.SelectionEnd > start;
        Editor.BeginUndoAction();
        foreach (int line in lines)
        {
            if (remove)
            {
                int comments = Editor.Lines[line].IndentPosition;
                bool space = Editor.GetCharAt(comments + comment.Length) == ' ';
                Editor.DeleteRange(comments, comment.Length + (space ? 1 : 0));
            }
            else
                Editor.InsertText(Editor.Lines[line].Position + column, comment + " ");
        }
        Editor.EndUndoAction();
        int end = Editor.TextLength - fromEnd;
        if (selected)
            Editor.SetSel(Math.Min(start, indent), end);
        else
            Editor.SetEmptySelection(Math.Max(end, indent));
    }

    public void ToggleBlockComment()
    {
        if (Language.BlockComment is not var (open, close))
            return;
        int start = Editor.SelectionStart, end = Editor.SelectionEnd;
        if (start == end)
            (start, end) = (Editor.Lines[Editor.CurrentLine].IndentPosition, Editor.Lines[Editor.CurrentLine].Position + Editor.Lines[Editor.CurrentLine].Text.TrimEnd('\r', '\n').Length);
        string text = Editor.GetTextRange(start, end - start), trimmed = text.Trim();
        string changed = trimmed.StartsWith(open) && trimmed.EndsWith(close) && trimmed.Length >= open.Length + close.Length
            ? trimmed[open.Length..^close.Length].Trim(' ') : $"{open} {text} {close}";
        Editor.SetTargetRange(start, end);
        Editor.ReplaceTarget(changed);
        Editor.SetSel(start, start + changed.Length);
    }

    /// <summary>Selects the word at the caret, and then the next place with the same text.</summary>
    public void AddNextOccurrence()
    {
        if (Editor.SelectedText.Length == 0)
        {
            int caret = Editor.CurrentPosition;
            Editor.SetSel(Editor.WordStartPosition(caret, true), Editor.WordEndPosition(caret, true));
            return;
        }
        Editor.SearchFlags = SearchFlags.MatchCase;
        Editor.TargetWholeDocument();
        Editor.MultipleSelectAddNext();
        Editor.ScrollCaret();
    }

    /// <summary>Scintilla has no public commands for these, so they work on the lines directly.</summary>
    public void Execute(IdeCommand command)
    {
        switch (command)
        {
            case IdeCommand.MoveLineUp: Editor.ExecuteCmd(Command.MoveSelectedLinesUp); break;
            case IdeCommand.MoveLineDown: Editor.ExecuteCmd(Command.MoveSelectedLinesDown); break;
            case IdeCommand.DuplicateLine: Editor.ExecuteCmd(Command.SelectionDuplicate); break;
            case IdeCommand.DeleteLine: Editor.ExecuteCmd(Command.LineDelete); break;
            case IdeCommand.Indent: ShiftLines(1); break;
            case IdeCommand.Outdent: ShiftLines(-1); break;
            case IdeCommand.ZoomIn: Editor.ZoomIn(); UpdateLineNumberWidth(); break;
            case IdeCommand.ZoomOut: Editor.ZoomOut(); UpdateLineNumberWidth(); break;
            case IdeCommand.ZoomReset: Editor.Zoom = 0; UpdateLineNumberWidth(); break;
            case IdeCommand.FoldAll: Editor.FoldAll(FoldAction.Contract); break;
            case IdeCommand.UnfoldAll: Editor.FoldAll(FoldAction.Expand); break;
            case IdeCommand.ToggleFold:
                Line line = Editor.Lines[Editor.CurrentLine];
                (line.FoldLevelFlags.HasFlag(FoldLevelFlags.Header) || line.FoldParent < 0 ? line : Editor.Lines[line.FoldParent]).ToggleFold();
                break;
        }
    }

    private void ShiftLines(int direction)
    {
        int first = Editor.LineFromPosition(Editor.SelectionStart), last = Editor.LineFromPosition(Editor.SelectionEnd);
        Editor.BeginUndoAction();
        for (int line = first; line <= last; line++)
            Editor.Lines[line].Indentation = Math.Max(0, Editor.Lines[line].Indentation + direction * Editor.IndentWidth);
        Editor.EndUndoAction();
    }

    private TextBoxBase? FocusedTextBox => findBar.ContainsFocus ? findBar.FocusedTextBox : null;
    public override bool CanUndo => FocusedTextBox?.CanUndo ?? Editor.CanUndo;
    public override bool CanRedo => FocusedTextBox is null && Editor.CanRedo;
    public override bool CanCut => FocusedTextBox is { } box ? box.SelectionLength > 0 : !Editor.ReadOnly;
    public override bool CanCopy => FocusedTextBox is not { } box || box.SelectionLength > 0;
    public override bool CanPaste => FocusedTextBox is not null || Editor.CanPaste;
    public override void Undo() { if (FocusedTextBox is { } box) box.Undo(); else Editor.Undo(); }
    public override void Redo() => Editor.Redo();
    // Without a selection, these take the whole line.
    public override void Cut()
    {
        if (FocusedTextBox is { } box)
            box.Cut();
        else if (Editor.Selections.Count == 1 && Editor.SelectedText.Length == 0)
            Editor.ExecuteCmd(Command.LineCut);
        else
            Editor.Cut();
    }
    public override void Copy() { if (FocusedTextBox is { } box) box.Copy(); else Editor.CopyAllowLine(); }
    public override void Paste() { if (FocusedTextBox is { } box) box.Paste(); else Editor.Paste(); }

    public override bool CanPrint => true;

    public override PrintDocument CreatePrintDocument()
    {
        PrintDocument print = new() { DocumentName = document?.Title ?? "" };
        string[] lines = [];
        int next = 0;
        Font? font = null;
        print.BeginPrint += (_, _) =>
        {
            lines = Editor.Text.ReplaceLineEndings("\n").Replace("\t", new string(' ', Editor.TabWidth)).Split('\n');
            next = 0;
            font = new Font("Consolas", 9);
        };
        print.EndPrint += (_, _) => font?.Dispose();
        print.PrintPage += (_, e) =>
        {
            float height = font!.GetHeight(e.Graphics!), y = e.MarginBounds.Top;
            SizeF letter = e.Graphics!.MeasureString("MMMMMMMMMM", font, PointF.Empty, StringFormat.GenericTypographic);
            int columns = Math.Max(20, (int)(e.MarginBounds.Width / (letter.Width / 10)));
            e.Graphics.DrawString(document?.Title, font, Brushes.Gray, e.MarginBounds.Left, e.MarginBounds.Top - 2 * height);
            while (next < lines.Length && y + height <= e.MarginBounds.Bottom)
            {
                string line = lines[next];
                e.Graphics.DrawString(line.Length > columns ? line[..columns] : line, font, Brushes.Black, e.MarginBounds.Left, y, StringFormat.GenericTypographic);
                // The rest of a long line continues on the next one.
                if (line.Length > columns)
                    lines[next] = line[columns..];
                else
                    next++;
                y += height;
            }
            e.HasMorePages = next < lines.Length;
        };
        return print;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && document is not null)
        {
            changeTimer.Dispose();
            completionStop?.Cancel();
            hoverStop?.Cancel();
            ide.SettingsChanged -= ApplySettings;
            ide.ThemeChanged -= ApplyTheme;
            ide.ProblemsChanged -= ShowProblems;
            ide.Remove(document);
            Closed?.Invoke(this);
            document = null;
        }
        base.Dispose(disposing);
    }
}

internal static partial class ScrollBars
{
    [System.Runtime.InteropServices.LibraryImport("uxtheme.dll", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
    private static partial int SetWindowTheme(nint window, string? application, string? list);

    /// <summary>Uses the dark scroll bars of Windows with dark themes.</summary>
    public static void Apply(Control control, bool dark)
    {
        void Set() => _ = SetWindowTheme(control.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
        if (control.IsHandleCreated)
            Set();
        else
            control.HandleCreated += (_, _) => Set();
    }
}
