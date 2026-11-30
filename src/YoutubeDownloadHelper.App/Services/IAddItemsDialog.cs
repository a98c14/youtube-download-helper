using System.Windows;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The Add dialog (PLAN.md §7.2), opened from the toolbar's Add button. #53 implements the real one (presets, folder,
/// the playlist picker); until then <see cref="PlaceholderAddItemsDialog"/> is a plain URL box.
/// </summary>
public interface IAddItemsDialog
{
    /// <summary>Shows the dialog over the main window; it adds what the user confirms.</summary>
    void Show();
}

/// <summary>
/// Until #53: one URL per line, added with the default preset and folder. Playlist and channel URLs are expanded to
/// all their videos (<c>expandPlaylists: all</c>).
/// </summary>
public sealed class PlaceholderAddItemsDialog(EngineSession session, LocalizationService localization) : IAddItemsDialog
{
    public void Show()
    {
        var window = new PlaceholderAddWindow(new ViewModels.PlaceholderAddViewModel(session, localization));
        if (Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }

        window.ShowDialog();
    }
}
