using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Resolve;
using YoutubeDownloadHelper.Core.Watchers;
using static YoutubeDownloadHelper.Core.Watchers.WatcherTabs;

namespace YoutubeDownloadHelper.Core.Tests.Watchers;

/// <summary>The watcher diff and backfill (PLAN.md §5.5), as pure functions.</summary>
public sealed class WatcherDiffTests
{
    private static readonly IReadOnlySet<VideoKey> NoneKnown = new HashSet<VideoKey>();

    [Fact]
    public void A_seeded_source_queues_only_unknown_videos_oldest_first()
    {
        var diff = WatcherDiff.Compute([L(Videos, "v5", "v4", "v3", "v2", "v1")], Videos, WatcherBackfill.None, null, Known("v3", "v2", "v1"));

        Assert.Equal(["v4", "v5"], Ids(diff.Queue));
        Assert.Empty(diff.Seen);
    }

    [Fact]
    public void A_removed_or_seen_video_counts_as_known_and_is_not_queued_again()
    {
        // "Known" is every item in any state (ItemQueries.GetKnownVideoIdsAsync): Removed and Seen included.
        var diff = WatcherDiff.Compute([L(Videos, "removed", "seen", "new")], Videos, WatcherBackfill.None, null, Known("removed", "seen"));

        Assert.Equal(["new"], Ids(diff.Queue));
    }

    [Fact]
    public void A_first_listing_records_the_back_catalog_as_seen()
    {
        var diff = WatcherDiff.Compute([L(Videos, "v3", "v2", "v1")], None, WatcherBackfill.None, null, Known("v2"));

        Assert.Empty(diff.Queue);
        Assert.Equal(["v3", "v1"], Ids(diff.Seen));
    }

    [Fact]
    public void Backfill_LastN_queues_the_newest_N_on_the_first_poll()
    {
        var diff = WatcherDiff.Compute([L(Videos, "v5", "v4", "v3", "v2", "v1")], None, WatcherBackfill.LastN, 2, NoneKnown);

        Assert.Equal(["v4", "v5"], Ids(diff.Queue));
        Assert.Equal(["v3", "v2", "v1"], Ids(diff.Seen));
    }

    [Fact]
    public void Backfill_counts_a_known_video_among_the_newest_N_but_does_not_queue_it_again()
    {
        var diff = WatcherDiff.Compute([L(Videos, "v3", "v2", "v1")], None, WatcherBackfill.LastN, 2, Known("v3"));

        Assert.Equal(["v2"], Ids(diff.Queue));
        Assert.Equal(["v1"], Ids(diff.Seen));
    }

    [Fact]
    public void Backfill_ranks_across_sources_by_their_place_then_the_poll_order()
    {
        var diff = WatcherDiff.Compute(
            [L(Videos, "v2", "v1"), L(Shorts, "s2", "s1"), L(MembersOnly, "m1")],
            None,
            WatcherBackfill.LastN,
            4,
            NoneKnown);

        // Rank 0: v2, s2, m1; rank 1: v1 (then s1). Queued oldest first.
        Assert.Equal(["v1", "v2", "s2", "m1"], Ids(diff.Queue));
        Assert.Equal(["s1"], Ids(diff.Seen));
    }

    [Fact]
    public void Backfill_applies_only_to_the_watchers_first_poll()
    {
        // Videos was listed before; Shorts is new (included later, or it failed at the first poll): no backfill.
        var diff = WatcherDiff.Compute([L(Videos, "v2", "v1"), L(Shorts, "s2", "s1")], Videos, WatcherBackfill.LastN, 5, Known("v1"));

        Assert.Equal(["v2"], Ids(diff.Queue));
        Assert.Equal(["s2", "s1"], Ids(diff.Seen));
    }

    [Fact]
    public void Backfill_None_with_a_count_queues_nothing()
    {
        var diff = WatcherDiff.Compute([L(Videos, "v1")], None, WatcherBackfill.None, 3, NoneKnown);

        Assert.Empty(diff.Queue);
        Assert.Equal(["v1"], Ids(diff.Seen));
    }

