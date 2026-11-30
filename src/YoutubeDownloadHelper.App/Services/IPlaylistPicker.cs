using YoutubeDownloadHelper.App.ViewModels;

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
