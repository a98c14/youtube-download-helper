using Microsoft.Toolkit.Uwp.Notifications;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Tests.Services;

/// <summary>The engine's <c>notify</c> events as toasts, and what clicking them does (PLAN.md §6.3, §7.3).</summary>
public sealed class NotificationServiceTests : IAsyncDisposable
{
    private const string File = @"C:\İndirmeler\ılık şarkı.mp4";

    private readonly ShellHarness _shell = new();
    private readonly FakeToastPresenter _toasts = new();
    private readonly AppEvents _events = new();
    private readonly AppEventLog _log;
    private readonly NotificationService _notifications;

    public NotificationServiceTests()
    {
        _log = new AppEventLog(_events);
        _notifications = new NotificationService(_shell.Session, _shell.Localization, _toasts, _shell.Shell, _events);
    }

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    [Fact]
    public void A_finished_download_opens_its_folder_with_the_file_selected()
    {
        var toast = Show(NotifyCodes.ItemCompleted, ("itemId", "7"), ("title", "Işık şarkısı"), ("filePath", File));

        Assert.Equal(new AppToast("İndirildi: Işık şarkısı", "Klasörü açmak için tıklayın.", ToastAction.OpenFolder, File), toast);

        _toasts.Click(toast);
        Assert.Equal(["select:" + File], _shell.Shell.Opened);
        Assert.Equal(0, _log.ShowWindow);
    }

    [Fact]
    public void A_click_on_a_file_that_cannot_be_shown_opens_the_window()
    {
        _shell.Shell.Succeeds = false;
        var toast = Show(NotifyCodes.ItemCompleted, ("title", "x"), ("filePath", File));

        _toasts.Click(toast);

        Assert.Equal(1, _log.ShowWindow);
    }

    [Fact]
    public void A_finished_download_without_a_file_opens_the_window()
    {
        var toast = Show(NotifyCodes.ItemCompleted, ("title", "x"));

        Assert.Equal(ToastAction.OpenWindow, toast.Action);
        _toasts.Click(toast);
        Assert.Empty(_shell.Shell.Opened);
        Assert.Equal(1, _log.ShowWindow);
    }

    [Fact]
    public void A_failed_download_says_why_when_it_can()
    {
        var toast = Show(NotifyCodes.ItemFailed, ("itemId", "7"), ("title", "Video"), ("errorCode", "error.unavailable.private"));
        Assert.Equal(new AppToast("İndirilemedi: Video", "Bu video gizli.", ToastAction.OpenWindow), toast);

        var unknown = Show(NotifyCodes.ItemFailed, ("title", "Video"), ("errorCode", "error.not.a.code"));
        Assert.Null(unknown.Detail);

        _toasts.Click(toast);
        Assert.Equal(1, _log.ShowWindow);
    }

    [Fact]
    public void An_expired_login_asks_for_the_login()
    {
        var toast = Show(NotifyCodes.AuthLoginNeeded);

        Assert.Equal(ToastAction.Login, toast.Action);
        Assert.StartsWith("YouTube oturumunuzun süresi doldu.", toast.Text, StringComparison.Ordinal);
        Assert.Equal("Giriş yapmak için tıklayın.", toast.Detail);

        _toasts.Click(toast);
        Assert.Equal(1, _log.Login);
        Assert.Equal(1, _log.ShowWindow);
    }

    [Fact]
    public void A_watcher_that_found_videos_opens_the_window()
    {
        var toast = Show(NotifyCodes.WatcherNewItems, ("watcherId", "3"), ("title", "Kanal"), ("count", "4"));

        Assert.Equal(new AppToast("Kanal: 4 yeni video", null, ToastAction.OpenWindow), toast);
        _toasts.Click(toast);
        Assert.Equal(1, _log.ShowWindow);
    }

    [Fact]
    public void An_app_update_asks_for_the_update()
    {
        _notifications.NotifyUpdateAvailable("1.2.0");
        var toast = Assert.Single(_toasts.Shown);

        Assert.Equal(new AppToast("Yeni sürüm hazır: 1.2.0", "Güncellemek için tıklayın.", ToastAction.Update), toast);
        _toasts.Click(toast);
        Assert.Equal(1, _log.Update);
    }

    [Fact]
    public void Toasts_are_in_the_UI_language_at_the_time()
    {
        _shell.Localization.SetLanguage(UiLanguages.English);

        Assert.Equal(
            new AppToast("Downloaded: Video", "Click to open the folder.", ToastAction.OpenFolder, File),
            Show(NotifyCodes.ItemCompleted, ("title", "Video"), ("filePath", File)));
        Assert.Equal("Download failed: Video", Show(NotifyCodes.ItemFailed, ("title", "Video")).Text);
        Assert.Equal("Click to log in.", Show(NotifyCodes.AuthLoginNeeded).Detail);
        Assert.Equal("Kanal: 4 new videos", Show(NotifyCodes.WatcherNewItems, ("title", "Kanal"), ("count", "4")).Text);
        _notifications.NotifyUpdateAvailable("1.2.0");
        Assert.Equal("A new version is available: 1.2.0", _toasts.Shown[^1].Text);
    }

    [Fact]
    public void An_unknown_code_shows_nothing_and_a_missing_arg_falls_back_to_the_English_text()
    {
        Assert.False(_notifications.Notify(new NotifyData(new EngineMessage("notify.something.new", new Dictionary<string, string>(), "New"), null)));
        Assert.Empty(_toasts.Shown);

        var toast = Show(NotifyCodes.ItemCompleted);
        Assert.Equal("(fallback)", toast.Text);
    }

    [Fact]
    public async Task The_engines_notify_events_become_toasts()
    {
        await _shell.StartAndWaitAsync();

        _shell.Engine.Publish(EventTypes.Notify, Notify(NotifyCodes.ItemCompleted, ("title", "Video"), ("filePath", File)));

        await Eventually.True(() => _toasts.Shown.Count == 1);
        Assert.Equal("İndirildi: Video", _toasts.Shown[0].Text);
    }

    [Fact]
    public void Toast_arguments_round_trip_and_foreign_ones_are_ignored()
    {
        var arguments = new ToastArguments().Add("action", nameof(ToastAction.OpenFolder)).Add("arg", @"C:\a;b=c%.mp4").ToString();

        Assert.Equal(new ToastActivation(ToastAction.OpenFolder, @"C:\a;b=c%.mp4"), ToolkitToastPresenter.Parse(arguments));
        Assert.Equal(new ToastActivation(ToastAction.Login, null), ToolkitToastPresenter.Parse("action=Login"));
        Assert.Null(ToolkitToastPresenter.Parse(null));
        Assert.Null(ToolkitToastPresenter.Parse("action=1"));
        Assert.Null(ToolkitToastPresenter.Parse("action=Explode"));
        Assert.Null(ToolkitToastPresenter.Parse("other=1"));
    }

    private static NotifyData Notify(string code, params (string Key, string Value)[] args) =>
        new(new EngineMessage(code, args.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal), "(fallback)"), null);

    private AppToast Show(string code, params (string Key, string Value)[] args)
    {
        Assert.True(_notifications.Notify(Notify(code, args)));
        return _toasts.Shown[^1];
    }
}
