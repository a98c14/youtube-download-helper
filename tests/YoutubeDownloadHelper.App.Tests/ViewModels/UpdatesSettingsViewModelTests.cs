using System.Net;
using System.Net.Http;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;

namespace YoutubeDownloadHelper.App.Tests.ViewModels;

/// <summary>Settings → Updates (PLAN.md §7.2): app version and Check now, tool versions, yt-dlp's channel, Roll back.</summary>
public sealed class UpdatesSettingsViewModelTests : IAsyncDisposable
{
    private const string Rollback = "POST /api/v1/tools/yt-dlp/rollback";

    private readonly ShellHarness _shell = new();
    private readonly FakeAppUpdater _updater = new();
    private readonly UpdateService _updates;
    private readonly SettingsViewModel _settings;

    public UpdatesSettingsViewModelTests()
    {
        _updates = new UpdateService(_updater, _shell.Session, new AppEvents());
        _settings = SettingsViewModel.Create(SettingsViewModelTests.Services(
            _shell, new FakeAutostart(), new CloseToTraySetting(_shell.Preferences, _shell.Session), updates: _updates));
        _shell.Engine.Tools = Tools(previous: "2026.10.26");
    }

    private UpdatesSettingsViewModel Page => _settings.Pages.OfType<UpdatesSettingsViewModel>().Single();

    public async ValueTask DisposeAsync()
    {
        _settings.Dispose();
        _updates.Dispose();
        await _shell.DisposeAsync();
    }

