using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>The Add dialog (PLAN.md §7.2), opened from the toolbar's Add button.</summary>
public interface IAddItemsDialog
{
    /// <summary>Shows the dialog over the main window; it adds what the user confirms.</summary>
    void Show();
}

/// <summary>Shows <see cref="AddWindow"/> modally over the main window, with a fresh <see cref="AddViewModel"/> each time.</summary>
public sealed class AddItemsDialog(
    EngineSession session,
    LocalizationService localization,
    DisplayFormatter format,
    IUserPrompts prompts,
    IPlaylistPicker picker) : IAddItemsDialog
{
    public void Show()
    {
        var window = new AddWindow(new AddViewModel(session, localization, format, prompts, picker));
        if (Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }

        window.ShowDialog();
    }
}
