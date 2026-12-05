using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Auth;
using YoutubeDownloadHelper.Core.Errors;
using YoutubeDownloadHelper.Core.Events;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Presets;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Resolve;
using YoutubeDownloadHelper.Core.Runner;
using YoutubeDownloadHelper.Core.Tests.FakeYtDlp;
using YoutubeDownloadHelper.Core.Tests.Persistence;
using YoutubeDownloadHelper.Core.Tests.Scheduling;
using YoutubeDownloadHelper.Core.Tools;
using YoutubeDownloadHelper.Core.Watchers;

namespace YoutubeDownloadHelper.Core.Tests.Watchers;

/// <summary>
/// The watchers on a queue actor, with the real resolver running <c>YoutubeDownloadHelper.FakeYtDlp</c> and the engine's
/// cookie stack, on a <see cref="FakeTimeProvider"/> over a migrated <see cref="TestDataRoot"/>. No scheduler runs, so
/// queued items stay queued. Polls have no gap and no jitter unless a test passes options. The channel is
/// <c>https://fake.test/channel?countfile=…</c>: <see cref="SetUploads"/> sets how many videos each of its tabs lists.
/// </summary>
public sealed class WatcherHarness : IAsyncDisposable
{
    private WatcherHarness(TestDataRoot root, WatcherOptions? options)
    {
        Root = root;
        Options = options ?? new WatcherOptions { MinPollGap = TimeSpan.Zero, MaxPollGap = TimeSpan.Zero, IntervalJitter = 0 };
        Actor = new QueueActor(root.ContextFactory, root.Paths, Bus, root.Time, NullLogger<QueueActor>.Instance);
        CookieStore = new CookieJarStore(root.Paths, new DpapiSecretProtector(), Time, NullLogger<CookieJarStore>.Instance);
        Auth = new AuthManager(CookieStore, Actor, new AuthVerificationRequests(), Bus, Time, NullLogger<AuthManager>.Instance);
        var cookies = new CookieFileProvider(Auth, root.Paths, NullLogger<CookieFileProvider>.Instance);
        var builder = new YtDlpCommandBuilder(
            root.Paths,
            new ConfiguredToolLocator(root.Paths, new ToolLocatorOptions { YtDlp = FakeYtDlpProcess.ExePath }),
            new PresetRegistry());
        var runner = new YtDlpRunner(TimeProvider.System, new NoToolUsage(), NullLogger<YtDlpRunner>.Instance);
        Resolver = new UrlResolver(builder, runner, new ErrorClassifier(), ToolHealth, cookies, NullLogger<UrlResolver>.Instance);
        Schedule = new WatcherSchedule(Options, Time);
        Manager = new WatcherManager(root.ContextFactory, Actor, Resolver, Schedule, Bus, Time, NullLogger<WatcherManager>.Instance);
        Poller = new WatcherPoller(Manager, Schedule, Resolver, Auth, Verification, ToolHealth, Bus, Options, Time, NullLogger<WatcherPoller>.Instance);
        Events = Bus.Subscribe();
        CountFile = Path.Combine(root.Paths.Root, "uploads.txt");
        SetUploads(5);
    }

    public TestDataRoot Root { get; }

    public WatcherOptions Options { get; }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero));

    public EventBus Bus { get; } = new();

    public QueueActor Actor { get; }

    public CookieJarStore CookieStore { get; }

    public AuthManager Auth { get; }

    public FakeToolHealth ToolHealth { get; } = new();

    public CountingTriggers Verification { get; } = new();

    public UrlResolver Resolver { get; }

    public WatcherSchedule Schedule { get; }

    public WatcherManager Manager { get; }

    public WatcherPoller Poller { get; }

    public EventSubscription Events { get; }

    /// <summary>The file the fake channel's listings read their length from.</summary>
    public string CountFile { get; }

    /// <summary>The fake channel; every tab lists <see cref="SetUploads"/> entries, newest first.</summary>
    public string ChannelUrl => ChannelUrlWith();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<WatcherHarness> StartAsync(WatcherOptions? options = null, bool poller = true)
    {
        var root = await new TestDataRoot().InitializedAsync();
        var harness = new WatcherHarness(root, options);
        await harness.Actor.StartAsync(Ct);
        if (poller)
        {
            await harness.Poller.StartAsync(Ct);
        }

        return harness;
    }

    /// <summary>The fake channel with more query parameters, e.g. <c>membersfail=login</c>.</summary>
    public string ChannelUrlWith(string? extra = null) =>
        "https://fake.test/channel?countfile=" + Uri.EscapeDataString(CountFile) + (extra is null ? string.Empty : "&" + extra);

    /// <summary>How many videos every tab of the fake channel has: entries <paramref name="count"/> down to 1.</summary>
    public void SetUploads(int count) => File.WriteAllText(CountFile, count.ToString(CultureInfo.InvariantCulture));

    public Task LogInAsync(string psidts = "psidts-0") => Auth.SetCookiesAsync(Tests.Auth.Cookies.Login(psidts), CookieSource.Login, Ct);

    public async Task<Watcher> CreateAsync(
        string? url = null,
        WatcherIncludes? include = null,
        WatcherBackfill backfill = WatcherBackfill.None,
        int? backfillCount = null,
        string presetId = "best",
        string? folder = null,
        int intervalMinutes = 60,
        bool enabled = true,
        bool transcript = false)
    {
        var result = await Manager.CreateAsync(
            new NewWatcher(url ?? ChannelUrl, include ?? new WatcherIncludes(), presetId, folder, intervalMinutes, enabled, backfill, backfillCount, transcript),
            Ct);
        Assert.Null(result.Failure);
        return result.Watcher!;
    }

    /// <summary>Waits until the poller has finished <paramref name="polls"/> polls and waits again.</summary>
    public async Task<WatcherPollerIdle> WaitIdleAsync(long polls)
    {
        WatcherPollerIdle? idle = null;
        await SchedulerHarness.WaitUntilAsync(
            () =>
            {
                idle = Poller.Idle;
                return Task.FromResult(idle is { } i && i.Polls >= polls);
            },
            () => $"the poller to be idle after {polls} polls (polls: {Poller.Polls})");
        return idle!;
    }

    /// <summary>Moves the clock once the poller waits after <paramref name="polls"/> polls.</summary>
    public async Task AdvanceAsync(long polls, TimeSpan by)
    {
        await WaitIdleAsync(polls);
        Time.Advance(by);
    }

    public async Task<Watcher> WatcherAsync(long watcherId) => (await Manager.GetAsync(watcherId, Ct))!;

    /// <summary>Every item, oldest first.</summary>
    public async Task<List<ItemEntity>> ItemsAsync()
    {
        await using var db = Root.CreateContext();
        return await db.Items.AsNoTracking().OrderBy(i => i.Id).ToListAsync(Ct);
    }

    /// <summary>Every event published so far that has not been drained yet.</summary>
    public List<EngineEvent> DrainEvents()
    {
        var events = new List<EngineEvent>();
        while (Events.Reader.TryRead(out var e))
        {
            events.Add(e);
        }

        return events;
    }

    public async ValueTask DisposeAsync()
    {
        await Poller.DisposeAsync();
        Manager.Dispose();
        Resolver.Dispose();
        await Actor.DisposeAsync();
        Events.Dispose();
        await Root.DisposeAsync();
    }
}
