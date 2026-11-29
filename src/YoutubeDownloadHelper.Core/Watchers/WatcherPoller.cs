using Microsoft.Extensions.Logging;
using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Core.Auth;
using YoutubeDownloadHelper.Core.Events;
using YoutubeDownloadHelper.Core.Resolve;
using YoutubeDownloadHelper.Core.Tools;

namespace YoutubeDownloadHelper.Core.Watchers;

/// <summary>For tests and diagnostics: the poller waits, after <paramref name="Polls"/> polls, until <paramref name="WakeAt"/> (null: until woken).</summary>
public sealed record WatcherPollerIdle(long Polls, DateTimeOffset? WakeAt);

/// <summary>
/// Polls the watchers (PLAN.md §5.5) one at a time, when the <see cref="WatcherSchedule"/> says: a flat listing of the
/// newest <see cref="WatcherOptions.ListingEnd"/> entries of each source (<c>/videos</c>, <c>/shorts</c>,
/// <c>/streams</c>, and the members-only uploads playlist when logged in), then the <see cref="WatcherManager"/> applies
/// the result. A source that fails does not fail the others. The members-only source failing for lack of access (an
/// auth error, or the playlist missing, as YouTube shows it to non-members), or not being listed because the user is
/// not logged in, marks the watcher "needs login" and is no error. While yt-dlp is missing, polls wait.
/// </summary>
public sealed partial class WatcherPoller(
    WatcherManager manager,
    WatcherSchedule schedule,
    UrlResolver resolver,
    IAuthStatusProvider auth,
    IAuthVerificationTrigger verification,
    IToolHealth toolHealth,
    EventBus bus,
    WatcherOptions options,
    TimeProvider time,
    ILogger<WatcherPoller> logger) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;
    private Task _events = Task.CompletedTask;
    private EventSubscription? _subscription;
    private WatcherPollerIdle? _idle;
    private long _polls;
    private bool _started;
    private bool _stopped;

    /// <summary>How many polls have finished (applied, or found the watcher gone).</summary>
    public long Polls => Interlocked.Read(ref _polls);

    /// <summary>For tests: while the loop waits with nothing to do before <see cref="WatcherPollerIdle.WakeAt"/>, what it saw.</summary>
    public WatcherPollerIdle? Idle => Volatile.Read(ref _idle);

    /// <summary>Schedules every watcher and starts the loop. Call once, after the queue actor has started.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("The watcher poller is already started.");
        }

        _started = true;
        foreach (var watcher in await manager.ListAsync(cancellationToken))
        {
            schedule.Set(watcher);
        }

        schedule.StartGap();
        _subscription = bus.Subscribe();
        var subscription = _subscription;
        _events = Task.Run(() => ReadEventsAsync(subscription, _stop.Token), CancellationToken.None);
        _loop = Task.Run(() => LoopAsync(_stop.Token), CancellationToken.None);
    }

    /// <summary>Stops the loop; a poll in progress is cancelled (its yt-dlp run killed) and not applied.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (!_started || _stopped)
        {
            return;
        }

        _stopped = true;
        await _stop.CancelAsync();
        await _loop.WaitAsync(cancellationToken).ConfigureAwait(false);
        _subscription?.Dispose();
        await _events.ConfigureAwait(false);
    }

    /// <summary>
    /// Lists every source of <paramref name="watcher"/> (<see cref="WatcherSources.For"/>). Null when yt-dlp is missing,
    /// so nothing can be said about the watcher.
    /// </summary>
    public async Task<WatcherPoll?> ListAsync(Watcher watcher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        var status = auth.GetStatus().Status;
        var loggedIn = status is not (AuthStatus.NotLoggedIn or AuthStatus.Expired);
        var listings = new List<WatcherListing>();
        EngineMessage? error = null;
        var needsLogin = false;
        foreach (var source in WatcherSources.For(watcher))
        {
            var members = source.Tab == WatcherTabs.MembersOnly;
            if (members && !loggedIn)
            {
                needsLogin = true;
                continue;
            }

            var result = await resolver.ListAsync(source.Url, options.ListingEnd, cancellationToken).ConfigureAwait(false);
            if (result.Failure == ResolveFailure.ToolsMissing)
            {
                return null;
            }

            if (result.Listing is { } listing)
            {
                listings.Add(new WatcherListing(source.Tab, listing.Entries));
                continue;
            }

            var sourceError = result.Error ?? WatcherManager.NotChannelOrPlaylist(source.Url);
            if (members && (result.Category == ErrorCategory.Auth || sourceError.Code == ErrorCodes.PlaylistNotFound))
            {
                needsLogin = true;
                if (result.Category == ErrorCategory.Auth)
                {
                    verification.RequestVerification();
                }

                LogMembersNoAccess(logger, watcher.Id, sourceError.Code);
                continue;
            }

            LogSourceFailed(logger, watcher.Id, source.Tab, sourceError.Code);
            error ??= sourceError;
        }

        return new WatcherPoll(listings, error, needsLogin);
    }

    /// <summary>
    /// Polls one watcher now and applies the result. Null when the watcher does not exist (any more) or yt-dlp is missing
    /// (the poll is then postponed by <see cref="WatcherOptions.ToolsMissingRetry"/>).
    /// </summary>
    public async Task<WatcherCheckOutcome?> CheckAsync(long watcherId, CancellationToken cancellationToken = default)
    {
        var watcher = await manager.GetAsync(watcherId, cancellationToken).ConfigureAwait(false);
        if (watcher is null)
        {
            schedule.Remove(watcherId);
            return null;
        }

        var poll = toolHealth.ToolsReady ? await ListAsync(watcher, cancellationToken).ConfigureAwait(false) : null;
        if (poll is null)
        {
            LogToolsMissing(logger, watcherId);
            schedule.Postpone(watcherId, options.ToolsMissingRetry);
            return null;
        }

        return await manager.ApplyPollAsync(watcherId, poll, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            schedule.ConsumeWake();
            var (watcherId, wakeAt) = schedule.Next();
            if (watcherId is { } id)
            {
                try
                {
                    await CheckAsync(id, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogPollFailed(logger, id, ex);
                    schedule.Postpone(id, options.ToolsMissingRetry);
                }

                Interlocked.Increment(ref _polls);
                continue;
            }

            var delay = wakeAt is { } at ? at - time.GetUtcNow() : options.MaxIdleWait;
            if (delay > options.MaxIdleWait)
            {
                delay = options.MaxIdleWait;
            }

            if (delay <= TimeSpan.Zero)
            {
                continue;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            var timer = Task.Delay(delay, time, cts.Token);
            var woken = schedule.WaitForWakeAsync(cts.Token);
            Volatile.Write(ref _idle, new WatcherPollerIdle(Polls, wakeAt is null ? null : time.GetUtcNow() + delay));
            try
            {
                await Task.WhenAny(timer, woken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _idle, null);
                await cts.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Valid cookies again: watchers that could not list their members-only uploads poll again soon.</summary>
    private async Task ReadEventsAsync(EventSubscription subscription, CancellationToken stopping)
    {
        try
        {
            await foreach (var engineEvent in subscription.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
            {
                if (engineEvent is AuthChangedEvent { Auth.Status: AuthStatus.Valid, PreviousStatus: not AuthStatus.Valid })
                {
                    foreach (var watcher in await manager.ListAsync(stopping).ConfigureAwait(false))
                    {
                        if (watcher is { NeedsLogin: true, Include.MembersOnly: true })
                        {
                            schedule.DueNow(watcher.Id);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LogEventsFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Watcher {WatcherId}: yt-dlp is missing; the poll waits")]
    private static partial void LogToolsMissing(ILogger logger, long watcherId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Watcher {WatcherId}: the members-only uploads cannot be listed ({ErrorCode}); needs login")]
    private static partial void LogMembersNoAccess(ILogger logger, long watcherId, string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Watcher {WatcherId}: listing {Tab} failed ({ErrorCode})")]
    private static partial void LogSourceFailed(ILogger logger, long watcherId, WatcherTabs tab, string errorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Watcher {WatcherId}: the poll failed")]
    private static partial void LogPollFailed(ILogger logger, long watcherId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The watcher poller stopped reading events")]
    private static partial void LogEventsFailed(ILogger logger, Exception exception);
}
