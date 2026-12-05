using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Events;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Resolve;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>A watcher to create, as the API validated it.</summary>
public sealed record NewWatcher(
    string Url,
    WatcherIncludes Include,
    string PresetId,
    string? FolderOverride,
    int IntervalMinutes,
    bool Enabled,
    WatcherBackfill Backfill,
    int? BackfillCount,
    bool Transcript = false);

/// <summary>Changes to a watcher; null fields stay. An empty <see cref="FolderOverride"/> clears it.</summary>
public sealed record WatcherChange(
    WatcherIncludes? Include = null,
    string? PresetId = null,
    string? FolderOverride = null,
    int? IntervalMinutes = null,
    bool? Enabled = null,
    bool? Transcript = null);

/// <summary>Why a watcher could not be created.</summary>
public enum WatcherCreateFailure
{
    /// <summary>yt-dlp is missing or not working.</summary>
    ToolsMissing,

    /// <summary>yt-dlp could not resolve the URL; the message is its classified error.</summary>
    ResolveFailed,

    /// <summary>The URL is a video (or nothing yt-dlp lists).</summary>
    NotChannelOrPlaylist,

    /// <summary>A watcher of the same channel or playlist exists; <see cref="WatcherCreateResult.ExistingId"/> is it.</summary>
    AlreadyWatched,
}

/// <summary>The created watcher, or why there is none.</summary>
public sealed record WatcherCreateResult(Watcher? Watcher, WatcherCreateFailure? Failure, EngineMessage? Error, long? ExistingId = null);

/// <summary>What a poll listed (<see cref="WatcherPoller"/>), before it is applied.</summary>
/// <param name="Listings">The sources that listed, in poll order.</param>
/// <param name="Error">The first failure of a source (other than the members-only one's access errors).</param>
/// <param name="NeedsLogin">The members-only uploads were wanted but could not be listed.</param>
public sealed record WatcherPoll(IReadOnlyList<WatcherListing> Listings, EngineMessage? Error, bool NeedsLogin);

/// <summary>An applied poll: the watcher after it, and the items queued.</summary>
public sealed record WatcherCheckOutcome(Watcher Watcher, IReadOnlyList<QueueItem> Queued, int Seen);

