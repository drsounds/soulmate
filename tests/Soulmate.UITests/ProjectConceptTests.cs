using DrSounds.Soulmate.Core.Concept.Project;
using DrSounds.WFC;
using System.Runtime.InteropServices;
using System.Text;
using Soulmate.Core;

namespace Soulmate.UITests;

public class ProjectConceptTests
{
    private delegate bool ThreadWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, ThreadWindowCallback callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, int message, nint wide, nint @long);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    private static System.Windows.Forms.Timer DeclineMessageBox()
    {
        System.Windows.Forms.Timer timer = new() { Interval = 50 };
        timer.Tick += (_, _) => EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            StringBuilder name = new(16);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() == "#32770")
                PostMessage(window, 0x111, 7, 0);
            return true;
        }, 0);
        timer.Start();
        return timer;
    }

    private sealed class SampleDocument : WFCDocument
    {
        public override void Serialize(WFCArchive archive) { }
    }

    private sealed class SampleView : WFCView
    {
        public bool Undone { get; private set; }
        public override bool CanUndo => true;
        public override bool CanPrint => true;
        public override void Undo() => Undone = true;
    }

    private sealed class SamplePlugin : WFCPlugin
    {
        public ProjectType Project { get; } = new("Plugin project", "", _ => new Dictionary<string, string>());
        public FileType File { get; } = new("Plugin file", "", ".sample");

        protected override void OnActivate(WFCAspectContext context)
        {
            ProjectConcept concept = context.App.Concepts.GetFirst<ProjectConcept>()!;
            concept.Register(context, Project);
            concept.Register(context, File);
        }
    }

    [Fact]
    public void PluginContributionsFollowItsLifetime()
    {
        using TestFolder folder = new();
        Harness.Run(folder.Path, frame =>
        {
            ProjectConcept concept = frame.App.Concepts.GetFirst<ProjectConcept>()!;
            SamplePlugin plugin = new();
            frame.App.Plugins.Register(plugin);
            Assert.Contains(plugin.Project, concept.ProjectTypes);
            Assert.Contains(plugin.File, concept.FileTypes);
            Assert.True(frame.App.Plugins.SetEnabled(plugin, false));
            Assert.DoesNotContain(plugin.Project, concept.ProjectTypes);
            Assert.DoesNotContain(plugin.File, concept.FileTypes);
            Assert.True(frame.App.Plugins.SetEnabled(plugin, true));
            Assert.Contains(plugin.Project, concept.ProjectTypes);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void FileOpenedAsTextStaysInItsEditor()
    {
        using TestFolder folder = new();
        string path = folder.Write("text.sample", "text");
        Harness.Run(folder.Path, frame =>
        {
            EditorDocument editor = frame.OpenFile(path)!;
            frame.App.AddDocTemplate(new WFCMultiDocTemplate<SampleDocument, SampleView>
            {
                Title = "Sample", Description = "A custom document", FileExtension = ".sample",
                Icon = SystemIcons.Application, DocumentFactory = () => new SampleDocument { Title = "Sample" },
                ViewFactory = () => new SampleView()
            });
            Assert.Same(editor, frame.OpenAnyFile(path));
            Assert.Same(editor, frame.OpenFile(path));
            Assert.Empty(frame.CustomDocuments);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void CustomDocumentOpensSavesRoutesCommandsAndCloses()
    {
        using TestFolder folder = new();
        Harness.Run(folder.Path, frame =>
        {
            WFCMultiDocTemplate<SampleDocument, SampleView> template = new()
            {
                Title = "Sample", Description = "A custom document", FileExtension = ".sample",
                Icon = SystemIcons.Application, DocumentFactory = () => new SampleDocument { Title = "Sample" },
                ViewFactory = () => new SampleView()
            };
            frame.App.AddDocTemplate(template);
            FileType type = new("Sample", "A custom document", ".sample", template: template);
            WFCDocument document = frame.NewFile(type)!;
            SampleView view = Assert.Single(document.Views.OfType<SampleView>());
            WFCView proxy = Assert.IsAssignableFrom<WFCView>(frame.GetActiveView());
            Assert.NotSame(view, proxy);
            Assert.True(proxy.CanUndo);
            Assert.True(proxy.CanPrint);
            proxy.Undo();
            Assert.True(view.Undone);

            string path = Path.Combine(folder.Path, "test.sample");
            document.SetModified();
            Assert.True(frame.SaveCustomDocument(document, path));
            Assert.False(document.IsModified);
            Assert.Equal(path, document.FilePath);
            Assert.Same(document, frame.OpenAnyFile(path));
            Assert.Single(frame.CustomDocuments);
            File.WriteAllText(path, "external");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
            document.SetModified();
            using (DeclineMessageBox())
                Assert.False(frame.SaveCustomDocument(document, path));
            Assert.True(document.IsModified);
            Assert.Equal("external", File.ReadAllText(path));
            Assert.True(frame.SaveCustomDocument(document, Path.Combine(folder.Path, "copy.sample")));
            path = document.FilePath!;
            frame.MoveTab(frame.Docks.Find(view)!, DockPlace.Left);
            Assert.True(frame.ExecuteCommand(WFCCommand.FileClose));
            Assert.Empty(frame.CustomDocuments);
            Assert.True(view.IsDisposed);
            Assert.NotNull(frame.OpenAnyFile(path));
            return Task.CompletedTask;
        });
    }
}
