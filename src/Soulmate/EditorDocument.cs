using System.Diagnostics.CodeAnalysis;
using DrSounds.WFC;
using Soulmate.Core;

namespace Soulmate;

/// <summary>A text file, or a new text without a file.</summary>
public sealed class EditorDocument : WFCDocument
{
    private TextFile file = new("", new System.Text.UTF8Encoding(false), false);
    private string? loaded = "";

    [SetsRequiredMembers]
    public EditorDocument(Ide ide)
    {
        Ide = ide;
        Title = "";
        Language = ide.Languages.Get("plaintext");
    }

    public Ide Ide { get; }
    public LanguageInfo Language { get; set; }
    /// <summary>Whether the user has chosen the language, so that the name of the file does not decide.</summary>
    public bool HasFixedLanguage { get; set; }
    /// <summary>The path, or the title of a document without a file.</summary>
    public string Key => FilePath ?? Title;
    public string EncodingName => file.EncodingName;
    /// <summary>When this application has last read or written the file, to notice changes by others.</summary>
    public DateTime FileTime { get; set; }
    public EditorView? View => Views.OfType<EditorView>().FirstOrDefault();
    public string CurrentText => View is { IsInitialized: true } view ? view.Editor.Text : loaded ?? "";

    /// <summary>Gets the text that was read, once, for the view.</summary>
    public string TakeLoadedText()
    {
        string text = loaded ?? "";
        loaded = null;
        return text;
    }

    public void SetInitialText(string text) => loaded = text;

    public void DetectLanguage(string? path)
    {
        string text = CurrentText;
        int end = text.IndexOfAny(['\r', '\n']);
        Language = Ide.Languages.Detect(path, end < 0 ? text : text[..end], Ide.Settings.Get("files.associations", path));
    }

    public override void Serialize(WFCArchive archive)
    {
        if (archive.IsLoading)
        {
            file = TextFile.Load(archive.BaseStream);
            loaded = file.Text;
            return;
        }
        View?.PrepareForSaving();
        (byte[] bytes, file) = file.Encode(CurrentText);
        archive.BaseStream.Write(bytes);
    }

    public void Reload(string path)
    {
        file = TextFile.Load(path);
        FileTime = File.GetLastWriteTimeUtc(path);
        View?.ReplaceText(file.Text, true);
        SetModified(false);
    }
}

/// <summary>Opens every file as a text.</summary>
public sealed class EditorTemplate : WFCMultiDocTemplate<EditorDocument, EditorHost>
{
    private readonly Ide ide;

    [SetsRequiredMembers]
    public EditorTemplate(Ide ide)
    {
        this.ide = ide;
        Icon = SystemIcons.Application;
        Title = "Text";
        Description = "A text file";
        FileExtension = ".txt";
        DocumentFactory = () => new EditorDocument(ide);
        ViewFactory = () => new EditorHost(new EditorView(ide), view => Opened?.Invoke(view));
    }

    /// <summary>Occurs when a document needs a tab for its view, before the view gets the text.</summary>
    public event Action<EditorView>? Opened;
    public event Action<EditorDocument, string?>? Saved;

    public override WFCView CreateView(WFCDocument document)
    {
        EditorHost host = (EditorHost)base.CreateView(document);
        host.Editor.Document = document;
        return host;
    }

    public override void SetDefaultTitle(WFCDocument document)
    {
        for (int number = 1; ; number++)
        {
            document.Title = $"Untitled-{number}";
            if (ide.Documents.All(other => other == document || other.Title != document.Title))
                return;
        }
    }

    protected override string GetFileTitle(string filePath) => Path.GetFileName(filePath);

    public override WFCDocument OpenDocument(string filePath)
    {
        EditorDocument document = (EditorDocument)base.OpenDocument(filePath);
        document.FileTime = File.GetLastWriteTimeUtc(filePath);
        document.DetectLanguage(document.FilePath);
        return document;
    }

    public override void SaveDocument(WFCDocument document, string filePath)
    {
        EditorDocument editor = (EditorDocument)document;
        string oldKey = editor.Key;
        base.SaveDocument(document, filePath);
        editor.FileTime = File.GetLastWriteTimeUtc(editor.FilePath!);
        editor.View?.Editor.SetSavePoint();
        editor.SetModified(false);
        Saved?.Invoke(editor, Workspace.PathEquals(oldKey, editor.Key) ? null : oldKey);
    }
}