/// <summary>
/// The watchers (PLAN.md §5.5): creates, changes and deletes them, and applies their polls. Changes and polls are
/// serialized, so a poll's results never land on a watcher deleted meanwhile. New videos go through the
/// <see cref="QueueActor"/> (<see cref="QueueActor.AddUnlessKnownAsync"/>), which checks them against every item in one
/// step with the adds. Publishes <see cref="WatcherUpdatedEvent"/>, <see cref="WatcherRemovedEvent"/> and
/// <see cref="WatcherCheckedEvent"/>, and keeps the <see cref="WatcherSchedule"/> up to date.
/// </summary>
public sealed partial class WatcherManager(
    IDbContextFactory<StateDbContext> contextFactory,
    QueueActor queue,
    UrlResolver resolver,
    WatcherSchedule schedule,
    EventBus bus,
    TimeProvider time,
    ILogger<WatcherManager> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Every watcher, oldest first.</summary>
    public async Task<IReadOnlyList<Watcher>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await db.Watchers.AsNoTracking().OrderBy(w => w.Id).ToListAsync(cancellationToken);
        return [.. entities.Select(Snapshot)];
    }

    public async Task<Watcher?> GetAsync(long watcherId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Watchers.AsNoTracking().SingleOrDefaultAsync(w => w.Id == watcherId, cancellationToken);
        return entity is null ? null : Snapshot(entity);
    }

    /// <summary>
    /// Resolves the URL (a flat listing of its first entry), refuses a video or a channel/playlist already watched,
    /// stores the watcher and asks for its first poll at once, which records what is there (PLAN.md §5.5).
    /// </summary>
    public async Task<WatcherCreateResult> CreateAsync(NewWatcher request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resolution = await resolver.ListAsync(request.Url, 1, cancellationToken);
        if (resolution.Failure is { } failure)
        {
            return new WatcherCreateResult(
                null, failure == ResolveFailure.ToolsMissing ? WatcherCreateFailure.ToolsMissing : WatcherCreateFailure.ResolveFailed, resolution.Error);
        }

        if (resolution.Listing is not { } listing)
        {
            return new WatcherCreateResult(null, WatcherCreateFailure.NotChannelOrPlaylist, NotChannelOrPlaylist(request.Url));
        }

        // A channel and its tabs list with the channel's id; a playlist with its own.
        var isChannel = listing.Id is not null && string.Equals(listing.Id, listing.ChannelId, StringComparison.Ordinal);
        var entity = new WatcherEntity
        {
            Url = isChannel ? WatcherSources.ChannelUrl(request.Url) : request.Url.Trim(),
            Kind = isChannel ? WatcherKind.Channel : WatcherKind.Playlist,
            ChannelId = listing.ChannelId,
            PlaylistId = isChannel ? null : listing.Id,
            Title = isChannel ? listing.Channel ?? listing.Title : listing.Title ?? listing.Channel,
            PresetId = request.PresetId,
            FolderOverride = request.FolderOverride,
            Transcript = request.Transcript,
            IntervalMinutes = request.IntervalMinutes,
            Enabled = request.Enabled,
            Backfill = request.Backfill,
            BackfillCount = request.Backfill == WatcherBackfill.LastN ? request.BackfillCount : null,
        };
        SetIncludes(entity, request.Include);

        await _gate.WaitAsync(cancellationToken);
        Watcher watcher;
        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var sameSource = isChannel
                ? db.Watchers.Where(w => w.Kind == WatcherKind.Channel && w.ChannelId == entity.ChannelId)
                : db.Watchers.Where(w => w.Kind == WatcherKind.Playlist && w.PlaylistId == entity.PlaylistId);
            var existing = (isChannel ? entity.ChannelId : entity.PlaylistId) is null
                ? null
                : await sameSource.Select(w => (long?)w.Id).FirstOrDefaultAsync(cancellationToken);
            if (existing is { } existingId)
            {
                return new WatcherCreateResult(null, WatcherCreateFailure.AlreadyWatched, AlreadyWatched(existingId), existingId);
            }

            db.Watchers.Add(entity);
            await db.SaveChangesAsync(CancellationToken.None);
            watcher = Watcher.From(entity);
            schedule.Set(watcher);
            schedule.Request(watcher.Id);
            watcher = Snapshot(entity);
            bus.Publish(new WatcherUpdatedEvent(watcher));
        }
        finally
        {
            _gate.Release();
        }

        LogCreated(logger, watcher.Id, watcher.Kind, watcher.Url);
        return new WatcherCreateResult(watcher, null, null);
    }

    /// <summary>
    /// Changes a watcher; null if there is none. A source no longer polled forgets that it was listed, so including it
    /// again later records what is there then instead of queuing it.
    /// </summary>
    public async Task<Watcher?> UpdateAsync(long watcherId, WatcherChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.Watchers.SingleOrDefaultAsync(w => w.Id == watcherId, cancellationToken);
            if (entity is null)
            {
                return null;
            }

            if (change.Include is { } include)
            {
                SetIncludes(entity, include);
            }

            entity.PresetId = change.PresetId ?? entity.PresetId;
            if (change.FolderOverride is { } folder)
            {
                entity.FolderOverride = folder.Length == 0 ? null : folder;
            }

            entity.Transcript = change.Transcript ?? entity.Transcript;
            entity.IntervalMinutes = change.IntervalMinutes ?? entity.IntervalMinutes;
            entity.Enabled = change.Enabled ?? entity.Enabled;
            entity.SeededTabs &= Watcher.From(entity).Tabs;
            if (!entity.IncludeMembersOnly)
            {
                entity.NeedsLogin = false;
            }

            await db.SaveChangesAsync(CancellationToken.None);
            schedule.Set(Watcher.From(entity));
            var watcher = Snapshot(entity);
            bus.Publish(new WatcherUpdatedEvent(watcher));
            return watcher;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes a watcher; its items stay, with no watcher. False if there is none.</summary>
    public async Task<bool> DeleteAsync(long watcherId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!await queue.DeleteWatcherAsync(watcherId, CancellationToken.None))
            {
                return false;
            }

            schedule.Remove(watcherId);
            bus.Publish(new WatcherRemovedEvent(watcherId));
        }
        finally
        {
            _gate.Release();
        }

        LogDeleted(logger, watcherId);
        return true;
    }

    /// <summary>Asks for a poll now ("Check now"); false if there is no such watcher.</summary>
    public async Task<bool> RequestCheckAsync(long watcherId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.Watchers.AnyAsync(w => w.Id == watcherId, cancellationToken))
        {
            return false;
        }

        schedule.Request(watcherId);
        return true;
    }

    /// <summary>
    /// Applies a poll: diffs it against every item (<see cref="WatcherDiff"/>) and adds the new videos (queued with the
    /// watcher's preset and folder, or seen), then stores the watcher's status and reschedules it. Null if the watcher was
    /// deleted meanwhile.
    /// </summary>
    public async Task<WatcherCheckOutcome?> ApplyPollAsync(long watcherId, WatcherPoll poll, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(poll);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await db.Watchers.SingleOrDefaultAsync(w => w.Id == watcherId, cancellationToken);
            if (entity is null)
            {
                schedule.Completed(watcherId, null);
                return null;
            }

            var before = Watcher.From(entity);
            var seen = 0;
            var added = await queue.AddUnlessKnownAsync(
                WatcherDiff.Keys(poll.Listings),
                known =>
                {
                    var diff = WatcherDiff.Compute(poll.Listings, before.SeededTabs, before.Backfill, before.BackfillCount, known);
                    seen = diff.Seen.Count;
                    return [
                        .. diff.Queue.Select(c => Request(before, c, seen: false)),
                        .. diff.Seen.Select(c => Request(before, c, seen: true)),
                    ];
                },
                CancellationToken.None);

            entity.SeededTabs |= poll.Listings.Aggregate(WatcherTabs.None, (tabs, l) => tabs | l.Tab);
            entity.LastCheckedAt = time.GetUtcNow();
            entity.LastErrorCode = poll.Error?.Code;
            entity.LastErrorArgsJson = poll.Error is { } error ? ErrorArgs.Write(error.Args) : null;
            entity.LastErrorMessage = poll.Error?.Message;
            entity.NeedsLogin = poll.NeedsLogin;
            await db.SaveChangesAsync(CancellationToken.None);

            schedule.Completed(watcherId, Watcher.From(entity));
            var watcher = Snapshot(entity);
            List<QueueItem> queued = [.. added.Where(i => i.State != ItemState.Seen)];
            bus.Publish(new WatcherUpdatedEvent(watcher));
            bus.Publish(new WatcherCheckedEvent(watcher, [.. queued.Select(i => i.Id)], poll.Error));
            LogChecked(logger, watcherId, queued.Count, seen, poll.Error?.Code, poll.NeedsLogin);
            return new WatcherCheckOutcome(watcher, queued, seen);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private Watcher Snapshot(WatcherEntity entity) => Watcher.From(entity, schedule.NextCheckAt(entity.Id));

    private static AddItemRequest Request(Watcher watcher, WatcherCandidate candidate, bool seen)
    {
        var e = candidate.Entry;
        return new AddItemRequest(
            e.Url,
            watcher.PresetId,
            watcher.FolderOverride,
            WatcherId: watcher.Id,
            Transcript: watcher.Transcript,
            Metadata: new ItemMetadata(
                candidate.Key.Extractor,
                candidate.Key.VideoId,
                e.Title,
                e.Channel ?? (watcher.Kind == WatcherKind.Channel ? watcher.Title : null),
                e.ChannelId,
                e.UploadDate,
                e.Duration?.TotalSeconds,
                e.Availability,
                e.LiveStatus),
            Seen: seen);
    }

    private static void SetIncludes(WatcherEntity entity, WatcherIncludes include)
    {
        entity.IncludeVideos = include.Videos;
        entity.IncludeShorts = include.Shorts;
        entity.IncludePastStreams = include.PastStreams;
        entity.IncludeMembersOnly = include.MembersOnly;
    }

    internal static EngineMessage NotChannelOrPlaylist(string url) => new(
        WatcherCodes.NotChannelOrPlaylist,
        new Dictionary<string, string>(StringComparer.Ordinal) { ["input"] = url },
        "This is a video. A watcher follows a channel or a playlist.");

    private static EngineMessage AlreadyWatched(long watcherId) => new(
        WatcherCodes.AlreadyWatched,
        new Dictionary<string, string>(StringComparer.Ordinal) { ["watcherId"] = watcherId.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        "This channel or playlist is already watched.");

    [LoggerMessage(Level = LogLevel.Information, Message = "Watcher {WatcherId} created ({Kind}, {Url})")]
    private static partial void LogCreated(ILogger logger, long watcherId, WatcherKind kind, string url);

    [LoggerMessage(Level = LogLevel.Information, Message = "Watcher {WatcherId} deleted")]
    private static partial void LogDeleted(ILogger logger, long watcherId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Watcher {WatcherId} checked: {Queued} queued, {Seen} seen, error {ErrorCode}, needs login {NeedsLogin}")]
    private static partial void LogChecked(ILogger logger, long watcherId, int queued, int seen, string? errorCode, bool needsLogin);
}
