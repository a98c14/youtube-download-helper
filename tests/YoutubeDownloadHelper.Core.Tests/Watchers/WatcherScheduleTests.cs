using Microsoft.Extensions.Time.Testing;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Watchers;

namespace YoutubeDownloadHelper.Core.Tests.Watchers;

/// <summary>Staggered polls with jitter (PLAN.md §5.5), on a fake clock.</summary>
public sealed class WatcherScheduleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(T0);

    [Fact]
    public void A_watcher_that_never_polled_is_due_now_and_one_that_did_its_interval_later()
    {
        var schedule = Schedule();
        schedule.Set(W(1));
        schedule.Set(W(2, lastChecked: T0 - TimeSpan.FromMinutes(20)));

        Assert.Equal(T0, schedule.NextCheckAt(1));
        Assert.Equal(T0 + TimeSpan.FromMinutes(40), schedule.NextCheckAt(2));
        Assert.Equal((1L, (DateTimeOffset?)null), schedule.Next());
    }

    [Fact]
    public void Watchers_due_together_are_staggered_by_the_gap()
    {
        var schedule = Schedule(gap: TimeSpan.FromSeconds(30));
        schedule.Set(W(1));
        schedule.Set(W(2));

        Assert.Equal(1L, schedule.Next().WatcherId);
        schedule.Completed(1, W(1, lastChecked: T0));

        Assert.Equal((null, T0 + TimeSpan.FromSeconds(30)), schedule.Next());
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(2L, schedule.Next().WatcherId);
    }

    [Fact]
    public void The_first_poll_after_a_start_waits_for_a_gap()
    {
        var schedule = Schedule(gap: TimeSpan.FromSeconds(45));
        schedule.Set(W(1));
        schedule.StartGap();

        Assert.Equal((null, T0 + TimeSpan.FromSeconds(45)), schedule.Next());
    }

    [Fact]
    public void Check_now_skips_the_gap_and_runs_first()
    {
        var schedule = Schedule(gap: TimeSpan.FromMinutes(1));
        schedule.Set(W(1));
        schedule.Set(W(2, enabled: false));
        schedule.StartGap();

        schedule.Request(2);

        Assert.Equal(2L, schedule.Next().WatcherId);
        Assert.Equal(T0, schedule.NextCheckAt(2));
        schedule.Completed(2, W(2, enabled: false));
        Assert.Null(schedule.NextCheckAt(2));
    }

    [Fact]
    public void After_a_poll_the_watcher_is_due_its_interval_plus_jitter_later()
    {
        // Jitter: 10% of the interval at most; NextDouble is always 0.5 here, so 3 minutes.
        var schedule = new WatcherSchedule(
            new WatcherOptions { MinPollGap = TimeSpan.Zero, MaxPollGap = TimeSpan.Zero, IntervalJitter = 0.1, Random = new HalfRandom() },
            _time);
        schedule.Set(W(1));

        schedule.Completed(1, W(1, lastChecked: T0));

        Assert.Equal(T0 + TimeSpan.FromMinutes(63), schedule.NextCheckAt(1));
    }

    [Fact]
    public void A_disabled_or_removed_watcher_is_not_scheduled()
    {
        var schedule = Schedule();
        schedule.Set(W(1));
        schedule.Set(W(1, enabled: false));
        schedule.Set(W(2));
        schedule.Remove(2);

        Assert.Null(schedule.NextCheckAt(1));
        Assert.Null(schedule.NextCheckAt(2));
        Assert.Equal((null, null), schedule.Next());
    }

    [Fact]
    public void A_postponed_poll_is_tried_again_later()
    {
        var schedule = Schedule();
        schedule.Set(W(1));
        schedule.Request(1);

        schedule.Postpone(1, TimeSpan.FromMinutes(1));

        Assert.Equal((null, T0 + TimeSpan.FromMinutes(1)), schedule.Next());
    }

    [Fact]
    public void Due_now_moves_an_enabled_watcher_up()
    {
        var schedule = Schedule();
        schedule.Set(W(1, lastChecked: T0));

        schedule.DueNow(1);

        Assert.Equal(1L, schedule.Next().WatcherId);
    }

    private WatcherSchedule Schedule(TimeSpan? gap = null) =>
        new(new WatcherOptions { MinPollGap = gap ?? TimeSpan.Zero, MaxPollGap = gap ?? TimeSpan.Zero, IntervalJitter = 0 }, _time);

    private static Watcher W(long id, DateTimeOffset? lastChecked = null, bool enabled = true) => new()
    {
        Id = id,
        Url = "https://fake.test/channel",
        Kind = WatcherKind.Channel,
        Include = new WatcherIncludes(),
        PresetId = "best",
        IntervalMinutes = 60,
        Enabled = enabled,
        Backfill = WatcherBackfill.None,
        LastCheckedAt = lastChecked,
    };

    private sealed class HalfRandom : Random
    {
        public override double NextDouble() => 0.5;
    }
}
