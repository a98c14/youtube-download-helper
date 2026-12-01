using System.Runtime.InteropServices;
using System.Windows;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Questions and the clipboard, so view models can be tested without windows.</summary>
public interface IUserPrompts
{
    /// <summary>Asks a yes/no question about something that cannot be undone; true for yes.</summary>
    bool Confirm(string title, string message);

    /// <summary>Puts text on the clipboard; false when another app holds it.</summary>
    bool CopyText(string text);

    /// <summary>The clipboard's text; null when it holds none or another app holds it.</summary>
    string? ReadText();

    /// <summary>Asks for a folder, starting in <paramref name="initialFolder"/>; null when cancelled.</summary>
    string? PickFolder(string? initialFolder);

    /// <summary>Asks for a file to open (<paramref name="filter"/> as in a file dialog); null when cancelled.</summary>
    string? PickFile(string filter);

    /// <summary>Asks where to save a new file; null is cancel.</summary>
    string? PickSaveFile(string fileName, string filter);

    void ShowError(string title, string message);
}

public sealed class WpfUserPrompts : IUserPrompts
{
    public bool Confirm(string title, string message)
    {
        var owner = Application.Current?.MainWindow;
        var answer = owner is { IsVisible: true }
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }

    public bool CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (COMException)
        {
            // CLIPBRD_E_CANT_OPEN: another app has it open.
            return false;
        }
    }

    public string? ReadText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    public string? PickFolder(string? initialFolder)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog();
        if (!string.IsNullOrWhiteSpace(initialFolder) && System.IO.Directory.Exists(initialFolder))
        {
            dialog.InitialDirectory = initialFolder;
        }

        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true ? dialog.FolderName : null;
    }

    public string? PickFile(string filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = true };
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true ? dialog.FileName : null;
    }

    public string? PickSaveFile(string fileName, string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = fileName, Filter = filter, OverwritePrompt = true, AddExtension = true };
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true ? dialog.FileName : null;
    }

    public void ShowError(string title, string message)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        _ = owner is null
            ? MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error)
            : MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
