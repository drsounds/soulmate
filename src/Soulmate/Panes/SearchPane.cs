using System.Text.RegularExpressions;
using Soulmate.Core;

namespace Soulmate;

/// <summary>Finds text in all files of the workspace.</summary>
public sealed class SearchPane : IdePane
{
    private const int Limit = 10000;
    private readonly TextBox query = new() { Dock = DockStyle.Top, PlaceholderText = "Search" };
    private readonly TextBox include = new() { Dock = DockStyle.Top, PlaceholderText = "Files to include, such as src, *.cs" };
    private readonly CheckBox matchCase = new() { Text = "Match &case", AutoSize = true };
    private readonly CheckBox wholeWord = new() { Text = "Whole &word", AutoSize = true };
    private readonly CheckBox isRegex = new() { Text = "Re&gular expression", AutoSize = true };
    private readonly Label status = new() { Dock = DockStyle.Top, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TreeView results = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, ShowLines = false, FullRowSelect = true };
    private CancellationTokenSource? stop;

    public SearchPane(MainFrame main) : base(main, "Search", "Search", "findfiles")
    {
        FlowLayoutPanel options = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
        options.Controls.AddRange([matchCase, wholeWord, isRegex]);
        status.Height = status.Font.Height + LogicalToDeviceUnits(8);
        results.ItemHeight = LogicalToDeviceUnits(20);
        Padding = new Padding(LogicalToDeviceUnits(4));
        Controls.AddRange([results, status, options, include, Gap(), query]);
        foreach (TextBox box in new[] { query, include })
        {
            box.KeyDown += (_, e) =>
            {
                if (e.KeyData != Keys.Enter)
                    return;
                e.SuppressKeyPress = true;
                _ = SearchAsync();
            };
        }
        results.NodeMouseDoubleClick += (_, e) => Open(e.Node!);
        results.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Enter && results.SelectedNode is { } node)
            {
                Open(node);
                e.SuppressKeyPress = true;
            }
        };

        Panel Gap() => new() { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(4) };
    }

    public int ResultCount { get; private set; }

    public void Start(string? text, string? files)
    {
        if (!string.IsNullOrEmpty(text))
            query.Text = text;
        if (files is not null)
            include.Text = files == "." ? "" : files;
        query.Focus();
        query.SelectAll();
    }

    private void Open(TreeNode node)
    {
        if (node.Tag is SearchMatch match)
            Main.OpenLocation(match.Path, new TextRange(new TextPosition(match.Line, match.Column), new TextPosition(match.Line, match.Column + match.Length)));
    }

    public async Task SearchAsync()
    {
        stop?.Cancel();
        CancellationTokenSource current = stop = new();
        results.Nodes.Clear();
        ResultCount = 0;
        if (query.Text.Length == 0)
            return;
        SearchQuery search = new(query.Text, isRegex.Checked, matchCase.Checked, wholeWord.Checked, include.Text);
        Regex regex;
        try
        {
            regex = search.CreateRegex();
        }
        catch (ArgumentException exception)
        {
            status.Text = exception.Message;
            return;
        }
        status.Text = "Searching...";
        Workspace workspace = Ide.Workspace;
        // What is typed but not saved counts, as in VS Code.
        Dictionary<string, string> open = Ide.Documents.Where(document => document.FilePath is not null && document.IsModified)
            .ToDictionary(document => document.FilePath!, document => document.CurrentText, StringComparer.OrdinalIgnoreCase);
        try
        {
            int files = 0;
            await foreach ((string path, List<SearchMatch> matches) in FindAsync(workspace, search, regex, open, current.Token))
            {
                files++;
                TreeNode node = new($"{workspace.AsRelativePath(path)} ({matches.Count})");
                foreach (SearchMatch match in matches)
                {
                    int cut = Math.Max(0, match.Column - 16);
                    string text = match.Text[cut..Math.Min(match.Text.Length, cut + 200)].Trim();
                    node.Nodes.Add(new TreeNode($"{match.Line + 1}: {text}") { Tag = match });
                }
                results.Nodes.Add(node);
                if (files <= 50)
                    node.Expand();
                ResultCount += matches.Count;
                status.Text = $"{ResultCount} {(ResultCount == 1 ? "result" : "results")} in {files} {(files == 1 ? "file" : "files")}";
                if (ResultCount >= Limit)
                {
                    status.Text += " (there may be more)";
                    break;
                }
            }
            if (ResultCount == 0)
                status.Text = "No results found.";
        }
        catch (OperationCanceledException)
        {
            // Another search has started.
        }
        catch (RegexMatchTimeoutException)
        {
            status.Text = "The expression takes too long.";
        }
    }

    private async IAsyncEnumerable<(string, List<SearchMatch>)> FindAsync(Workspace workspace, SearchQuery search, Regex regex, Dictionary<string, string> open,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
    {
        System.Threading.Channels.Channel<(string, List<SearchMatch>)> channel = System.Threading.Channels.Channel.CreateUnbounded<(string, List<SearchMatch>)>();
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task work = Task.Run(() =>
        {
            Exception? failure = null;
            try
            {
                IEnumerable<string> files = FileIndex.Enumerate(workspace, Ide.Settings, end.Token).Where(path => search.Includes(Path.GetRelativePath(workspace.GetFolder(path)!.Path, path).Replace('\\', '/')));
                Parallel.ForEach(files, new ParallelOptions { CancellationToken = end.Token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, path =>
                {
                    List<SearchMatch> matches = [.. open.TryGetValue(path, out string? text) ? SearchQuery.Search(path, text, regex) : search.Search(path, regex)];
                    if (matches.Count > 0)
                        channel.Writer.TryWrite((path, matches));
                });
            }
            catch (AggregateException exception)
            {
                failure = exception.InnerException;
            }
            catch (OperationCanceledException exception)
            {
                failure = exception;
            }
            channel.Writer.Complete(failure);
        }, CancellationToken.None);
        try
        {
            await foreach ((string, List<SearchMatch>) item in channel.Reader.ReadAllAsync(cancellation))
                yield return item;
        }
        finally
        {
            end.Cancel();
        }
        await work;
    }
}
