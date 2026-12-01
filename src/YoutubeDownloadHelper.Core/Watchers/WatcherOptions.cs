using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>The watchers' timings (PLAN.md §5.5). The defaults are the product's; tests shorten or pin them.</summary>
public sealed record WatcherOptions
{
    /// <summary>How many of the newest entries each source lists (<c>--playlist-end</c>).</summary>
    public int ListingEnd { get; init; } = WatcherLimits.ListingEnd;

    /// <summary>The shortest random pause between two polls (of any watchers), so they are staggered.</summary>
    public TimeSpan MinPollGap { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The longest random pause between two polls.</summary>
    public TimeSpan MaxPollGap { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Each watcher's next poll is its interval later, plus up to this fraction of it at random, so watchers created
    /// together drift apart.
    /// </summary>
    public double IntervalJitter { get; init; } = 0.1;

    /// <summary>When a poll could not run because yt-dlp is missing, how long until it is tried again.</summary>
    public TimeSpan ToolsMissingRetry { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The longest the poller waits before it looks at the schedule again, with nothing else to wake it.</summary>
    public TimeSpan MaxIdleWait { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Picks the gaps and the jitter. <see cref="System.Random.Shared"/> unless a test pins it.</summary>
    public Random Random { get; init; } = Random.Shared;
}
