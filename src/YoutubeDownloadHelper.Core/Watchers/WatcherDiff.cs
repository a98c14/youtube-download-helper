using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Resolve;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>What one source listed in a poll: its entries in yt-dlp's order, newest first.</summary>
public sealed record WatcherListing(WatcherTabs Tab, IReadOnlyList<ListingEntry> Entries);

/// <summary>A video a poll found, with the source it was found in and how new it is there (0 is the newest).</summary>
public sealed record WatcherCandidate(VideoKey Key, ListingEntry Entry, WatcherTabs Tab, int Rank);

/// <summary>What a poll does: the videos to queue (oldest first) and the ones to record as seen.</summary>
public sealed record WatcherDiffResult(IReadOnlyList<WatcherCandidate> Queue, IReadOnlyList<WatcherCandidate> Seen)
{
    public static WatcherDiffResult Empty { get; } = new([], []);
}

/// <summary>
/// The watcher diff (PLAN.md §5.5), as pure functions: which of a poll's entries are new, and what happens to them.
/// <list type="bullet">
/// <item>Entries that are no video for the queue are left out (<see cref="IsCandidate"/>): playlists, entries without an
/// id, streams that are live or upcoming (they are picked up once they are over), and on the Live tab anything but a
/// finished stream (<c>was_live</c>).</item>
/// <item>A video is new when no item exists for it (extractor + video id) in any state, removed and seen included, so
/// a video the user removed is not queued again.</item>
/// <item>A new video found in a source that was listed before (seeded) is queued.</item>
/// <item>A source's first listing records its new videos as seen, so the back catalog is not downloaded; except on the
/// watcher's first poll with <see cref="WatcherBackfill.LastN"/>: the N newest videos then are queued (when new), ranked
/// by their place in their source, sources in poll order on a tie.</item>
/// </list>
/// </summary>
public static class WatcherDiff
{
    /// <summary>Whether <paramref name="entry"/> from <paramref name="tab"/> is a video the watcher could queue.</summary>
    public static bool IsCandidate(WatcherTabs tab, ListingEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsPlaylist || string.IsNullOrEmpty(entry.Extractor) || string.IsNullOrEmpty(entry.Id))
        {
            return false;
        }

        if (tab == WatcherTabs.PastStreams)
        {
            return string.Equals(entry.LiveStatus, "was_live", StringComparison.Ordinal);
        }

        return entry.LiveStatus is not ("is_live" or "is_upcoming" or "post_live");
    }

    /// <summary>
    /// The poll's candidates, once each: the first time a video is listed wins (sources in poll order), with the best
    /// rank it has in any source.
    /// </summary>
    public static IReadOnlyList<WatcherCandidate> Candidates(IReadOnlyList<WatcherListing> listings)
    {
        ArgumentNullException.ThrowIfNull(listings);
        var byKey = new Dictionary<VideoKey, WatcherCandidate>();
        var order = new List<VideoKey>();
        foreach (var listing in listings)
        {
            var rank = 0;
            foreach (var entry in listing.Entries)
            {
                if (!IsCandidate(listing.Tab, entry))
                {
                    continue;
                }

                var key = new VideoKey(entry.Extractor!, entry.Id!);
                if (byKey.TryGetValue(key, out var first))
                {
                    byKey[key] = first with { Rank = Math.Min(first.Rank, rank) };
                }
                else
                {
                    byKey[key] = new WatcherCandidate(key, entry, listing.Tab, rank);
                    order.Add(key);
                }

                rank++;
            }
        }

        return [.. order.Select(k => byKey[k])];
    }

    /// <param name="listings">The sources that listed in this poll, in poll order (a failed source is left out).</param>
    /// <param name="seeded">The sources listed before this poll.</param>
    /// <param name="backfill">The watcher's backfill.</param>
    /// <param name="backfillCount">N for <see cref="WatcherBackfill.LastN"/>.</param>
    /// <param name="known">The videos that already have an item (any state).</param>
    public static WatcherDiffResult Compute(
        IReadOnlyList<WatcherListing> listings,
        WatcherTabs seeded,
        WatcherBackfill backfill,
        int? backfillCount,
        IReadOnlySet<VideoKey> known)
    {
        ArgumentNullException.ThrowIfNull(listings);
        ArgumentNullException.ThrowIfNull(known);

        // The sources that list each video: a video in any seeded source is new there, wherever else it shows up.
        var inSeeded = new HashSet<VideoKey>();
        foreach (var listing in listings.Where(l => (seeded & l.Tab) != 0))
        {
            inSeeded.UnionWith(listing.Entries.Where(e => IsCandidate(listing.Tab, e)).Select(e => new VideoKey(e.Extractor!, e.Id!)));
        }

        var candidates = Candidates(listings);
        var queue = new List<WatcherCandidate>();
        var seeding = new List<WatcherCandidate>();
        foreach (var candidate in candidates)
        {
            if (inSeeded.Contains(candidate.Key))
            {
                if (!known.Contains(candidate.Key))
                {
                    queue.Add(candidate);
                }
            }
            else
            {
                seeding.Add(candidate);
            }
        }

        var seen = new List<WatcherCandidate>();
        var backfilled = new HashSet<VideoKey>();
        if (seeded == WatcherTabs.None && backfill == WatcherBackfill.LastN && backfillCount is > 0 and var count)
        {
            // The newest N, known ones included: a video already downloaded counts as one of them.
            var tabOrder = listings.Select(l => l.Tab).ToList();
            backfilled.UnionWith(seeding
                .OrderBy(c => c.Rank)
                .ThenBy(c => tabOrder.IndexOf(c.Tab))
                .Take(count)
                .Select(c => c.Key));
        }

        foreach (var candidate in seeding.Where(c => !known.Contains(c.Key)))
        {
            (backfilled.Contains(candidate.Key) ? queue : seen).Add(candidate);
        }

        // Oldest first, so the queue follows upload order.
        var listingOrder = listings.Select(l => l.Tab).ToList();
        queue = [.. queue.OrderByDescending(c => c.Rank).ThenBy(c => listingOrder.IndexOf(c.Tab))];
        return new WatcherDiffResult(queue, seen);
    }

    /// <summary>The videos whose items <see cref="Compute"/> needs to know about.</summary>
    public static IReadOnlyCollection<VideoKey> Keys(IReadOnlyList<WatcherListing> listings) =>
        [.. Candidates(listings).Select(c => c.Key)];
}
