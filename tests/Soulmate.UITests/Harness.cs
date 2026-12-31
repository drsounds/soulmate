using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Soulmate.Core;

namespace Soulmate.UITests;

/// <summary>Runs the main window on a thread of its own, behind all other windows and almost transparent.</summary>
internal static class Harness
{
    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint context, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wide, nint @long);

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsCallback callback, nint parameter);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    public static ContextMenuStrip RightClickFirstTab(Control group)
    {
        SendMessage(group.Handle, 0x205, 0, (nint)(14 << 16 | 12));
        ContextMenuStrip? menu = null;
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            if (Control.FromHandle(window) is ContextMenuStrip { Visible: true } found)
                menu = found;
            return true;
        }, 0);
        return menu ?? throw new InvalidOperationException("The tab menu did not open.");
    }

    /// <summary>Drags the first tab of a group to a point of the screen, with the messages that the mouse would send.</summary>
    public static async Task DragFirstTab(Control group, Point target)
    {
        const int move = 0x200, down = 0x201, up = 0x202;
        nint window = group.Handle;
        Point start = new(12, 14), end = group.PointToClient(target);
        void Send(int message, Point point, int button) => SendMessage(window, message, button, (nint)(point.Y << 16 | point.X & 0xFFFF));
        Send(down, start, 1);
        Send(move, new Point(start.X + 20, start.Y), 1);
        Send(move, end, 1);
        Send(up, end, 0);
        await Task.Delay(50);
    }

    public static string Root { get; } = Path.GetFullPath(Path.Combine(Source(), "..", ".."));
    private static string Source([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    public static void Run(string workspace, Func<MainFrame, Task> test, string? userData = null)
    {
        string data = userData ?? Path.Combine(workspace, "..", "data");
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using MainFrame frame = new SoulmateApp(CommandLine.Parse([workspace, "--user-data-dir", data, "--extensions-dir", Path.Combine(data, "extensions")])).CreateHiddenFrame();
            Application.ThreadException += (_, e) => failure ??= e.Exception;
            frame.Shown += async (_, _) =>
            {
                const uint keepBounds = 0x3, noActivate = 0x10;
                SetWindowPos(frame.Handle, 1, 0, 0, 0, 0, keepBounds | noActivate);
                try
                {
                    await frame.Started.WaitAsync(TimeSpan.FromSeconds(20));
                    await test(frame).WaitAsync(TimeSpan.FromSeconds(50));
                }
                catch (Exception exception)
                {
                    failure ??= new InvalidOperationException($"{exception.Message}\n--- Text\n{frame.ActiveTextDocument?.CurrentText}\n--- Output\n{frame.OutputText.GetText("Soulmate")}\n{frame.OutputText.GetText("Extensions")}\n{frame.OutputText.GetText("Languages")}", exception);
                }
                foreach (EditorDocument document in frame.Ide.Documents)
                    document.SetModified(false);
                frame.Close();
            };
            Application.Run(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(80)))
            throw new TimeoutException("The window did not close.");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    public static async Task Until(Func<bool> condition, string what, int seconds = 25)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end)
                throw new TimeoutException($"Waited in vain for {what}.");
            await Task.Delay(30);
        }
    }

    public static async Task<Bitmap> Capture(Form form, string name)
    {
        // Idle handlers and paint messages come first.
        await Task.Delay(400);
        form.Refresh();
        Bitmap bitmap = new(form.Width, form.Height);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            nint context = g.GetHdc();
            PrintWindow(form.Handle, context, 2);
            g.ReleaseHdc(context);
        }
        string folder = Path.Combine(Root, "artifacts", "screens");
        Directory.CreateDirectory(folder);
        bitmap.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        return bitmap;
    }
}

internal sealed class TestFolder : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("soulmate-ui-").FullName;

    public TestFolder() => Directory.CreateDirectory(Path);

    public string Path => System.IO.Path.Combine(root, "sample");
    public string Data => System.IO.Path.Combine(root, "data");

    public string Write(string name, string text)
    {
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                Directory.Delete(root, true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
