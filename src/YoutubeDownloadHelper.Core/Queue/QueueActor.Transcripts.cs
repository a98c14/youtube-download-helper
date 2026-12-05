using Microsoft.EntityFrameworkCore;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Transcripts;

namespace YoutubeDownloadHelper.Core.Queue;

/// <summary>
/// The transcript jobs of <c>Completed</c> items (PLAN.md §5.8). The item's own state never changes for them: only its
/// transcript fields do, and each change is published as an <see cref="ItemUpdatedEvent"/> without a state change.
/// The actor keeps the items whose transcript is queued or running tracked in <see cref="_transcripts"/>, so the
/// scheduler sees them in <see cref="QueueSnapshot.Transcripts"/>. A transcript change does not touch
/// <see cref="Entity.UpdatedAt"/>, the history sort key.
/// </summary>
public sealed partial class QueueActor
{
    private const string GetTranscriptTrigger = "GetTranscript";

    // Completed items with a Queued or Fetching transcript; tracked by Db.
    private readonly List<ItemEntity> _transcripts = [];

    /// <summary>
    /// Queues a transcript job for each of <paramref name="itemIds"/>, which must all be <see cref="ItemState.Completed"/>
    /// (all or nothing). An item that has a transcript gets it again; one whose transcript is being fetched is left
    /// alone. A new request starts the transcript retry count over. Returns the rejection or how many were queued.
    /// </summary>
    public Task<(QueueResult Result, int Queued)> RequestTranscriptsAsync(
        IReadOnlyCollection<long> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        return Send(
            async () =>
            {
                var found = new List<ItemEntity>();
                var loaded = new List<ItemEntity>();
                QueueResult? rejection = null;
                foreach (var id in itemIds.Distinct())
                {
                    var item = FindActive(id) ?? FindTranscript(id);
                    if (item is null && await Db.Items.FindAsync(id) is { } stored)
                    {
                        item = stored;
                        loaded.Add(stored);
                    }

                    if (item is null || item.State is ItemState.Removed or ItemState.Seen)
                    {
                        rejection = QueueResult.NotFound(id);
                        break;
                    }

                    if (item.State != ItemState.Completed)
                    {
                        rejection = QueueResult.InvalidTransition(id, item.State, GetTranscriptTrigger);
                        break;
                    }

                    found.Add(item);
                }

                if (rejection is not null)
                {
                    foreach (var item in loaded)
                    {
                        Db.Entry(item).State = EntityState.Detached;
                    }

                    return (rejection, 0);
                }

                var changes = new Changes();
                var now = time.GetUtcNow();
                foreach (var item in found)
                {
                    if (item.TranscriptState == TranscriptState.Fetching)
                    {
                        continue;
                    }

                    item.TranscriptState = TranscriptState.Queued;
                    item.TranscriptQueuedAt = now;
                    item.TranscriptAttempt = 0;
                    ClearTranscriptError(item);
                    Track(item);
                    Changed(item, changes);
                }

                foreach (var item in loaded.Where(i => !_transcripts.Contains(i)))
                {
                    Db.Entry(item).State = EntityState.Detached;
                }

                await CommitTranscriptsAsync(changes);
                return (QueueResult.Ok, changes.Changed.Count);
            },
            cancellationToken);
    }

    /// <summary>Starts the transcript job of a queued item that waits for nothing. Rejected while the queue is paused.</summary>
    public Task<QueueResult> StartTranscriptAsync(long itemId, CancellationToken cancellationToken = default) =>
        TranscriptAsync(
            itemId,
            item => item.TranscriptState == TranscriptState.Queued && item.TranscriptWait == TranscriptWait.None,
            item => item.TranscriptState = TranscriptState.Fetching,
            rejectWhenPaused: true,
            cancellationToken);

    /// <summary>
    /// The transcript job ended without an error: <see cref="TranscriptState.Ready"/> with <paramref name="path"/>, or
    /// <see cref="TranscriptState.NotAvailable"/>.
    /// </summary>
    public Task<QueueResult> CompleteTranscriptAsync(long itemId, TranscriptState state, string? path, CancellationToken cancellationToken = default)
    {
        if (state is not (TranscriptState.Ready or TranscriptState.NotAvailable))
        {
            throw new ArgumentException($"{state} is not a final transcript state.", nameof(state));
        }

        if (state == TranscriptState.Ready)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
        }

