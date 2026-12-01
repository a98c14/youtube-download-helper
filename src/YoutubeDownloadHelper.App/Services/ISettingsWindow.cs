using System.Windows;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>The Settings window (PLAN.md §7.2), opened from the toolbar.</summary>
public interface ISettingsWindow
{
    bool IsAvailable { get; }

    /// <summary>Shows the window (or brings it to the front).</summary>
    void Show();
}

/// <summary>A window without settings (tests of other windows).</summary>
public sealed class NoSettingsWindow : ISettingsWindow
{
    public bool IsAvailable => false;

    public void Show()
    {
    }
}

/// <summary>Shows one <see cref="SettingsWindow"/> at a time over the main window, with a fresh view model each time.</summary>
public sealed class WpfSettingsWindow(SettingsServices services) : ISettingsWindow
{
    private SettingsWindow? _window;

    public bool IsAvailable => true;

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

        _window = new SettingsWindow(SettingsViewModel.Create(services));
        _window.Closed += (_, _) => _window = null;
        if (Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            _window.Owner = owner;
        }

        _window.Show();
    }
}
