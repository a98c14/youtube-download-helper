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
}
