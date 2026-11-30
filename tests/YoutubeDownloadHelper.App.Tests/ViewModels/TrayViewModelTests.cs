using System.Runtime.ExceptionServices;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>The tray menu (PLAN.md §7.3) and the close-to-tray setting.</summary>
public sealed class TrayViewModelTests : IAsyncDisposable
{
    private readonly ShellHarness _shell = new();
    private readonly AppEvents _events = new();
    private readonly AppEventLog _log;
    private readonly TrayViewModel _tray;

    public TrayViewModelTests()
    {
        _log = new AppEventLog(_events);
        _tray = new TrayViewModel(_shell.Session, _shell.Localization, _shell.Queue, _shell.AddDialog, _events);
    }

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public async Task Pause_all_and_Resume_all_follow_the_users_pause()
    {
        Assert.False(_tray.PauseResumeCommand.CanExecute(null));
        await _shell.StartAndWaitAsync();
        await _shell.Until(() => _tray.PauseResumeCommand.CanExecute(null));
        Assert.Equal("Tümünü duraklat", _tray.PauseResumeText);

        await _tray.PauseResumeCommand.ExecuteAsync(null);
        Assert.Contains("POST /api/v1/queue/pause", _shell.Engine.Requests);

        _shell.Engine.Publish(EventTypes.QueueBlocked, new QueueBlockData(QueueBlock.PausedByUser, null));
        await _shell.Until(() => _tray.IsPaused);
        Assert.Equal("Tümünü sürdür", _shell.Read(() => _tray.PauseResumeText));

        await _tray.PauseResumeCommand.ExecuteAsync(null);
        Assert.Contains("POST /api/v1/queue/resume", _shell.Engine.Requests);

        // Other blocks are not the user's pause.
        _shell.Engine.Publish(EventTypes.QueueUnblocked, new QueueBlockData(QueueBlock.PausedByUser, null));
        _shell.Engine.Publish(EventTypes.QueueBlocked, new QueueBlockData(QueueBlock.DiskFull, null));
        await _shell.Until(() => _shell.Store.Blocks.Contains(QueueBlock.DiskFull));
        Assert.False(_shell.Read(() => _tray.IsPaused));
    }

    [Fact]
    public async Task Add_from_clipboard_shows_the_window_and_the_Add_dialog()
    {
        Assert.False(_tray.AddFromClipboardCommand.CanExecute(null));
        await _shell.StartAndWaitAsync();
        await _shell.Until(() => _tray.AddFromClipboardCommand.CanExecute(null));

        _tray.AddFromClipboardCommand.Execute(null);

        Assert.Equal(1, _log.ShowWindow);
        Assert.Equal(1, _shell.AddDialog.Shown);
    }

    [Fact]
    public void Open_and_Exit_are_requests_to_the_app()
    {
        _tray.OpenCommand.Execute(null);
        _tray.ExitCommand.Execute(null);

        Assert.Equal(1, _log.ShowWindow);
        Assert.Equal(1, _log.Exit);
    }

    [Fact]
    public void The_menu_follows_the_language()
    {
        Assert.Equal(["Aç", "Tümünü duraklat", "Panodan ekle", "Çıkış"], Texts());

        _shell.Localization.SetLanguage(UiLanguages.English);

        Assert.Equal(["Open", "Pause all", "Add from clipboard", "Exit"], Texts());
    }

    [Fact]
    public void The_tray_icon_menu_shows_the_view_models_texts()
    {
        IReadOnlyList<(string Text, bool Enabled)>? items = null;
        OnStaThread(() =>
        {
            using var icon = new TrayIcon(_tray);
            items = icon.MenuItems;
        });

        Assert.Equal([("Aç", true), ("Tümünü duraklat", false), ("Panodan ekle", false), ("Çıkış", true)], items);
    }

    [Fact]
    public async Task Close_to_tray_is_on_by_default_and_follows_the_engines_setting()
    {
        var setting = new CloseToTraySetting(_shell.Preferences, _shell.Session);
        Assert.True(setting.Value);

        _shell.Engine.Settings = _shell.Engine.Settings with { CloseToTray = false };
        await _shell.StartAndWaitAsync();
        await Eventually.True(() => !setting.Value);
        await setting.LastSync;
        Assert.False(_shell.Preferences.Load().CloseToTray);

        // The copy decides before the engine answers.
        Assert.False(new CloseToTraySetting(_shell.Preferences, _shell.Session).Value);

        setting.Set(true);
        Assert.True(_shell.Preferences.Load().CloseToTray);
    }

    private static void OnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private string[] Texts() => [_tray.OpenText, _tray.PauseResumeText, _tray.AddFromClipboardText, _tray.ExitText];
}
