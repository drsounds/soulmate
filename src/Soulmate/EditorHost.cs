using System.Drawing.Printing;
using DrSounds.WFC;

namespace Soulmate;

/// <summary>
/// The view that the base class of the window knows. It passes everything on to the editor, which can then be a tab in any group or window.
/// </summary>
public sealed class EditorHost(EditorView editor, Action<EditorView> opened) : WFCView
{
    public EditorView Editor => editor;

    public override void OnInitialUpdate()
    {
        base.OnInitialUpdate();
        opened(editor);
        editor.OnInitialUpdate();
    }

    public override bool OnCmdMsg(WFCCommandMessage message) => editor.OnCmdMsg(message);
    public override bool CanUndo => editor.CanUndo;
    public override bool CanRedo => editor.CanRedo;
    public override bool CanCut => editor.CanCut;
    public override bool CanCopy => editor.CanCopy;
    public override bool CanPaste => editor.CanPaste;
    public override bool CanPrint => editor.CanPrint;
    public override void Undo() => editor.Undo();
    public override void Redo() => editor.Redo();
    public override void Cut() => editor.Cut();
    public override void Copy() => editor.Copy();
    public override void Paste() => editor.Paste();
    public override PrintDocument? CreatePrintDocument() => editor.CreatePrintDocument();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            editor.Document = null;
            editor.Dispose();
        }
        base.Dispose(disposing);
    }
}