    [Fact]
    public void A_video_in_a_seeded_source_is_new_even_when_a_new_source_lists_it_too()
    {
        // A members-only upload shows in Videos (seeded) and in the members playlist (just included).
        var diff = WatcherDiff.Compute([L(Videos, "m2", "v1"), L(MembersOnly, "m2", "m1")], Videos, WatcherBackfill.None, null, Known("v1"));

        Assert.Equal(["m2"], Ids(diff.Queue));
        Assert.Equal(["m1"], Ids(diff.Seen));
    }

    [Fact]
    public void A_video_listed_twice_is_one_candidate_with_its_best_rank()
    {
        var candidates = WatcherDiff.Candidates([L(Videos, "a", "b", "c"), L(MembersOnly, "c")]);

        Assert.Equal(["a", "b", "c"], candidates.Select(c => c.Key.VideoId));
        var c = candidates.Single(x => x.Key.VideoId == "c");
        Assert.Equal((Videos, 0), (c.Tab, c.Rank));
    }

    [Fact]
    public void Live_and_upcoming_streams_wait_until_they_are_over()
    {
        var diff = WatcherDiff.Compute(
            [L(Videos, E("live", "is_live"), E("upcoming", "is_upcoming"), E("processing", "post_live"), E("premiered", "was_live"), E("plain", "not_live"), E("unknown"))],
            Videos,
            WatcherBackfill.None,
            null,
            NoneKnown);

        // Not recorded either: they are picked up by a later poll once they are over.
        Assert.Equal(["unknown", "plain", "premiered"], Ids(diff.Queue));
        Assert.Empty(diff.Seen);
    }

    [Fact]
    public void The_live_tab_keeps_only_finished_streams()
    {
        var listing = L(PastStreams, E("done", "was_live"), E("live", "is_live"), E("upcoming", "is_upcoming"), E("unknown"));

        Assert.Equal(["done"], WatcherDiff.Candidates([listing]).Select(c => c.Key.VideoId));
    }

    [Fact]
    public void Playlists_and_entries_without_an_id_or_extractor_are_no_candidates()
    {
        var listing = L(
            Videos,
            E("tab", playlist: true),
            new ListingEntry(false, "https://fake.test/x", "youtube", null, null, null, null, null, null, null, null),
            E("noextractor", extractor: null),
            E("ok"));

        Assert.Equal(["ok"], WatcherDiff.Candidates([listing]).Select(c => c.Key.VideoId));
    }

    [Fact]
    public void Keys_are_extractor_and_video_id()
    {
        var keys = WatcherDiff.Keys([L(Videos, E("a"), E("a", extractor: "vimeo"))]);

        Assert.Equal([new VideoKey("youtube", "a"), new VideoKey("vimeo", "a")], keys);
    }

    [Fact]
    public void Nothing_listed_changes_nothing()
    {
        var diff = WatcherDiff.Compute([], None, WatcherBackfill.LastN, 5, NoneKnown);

        Assert.Empty(diff.Queue);
        Assert.Empty(diff.Seen);
    }

    private static ListingEntry E(string id, string? liveStatus = null, bool playlist = false, string? extractor = "youtube") =>
        new(playlist, "https://fake.test/success?id=" + id, extractor, id, "Title " + id, "Kanal İı", "UC1", null, null, null, liveStatus);

    private static WatcherListing L(WatcherTabs tab, params string[] ids) => new(tab, [.. ids.Select(id => E(id))]);

    private static WatcherListing L(WatcherTabs tab, params ListingEntry[] entries) => new(tab, entries);

    private static HashSet<VideoKey> Known(params string[] ids) => [.. ids.Select(id => new VideoKey("youtube", id))];

    private static IEnumerable<string> Ids(IEnumerable<WatcherCandidate> candidates) => candidates.Select(c => c.Key.VideoId);
}
