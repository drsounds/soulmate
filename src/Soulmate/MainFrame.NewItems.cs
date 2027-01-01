using System.Diagnostics;
using System.Text;
using DrSounds.Soulmate.Core.Concept.Project;
using Soulmate.Core;

namespace Soulmate;

public sealed partial class MainFrame
{
    private ProjectConcept ProjectTypes => App.Concepts.GetFirst<ProjectConcept>()
        ?? throw new InvalidOperationException("The project concept is unavailable.");

    private static NewItemChoice Choice(DocType type) =>
        new(type, type.Title, type.Description, type.Category, type.Icon ?? SystemIcons.Application, type.DefaultFileName);

    private void ChooseNewFile()
    {
        string location = Ide.Workspace.Folders.FirstOrDefault()?.Path ?? "";
        using NewItemDialog dialog = new("New File", false, ProjectTypes.FileTypes.Select(Choice), location);
        AppearanceDialogFrame.Apply(dialog, Ide);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Selected?.Type is not FileType type)
            return;
        try
        {
            if (dialog.DirectoryPath.Length == 0)
            {
                NewFile(type, dialog.ItemName);
                return;
            }
            string directory = Path.GetFullPath(dialog.DirectoryPath);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, dialog.ItemName);
            using (FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (type.Template is null)
                {
                    using StreamWriter writer = new(stream, new UTF8Encoding(false));
                    writer.Write(type.CreateContent(dialog.ItemName));
                }
            }
            if (type.Template is null)
                OpenAnyFile(path);
            else if (NewFile(type, dialog.ItemName) is { } document)
                SaveCustomDocument(document, path);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "New File", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task ChooseNewProjectAsync()
    {
        string location = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(location))
            location = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using NewItemDialog dialog = new("New Project", true, ProjectTypes.ProjectTypes.Select(Choice), location);
        AppearanceDialogFrame.Apply(dialog, Ide);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Selected?.Type is not ProjectType type)
            return;
        try
        {
            string folder = ProjectFolder.Create(dialog.DirectoryPath, dialog.ItemName, type.CreateFiles(dialog.ItemName));
            string? start = type.StartFile is { Length: > 0 } file ? Path.GetFullPath(file, folder) : null;
            if (start is not null && (!Workspace.IsInside(folder, start) || !File.Exists(start)))
                start = null;
            if (dialog.OpenInNewWindow)
            {
                ProcessStartInfo process = new(Environment.ProcessPath!) { UseShellExecute = false };
                process.ArgumentList.Add("--new-window");
                process.ArgumentList.Add(folder);
                if (start is not null)
                    process.ArgumentList.Add(start);
                if (commandLine.UserData is { } userData)
                {
                    process.ArgumentList.Add("--user-data-dir");
                    process.ArgumentList.Add(userData);
                }
                if (commandLine.Extensions is { } extensions)
                {
                    process.ArgumentList.Add("--extensions-dir");
                    process.ArgumentList.Add(extensions);
                }
                Process.Start(process);
            }
            else if (await OpenWorkspaceAsync(folder) && start is not null)
                OpenAnyFile(start);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, exception.Message, "New Project", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

}
