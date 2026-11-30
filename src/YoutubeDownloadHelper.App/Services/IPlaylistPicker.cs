using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>Shows the playlist/channel picker (PLAN.md §7.2) over the Add dialog, so the Add view model can be tested without windows.</summary>
public interface IPlaylistPicker
{
    /// <summary>
    /// Shows <paramref name="picker"/> modally. True when the user confirmed a selection
    /// (<see cref="PlaylistPickerViewModel.SelectedEntries"/>); false when cancelled.
    /// </summary>
    bool Pick(PlaylistPickerViewModel picker);
}

/// <summary>Shows <see cref="PlaylistPickerWindow"/> over the active window (the Add dialog).</summary>
public sealed class WpfPlaylistPicker : IPlaylistPicker
{
    public bool Pick(PlaylistPickerViewModel picker)
    {
        var window = new PlaylistPickerWindow(picker);
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            ?? Application.Current?.MainWindow;
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
        }

        return window.ShowDialog() == true;
    }
}