    private static ToolList Tools(string ytDlp = "2026.11.01", string? previous = null, bool managed = true) => new(
        [
            new ToolDetails(ToolNames.YtDlp, ytDlp, true, managed, YtDlpChannel.Stable, previous, new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero)),
            new ToolDetails(ToolNames.Ffmpeg, "7.1", true, managed, null, null, null),
            new ToolDetails(ToolNames.Deno, null, false, managed, null, null, null),
        ],
        false,
        YtDlpChannel.Stable);

    private async Task LoadAsync()
    {
        await _shell.StartAndWaitAsync();
        await _settings.LoadAsync();
        await Page.RefreshToolsAsync();
    }

    [Fact]
    public async Task Check_now_shows_up_to_date_then_a_new_version_to_install()
    {
        Assert.Equal("1.1.0", Page.AppVersion);
        Assert.Null(Page.AppStatus);
        Assert.True(Page.CheckAppCommand.CanExecute(null));
        Assert.False(Page.CanInstallApp);

        _updater.CheckError = new HttpRequestException("offline");
        await Page.CheckAppCommand.ExecuteAsync(null);
        Assert.Equal("Güncellemeler denetlenemedi. Ayrıntılar günlükte.", Page.AppStatus);
        Assert.True(Page.AppStatusIsError);

        _updater.CheckError = null;
        await Page.CheckAppCommand.ExecuteAsync(null);
        Assert.Equal("Uygulama güncel.", Page.AppStatus);
        Assert.False(Page.AppStatusIsError);

        _updater.Next = new AppUpdate("1.2.0");
        await Page.CheckAppCommand.ExecuteAsync(null);

        Assert.StartsWith("Yeni sürüm hazır: 1.2.0.", Page.AppStatus, StringComparison.Ordinal);
        Assert.True(Page.CanInstallApp);
        Assert.True(Page.InstallAppCommand.CanExecute(null));
    }

    [Fact]
    public void A_development_build_does_not_check()
    {
        var updater = new FakeAppUpdater { IsInstalled = false };
        using var updates = new UpdateService(updater, _shell.Session, new AppEvents());
        using var settings = SettingsViewModel.Create(SettingsViewModelTests.Services(
            _shell, new FakeAutostart(), new CloseToTraySetting(_shell.Preferences, _shell.Session), updates: updates));
        var page = settings.Pages.OfType<UpdatesSettingsViewModel>().Single();

        Assert.Equal("geliştirme sürümü", page.AppVersion);
        Assert.Equal("Güncellemeler yalnızca kurulu uygulamada denetlenir.", page.AppStatus);
        Assert.False(page.CheckAppCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_tools_are_listed_with_versions_channel_and_previous_version()
    {
        await LoadAsync();

        Assert.Equal(["yt-dlp", "ffmpeg", "deno"], Page.Tools.Select(t => t.Name));
        Assert.Equal(["2026.11.01", "7.1", "kurulu değil"], Page.Tools.Select(t => t.Version));
        Assert.StartsWith("Kararlı (Stable) · önceki: 2026.10.26 · denetlendi: ", Page.Tools[0].Details, StringComparison.Ordinal);
        Assert.Equal(string.Empty, Page.Tools[1].Details);
        Assert.Equal("2026.10.26", Page.RollbackVersion);
        Assert.True(Page.RollbackCommand.CanExecute(null));
    }

    [Fact]
    public async Task Tool_changes_from_the_engine_refresh_the_list()
    {
        await LoadAsync();

        _shell.Engine.Tools = Tools(ytDlp: "2026.12.01", previous: "2026.11.01");
        _shell.Engine.Publish(EventTypes.ToolsChanged, new ToolsChangedData([new ToolInfo(ToolNames.YtDlp, "2026.12.01", true)], true));

        await _shell.Until(() => Page.Tools.Count > 0 && Page.Tools[0].Version == "2026.12.01", "The tool list was not refreshed.");
        await _shell.Until(() => Page.RollbackVersion == "2026.11.01");
    }

    [Fact]
    public async Task Check_for_tool_updates_asks_the_engine()
    {
        await LoadAsync();

        await Page.CheckToolsCommand.ExecuteAsync(null);

        Assert.Contains("POST /api/v1/tools/check", _shell.Engine.Bodies);
        Assert.Equal("Araçlar arka planda denetleniyor; bitince liste güncellenir.", Page.ToolsMessage);
        Assert.False(Page.ToolsMessageIsError);
    }

    [Fact]
    public async Task Roll_back_asks_first_then_goes_back_to_the_previous_version()
    {
        await LoadAsync();
        _shell.Prompts.Answer = false;

        await Page.RollbackCommand.ExecuteAsync(null);

        Assert.Contains("yt-dlp'yi geri al: yt-dlp 2026.11.01 sürümünden 2026.10.26 sürümüne dönülsün mü?", _shell.Prompts.Asked);
        Assert.DoesNotContain(Rollback, _shell.Engine.Bodies);

        _shell.Prompts.Answer = true;
        _shell.Engine.Tools = Tools(ytDlp: "2026.10.26", previous: "2026.11.01");
        await Page.RollbackCommand.ExecuteAsync(null);

        Assert.Contains(Rollback, _shell.Engine.Bodies);
        Assert.Equal("yt-dlp artık 2026.10.26 sürümünde.", Page.ToolsMessage);
        Assert.Equal("2026.10.26", Page.Tools[0].Version);
    }

    [Fact]
    public async Task A_rejected_rollback_shows_the_engines_reason()
    {
        await LoadAsync();
        _shell.Engine.CommandError = (HttpStatusCode.Conflict, ToolCodes.PreviousVersionBroken);

        await Page.RollbackCommand.ExecuteAsync(null);

        Assert.True(Page.ToolsMessageIsError);
        Assert.Equal(_shell.Localization.Localize(new EngineMessage(ToolCodes.PreviousVersionBroken, ToolCodes.PreviousVersionBroken)), Page.ToolsMessage);
        Assert.True(Page.RollbackCommand.CanExecute(null));
    }

    [Fact]
    public async Task Without_a_previous_or_managed_yt_dlp_there_is_nothing_to_roll_back()
    {
        _shell.Engine.Tools = Tools();
        await LoadAsync();
        Assert.Null(Page.RollbackVersion);
        Assert.False(Page.RollbackCommand.CanExecute(null));

        _shell.Engine.Tools = Tools(previous: "2026.10.26", managed: false);
        await Page.RefreshToolsAsync();
        Assert.Null(Page.RollbackVersion);
        Assert.Contains("motor yapılandırmasında ayarlı", Page.Tools[0].Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_channel_is_saved_with_the_other_settings()
    {
        await LoadAsync();
        Assert.True(Page.IsStable);

        Page.IsNightly = true;
        Assert.False(Page.IsStable);
        await _settings.ApplyCommand.ExecuteAsync(null);

        var patch = Assert.Single(_shell.Engine.Bodies, b => b.StartsWith("PATCH ", StringComparison.Ordinal));
        Assert.Contains("\"ytDlpChannel\":\"nightly\"", patch, StringComparison.Ordinal);
        Assert.Equal(YtDlpChannel.Nightly, _shell.Engine.Settings.YtDlpChannel);

        Page.IsStable = true;
        Assert.False(Page.IsNightly);
    }
}