        return TranscriptAsync(
            itemId,
            item => item.TranscriptState == TranscriptState.Fetching,
            item =>
            {
                item.TranscriptState = state;
                item.TranscriptPath = state == TranscriptState.Ready ? path : item.TranscriptPath;
                ClearTranscriptError(item);
            },
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The transcript job failed (PLAN.md §5.2 through <see cref="Errors.RetryDecision.ToJobFailure"/>): a retry, a
    /// login or a yt-dlp update keeps it <see cref="TranscriptState.Queued"/> with the matching
    /// <see cref="TranscriptWait"/>, and <see cref="ItemTrigger.Fail"/> makes it <see cref="TranscriptState.Failed"/>.
    /// A queued job waiting for a tool fix can fail too (its deadline passed).
    /// </summary>
    public Task<QueueResult> FailTranscriptAsync(long itemId, JobFailure failure, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var wait = failure.Trigger switch
        {
            ItemTrigger.WaitForRetry => TranscriptWait.Retry,
            ItemTrigger.WaitForAuth => TranscriptWait.Auth,
            ItemTrigger.WaitForToolFix => TranscriptWait.ToolFix,
            ItemTrigger.Fail => TranscriptWait.None,
            _ => throw new ArgumentException($"{failure.Trigger} is not a failure trigger.", nameof(failure)),
        };

        return TranscriptAsync(
            itemId,
            item => item.TranscriptState == TranscriptState.Fetching
                || (failure.Trigger == ItemTrigger.Fail && item.TranscriptState == TranscriptState.Queued && item.TranscriptWait == TranscriptWait.ToolFix),
            item =>
            {
                item.TranscriptState = failure.Trigger == ItemTrigger.Fail ? TranscriptState.Failed : TranscriptState.Queued;
                item.TranscriptWait = wait;
                item.TranscriptNextAttemptAt = wait is TranscriptWait.Retry or TranscriptWait.ToolFix ? failure.NextAttemptAt : null;
                item.TranscriptErrorCategory = failure.Category.ToString();
                item.TranscriptErrorCode = failure.Error.Code;
                item.TranscriptErrorArgsJson = ErrorArgs.Write(failure.Error.Args);
                item.TranscriptErrorMessage = failure.Error.Message;
                if (failure.Trigger == ItemTrigger.WaitForRetry)
                {
                    item.TranscriptAttempt++;
                }
            },
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Stops a running transcript job without a result (a queue block or an engine stop): back to
    /// <see cref="TranscriptState.Queued"/>, keeping its retry count.
    /// </summary>
    public Task<QueueResult> InterruptTranscriptAsync(long itemId, CancellationToken cancellationToken = default) =>
        TranscriptAsync(
            itemId,
            item => item.TranscriptState == TranscriptState.Fetching,
            item => item.TranscriptState = TranscriptState.Queued,
            cancellationToken: cancellationToken);

    /// <summary>The backoff of a transcript job is over; it runs when a slot is free.</summary>
    public Task<QueueResult> TranscriptRetryDueAsync(long itemId, CancellationToken cancellationToken = default) =>
        TranscriptAsync(
            itemId,
            item => item.TranscriptState == TranscriptState.Queued && item.TranscriptWait == TranscriptWait.Retry,
            item =>
            {
                item.TranscriptWait = TranscriptWait.None;
                item.TranscriptNextAttemptAt = null;
            },
            cancellationToken: cancellationToken);

    private ItemEntity? FindTranscript(long itemId) => _transcripts.Find(i => i.Id == itemId);

    private Task<QueueResult> TranscriptAsync(
        long itemId,
        Func<ItemEntity, bool> allowed,
        Action<ItemEntity> mutate,
        bool rejectWhenPaused = false,
        CancellationToken cancellationToken = default) =>
        Send(
            async () =>
            {
                var item = FindTranscript(itemId);
                if (item is null)
                {
                    return QueueResult.NotFound(itemId);
                }

                if (rejectWhenPaused && _paused)
                {
                    return QueueResult.QueuePaused();
                }

                if (!allowed(item))
                {
                    return QueueResult.InvalidTransition(itemId, item.State, GetTranscriptTrigger);
                }

                var changes = new Changes();
                mutate(item);
                Changed(item, changes);
                await CommitTranscriptsAsync(changes);
                return QueueResult.Ok;
            },
            cancellationToken);

    /// <summary>Saves transcript changes; items whose job is over stop being tracked.</summary>
    private async Task CommitTranscriptsAsync(Changes changes)
    {
        foreach (var item in changes.Changed)
        {
            Db.Entry(item).Property(i => i.UpdatedAt).IsModified = true;
        }

        await CommitAsync(changes);
        foreach (var item in _transcripts.Where(i => !IsPending(i)).ToList())
        {
            _transcripts.Remove(item);
            Db.Entry(item).State = EntityState.Detached;
        }
    }

    /// <summary>The download completed: a transcript asked for with it is queued now (<see cref="CompleteAsync"/>).</summary>
    private void QueueTranscriptOnCompletion(ItemEntity item)
    {
        if (item.TranscriptState != TranscriptState.Queued)
        {
            return;
        }

        item.TranscriptQueuedAt = time.GetUtcNow();
        item.TranscriptAttempt = 0;
        ClearTranscriptError(item);
        Track(item);
    }

    /// <summary>Crash recovery, Pause all: running transcript jobs go back to <see cref="TranscriptState.Queued"/>.</summary>
    private void InterruptTranscripts(Changes changes)
    {
        foreach (var item in _transcripts.Where(i => i.TranscriptState == TranscriptState.Fetching))
        {
            item.TranscriptState = TranscriptState.Queued;
            Db.Entry(item).Property(i => i.UpdatedAt).IsModified = true;
            Changed(item, changes);
        }
    }

    private void ReleaseWaitingTranscripts(ItemTrigger trigger, Changes changes)
    {
        var wait = trigger == ItemTrigger.AuthRestored ? TranscriptWait.Auth : TranscriptWait.ToolFix;
        foreach (var item in _transcripts.Where(i => i.TranscriptState == TranscriptState.Queued && i.TranscriptWait == wait))
        {
            item.TranscriptWait = TranscriptWait.None;
            item.TranscriptNextAttemptAt = null;
            Db.Entry(item).Property(i => i.UpdatedAt).IsModified = true;
            Changed(item, changes);
        }
    }

    /// <summary>The item is removed: its transcript job (if any) is dropped.</summary>
    private void ForgetTranscript(ItemEntity item)
    {
        _transcripts.Remove(item);
        if (IsPending(item))
        {
            item.TranscriptState = TranscriptState.None;
        }

        if (item.TranscriptPath is not null)
        {
            item.TranscriptPath = null;
            if (item.TranscriptState == TranscriptState.Ready)
            {
                item.TranscriptState = TranscriptState.None;
            }
        }
    }

    private async Task LoadTranscriptsAsync(CancellationToken cancellationToken)
    {
        _transcripts.Clear();
        _transcripts.AddRange(await Db.Items
            .Where(i => i.State == ItemState.Completed
                && (i.TranscriptState == TranscriptState.Queued || i.TranscriptState == TranscriptState.Fetching))
            .ToListAsync(cancellationToken));
    }

    private List<QueueItem> TranscriptSnapshot() =>
        [.. _transcripts.OrderBy(i => i.TranscriptQueuedAt ?? i.UpdatedAt).ThenBy(i => i.Id).Select(QueueItem.From)];

    private void Track(ItemEntity item)
    {
        if (!_transcripts.Contains(item))
        {
            _transcripts.Add(item);
        }
    }

    private static void Changed(ItemEntity item, Changes changes)
    {
        if (!changes.Changed.Contains(item) && !changes.Updated.Exists(u => u.Item == item))
        {
            changes.Changed.Add(item);
        }
    }

    private static bool IsPending(ItemEntity item) => item.TranscriptState is TranscriptState.Queued or TranscriptState.Fetching;

    private static void ClearTranscriptError(ItemEntity item)
    {
        item.TranscriptWait = TranscriptWait.None;
        item.TranscriptNextAttemptAt = null;
        item.TranscriptErrorCategory = null;
        item.TranscriptErrorCode = null;
        item.TranscriptErrorArgsJson = null;
        item.TranscriptErrorMessage = null;
    }
}
