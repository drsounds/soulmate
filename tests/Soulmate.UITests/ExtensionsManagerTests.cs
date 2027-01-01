using System.Reflection;
using DrSounds.Soulmate.Internal.Packages.Feature.Plugins;

namespace Soulmate.UITests;

public class ExtensionsManagerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefreshesMainPaneAfterClosedDialogOperation(bool fails)
    {
        using TestFolder folder = new();
        Harness.Run(folder.Path, async frame =>
        {
            await frame.PluginList.RefreshAsync();
            Label status = frame.PluginList.Controls.OfType<Label>().Single();
            status.Text = "Waiting for operation";
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<(PluginsPane Pane, Task Pending)> started = new();

            frame.BeginInvoke((Action)(() =>
            {
                ExtensionsManagerDialog dialog = Application.OpenForms.OfType<ExtensionsManagerDialog>().Single();
                try
                {
                    PluginsPane pane = dialog.Controls.OfType<TabControl>().Single().TabPages.Cast<TabPage>()
                        .SelectMany(page => page.Controls.OfType<PluginsPane>()).Single();
                    async Task<string> Action()
                    {
                        await release.Task;
                        if (fails)
                            throw new InvalidOperationException("Simulated failure");
                        return "Finished";
                    }
                    typeof(PluginsPane).GetMethod("RunAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(pane, [new Func<Task<string>>(Action)]);
                    started.SetResult((pane, pane.PendingOperation));
                }
                catch (Exception exception)
                {
                    started.SetException(exception);
                }
                finally
                {
                    dialog.Close();
                }
            }));

            ExtensionsManagerDialog.ShowFor(frame);
            (PluginsPane pane, Task pending) = await started.Task;
            Assert.True(pane.IsDisposed);
            Assert.False(pending.IsCompleted);
            Assert.Equal("Waiting for operation", status.Text);
            release.SetResult();
            await pending;
            await Harness.Until(() => status.Text != "Waiting for operation", "the main plugin pane refresh");
        });
    }
}
