using System.Text.Json.Nodes;
using Soulmate.Core;

namespace Soulmate.UITests;

public class SettingsDialogTests
{
    [Fact]
    public void EditsAndResetsUserSettingsWithoutDroppingComments()
    {
        using TestFolder folder = new();
        Directory.CreateDirectory(Path.Combine(folder.Data, "User"));
        string path = Path.Combine(folder.Data, "User", "settings.json");
        File.WriteAllText(path, "{\n  \"other\": 1,\n  // keep this comment\n  \"editor.tabSize\": 2,\n  \"last\": true\n}\n");
        Harness.Run(folder.Path, frame =>
        {
            bool saved = Drive(() => SettingsDialogs.ShowUser(frame), dialog =>
            {
                Control[] search = dialog.Controls.Find("SettingsSearch", true);
                ((TextBox)search.Single()).Text = "editor.tabSize";
                ((Button)dialog.Controls.Find("ResetSetting", true).Single()).PerformClick();
                ((TextBox)search.Single()).Text = "editor.insertSpaces";
                ((CheckBox)dialog.Controls.Find("BooleanValue", true).Single()).Checked = false;
                ((Button)dialog.Controls.Find("ApplySettings", true).Single()).PerformClick();
                Assert.False(frame.Ide.Settings.GetBool("editor.insertSpaces"));
                dialog.Close();
            });
            Assert.True(saved);
            string text = File.ReadAllText(path);
            JsonObject data = Jsonc.Parse(text)!.AsObject();
            Assert.Contains("// keep this comment", text);
            Assert.False(data.ContainsKey("editor.tabSize"));
            Assert.Equal(1, data["other"]!.GetValue<int>());
            Assert.False(data["editor.insertSpaces"]!.GetValue<bool>());
            return Task.CompletedTask;
        }, folder.Data);
    }

    [Fact]
    public void SavesProjectJsoncAndKeepsUneditedProperties()
    {
        using TestFolder folder = new();
        string path = folder.Write(".vscode/launch.json", "{\n // keep\n \"version\": \"0.2.0\",\n \"configurations\": []\n}\n");
        Harness.Run(folder.Path, frame =>
        {
            bool saved = Drive(() => SettingsDialogs.ShowProject(frame), dialog =>
            {
                TabControl tabs = dialog.Controls.OfType<TabControl>().Single();
                TabPage launch = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text == "launch.json");
                tabs.SelectedTab = launch;
                TextBox editor = (TextBox)launch.Controls.Find("JsonEditor", true).Single();
                editor.Text = editor.Text.Replace("\"configurations\": []", "\"configurations\": [{ \"name\": \"Test\", \"custom\": true }]");
                ((Button)dialog.Controls.Find("ApplySettings", true).Single()).PerformClick();
                dialog.Close();
            });
            Assert.True(saved);
            string text = File.ReadAllText(path);
            Assert.Contains("// keep", text);
            JsonNode root = Jsonc.Parse(text)!;
            Assert.Equal("0.2.0", root["version"]!.GetValue<string>());
            Assert.True(root["configurations"]![0]!["custom"]!.GetValue<bool>());
            return Task.CompletedTask;
        });
    }

    private static bool Drive(Func<bool> show, Action<Form> interact)
    {
        Exception? error = null;
        using System.Windows.Forms.Timer timer = new() { Interval = 20 };
        timer.Tick += (_, _) =>
        {
            Form? dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.GetType().Name == "SettingsDialog");
            if (dialog is null) return;
            timer.Stop();
            try { interact(dialog); }
            catch (Exception exception) { error = exception; dialog.Close(); }
        };
        timer.Start();
        bool result = show();
        if (error is not null) throw new InvalidOperationException("Could not operate settings dialog.", error);
        return result;
    }
}
