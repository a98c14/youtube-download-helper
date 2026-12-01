using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>The Watchers window (PLAN.md §7.2), opened from the toolbar and the sidebar's watchers section.</summary>
public interface IWatchersWindow
{
    /// <summary>Shows the window (or brings it to the front).</summary>
    void Show();
}

/// <summary>The watcher's Add/Edit dialog (PLAN.md §7.2).</summary>
public interface IWatcherEditor
{
    /// <summary>Shows the dialog modally; true when the watcher was saved.</summary>
    bool Edit(WatcherEditorViewModel editor);
}

/// <summary>Shows one <see cref="WatchersWindow"/> at a time over the main window.</summary>
public sealed class WpfWatchersWindow(
    EngineSession session,
    LocalizationService localization,
    DisplayFormatter format,
    IUserPrompts prompts,
    IWatcherEditor editor,
    QueueViewModel queue) : IWatchersWindow
{
    private WatchersWindow? _window;

    public void Show()
    {
        if (_window is not null)
        {
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
            return;
        }

        _window = new WatchersWindow(new WatchersViewModel(session, localization, format, prompts, editor, queue));
        _window.Closed += (_, _) => _window = null;
        if (Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            _window.Owner = owner;
        }

        _window.Show();
    }
}

/// <summary>Shows <see cref="WatcherEditorWindow"/> modally over the active window.</summary>
public sealed class WpfWatcherEditor : IWatcherEditor
{
    public bool Edit(WatcherEditorViewModel editor)
    {
        var window = new WatcherEditorWindow(editor);
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
        }

        return window.ShowDialog() == true;
    }
}
