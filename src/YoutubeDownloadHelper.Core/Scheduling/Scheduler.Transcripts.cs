using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Core.Auth;
using YoutubeDownloadHelper.Core.Errors;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Runner;
using YoutubeDownloadHelper.Core.Transcripts;

namespace YoutubeDownloadHelper.Core.Scheduling;

/// <summary>
/// Transcript jobs (PLAN.md §5.8): the <c>Transcript</c> job kind for <c>Completed</c> items. They share the slots,
/// the queue blocks and the YouTube start spacing with downloads, start only when no download is waiting (oldest
/// request first), and go through the same error classification and retry policy with a retry count of their own.
/// A job resolves the video (metadata and track choice), runs the caption-only command, writes the <c>.md</c> next to
/// the item's file and deletes the caption file. The item's own state stays <c>Completed</c>.
/// </summary>
public sealed partial class Scheduler
{
    /// <summary>A <c>WARNING:</c> yt-dlp prints under <c>-i</c> when the caption request fails (spike #114).</summary>
    private const string CaptionWarning = "Unable to download video subtitles";

    /// <summary>Retry timers and tool-fix deadlines of queued transcript jobs.</summary>
    private async Task TranscriptTimersAsync(QueueSnapshot snapshot, DateTimeOffset now, Action<DateTimeOffset> later)
    {
        foreach (var item in snapshot.Transcripts)
        {
            if (item.TranscriptState != TranscriptState.Queued
                || item.TranscriptWait is not (TranscriptWait.Retry or TranscriptWait.ToolFix)
                || item.TranscriptNextAttemptAt is not { } due)
            {
                continue;
            }

            if (due > now)
            {
                later(due);
            }
            else if (item.TranscriptWait == TranscriptWait.Retry)
            {
                await queue.TranscriptRetryDueAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                var failure = new JobFailure(
                    ItemTrigger.Fail,
                    item.TranscriptErrorCategory ?? ErrorCategory.ToolBroken,
                    item.TranscriptError ?? Messages.ToolFixTimedOut);
                await queue.FailTranscriptAsync(item.Id, failure, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Starts transcript jobs in free slots, once no download waits (called after the downloads started).</summary>
    private async Task StartTranscriptsAsync(QueueSnapshot snapshot, EngineSettings settings, DateTimeOffset now, Action<DateTimeOffset> later)
    {
        lock (_lock)
        {
            // A queued download that did not get a slot in this pass goes first.
            if (snapshot.Items.Any(i => i.State == ItemState.Queued && !_jobs.ContainsKey(i.Id)))
            {
                return;
            }
        }

        foreach (var item in snapshot.Transcripts)
        {
            if (item.TranscriptState != TranscriptState.Queued || item.TranscriptWait != TranscriptWait.None)
            {
                continue;
            }

            lock (_lock)
            {
                if (_jobs.Count >= Math.Max(1, settings.Concurrency))
                {
                    break;
                }

                if (_jobs.ContainsKey(item.Id))
                {
                    continue;
                }
            }

            var youTube = YouTubeUrls.IsYouTube(item.Url, item.Extractor);
            if (youTube && _nextYouTubeStart is { } notBefore && now < notBefore)
            {
                later(notBefore);
                break;
            }

            if (!await TryStartTranscriptAsync(item, settings).ConfigureAwait(false))
            {
                continue;
            }

            if (youTube)
            {
                _nextYouTubeStart = now + YouTubeStartDelay();
            }
        }
    }

    private async Task<bool> TryStartTranscriptAsync(QueueItem item, EngineSettings settings)
    {
        var job = new Job(item, bus.LastSequence, isTranscript: true);
        lock (_lock)
        {
            _jobs[item.Id] = job;
        }

        QueueResult result;
        try
        {
            result = await queue.StartTranscriptAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            Forget(job);
            throw;
        }

        if (!result.Succeeded)
        {
            Forget(job);
            return false;
        }

        LogTranscriptStarted(logger, item.Id, item.TranscriptAttempt);
        job.Task = Task.Run(() => RunTranscriptJobAsync(job, settings), CancellationToken.None);
        return true;
    }

    private async Task RunTranscriptJobAsync(Job job, EngineSettings settings)
    {
        var item = job.Item;
        var token = job.Token;
        var workDir = paths.WorkDirFor(item.Id);
        var outcome = JobOutcome.Stopped;
        try
        {
            job.CookiesFile = await seams.Cookies.BeforeJobAsync(item, workDir, token).ConfigureAwait(false);
            outcome = await RunTranscriptStepsAsync(job, settings).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            await OnStoppedAsync(job).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogJobFailed(logger, item.Id, ex);

            // Unlike a download, the item would not show it: the transcript fails, and "Get transcript" tries again.
            try
            {
                var failure = new JobFailure(ItemTrigger.Fail, ErrorCategory.Unknown, new EngineMessage(ErrorCodes.Unknown, ex.Message));
                await queue.FailTranscriptAsync(item.Id, failure, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception inner)
            {
                LogJobFailed(logger, item.Id, inner);
            }
        }
        finally
        {
            await ReleaseCookiesAsync(job, outcome).ConfigureAwait(false);

            // The item is Completed: nothing in its work folder is worth keeping (the caption file, the cookies).
            TryDeleteDirectory(workDir);
            Forget(job);
            Wake();
        }
    }

    /// <summary>Resolve → track choice → caption run → <c>.md</c> next to the video.</summary>
    private async Task<JobOutcome> RunTranscriptStepsAsync(Job job, EngineSettings settings)
    {
        var item = job.Item;
        var log = paths.TranscriptLogFor(item.Id, item.TranscriptAttempt);
        var runOptions = new YtDlpRunOptions { LogFile = log };

        YtDlpJsonResult resolve;
        try
        {
            resolve = await runner.RunJsonAsync(builder.Resolve(item.Url, job.CookiesFile), runOptions, job.Token).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            return await OnFailedAsync(job, CannotStart(ex), output: null, sizeEstimate: null, settings).ConfigureAwait(false);
        }

        if (resolve.Run.Cancelled)
        {
            await OnStoppedAsync(job).ConfigureAwait(false);
            return JobOutcome.Stopped;
        }

        if (!resolve.Run.Succeeded)
        {
            return await OnRunFailedAsync(job, resolve.Run, sizeEstimate: null, settings).ConfigureAwait(false);
        }

        var info = TranscriptInfo.Parse(resolve.Json);
        if (info is null || CaptionSelector.Select(info.Captions) is not { } track)
        {
            return await TranscriptDoneAsync(job, TranscriptState.NotAvailable, path: null).ConfigureAwait(false);
        }

        YtDlpRunResult run;
        try
        {
            run = await runner.RunAsync(builder.Captions(item.Id, item.Url, track, job.CookiesFile), runOptions, job.Token)
                .ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            return await OnFailedAsync(job, CannotStart(ex), output: null, sizeEstimate: null, settings).ConfigureAwait(false);
        }

        if (run.Cancelled)
        {
            await OnStoppedAsync(job).ConfigureAwait(false);
            return JobOutcome.Stopped;
        }

        if (!run.Succeeded)
        {
            return await OnRunFailedAsync(job, run, sizeEstimate: null, settings).ConfigureAwait(false);
        }

        var captionPath = TranscriptFiles.CaptionPath(paths.WorkDirFor(item.Id), track.Key);
        if (!File.Exists(captionPath))
        {
            // Under -i a failed caption request is only a warning (exit 0). Without one, yt-dlp had no such track after all.
            var warning = run.ErrorLines.LastOrDefault(l =>
                l.StartsWith("WARNING:", StringComparison.Ordinal) && l.Contains(CaptionWarning, StringComparison.Ordinal));
            if (warning is null)
            {
                return await TranscriptDoneAsync(job, TranscriptState.NotAvailable, path: null).ConfigureAwait(false);
            }

            var error = classifier.Classify(1, ["ERROR:" + warning["WARNING:".Length..]]);
            return await OnFailedAsync(job, error, Output(run), sizeEstimate: null, settings).ConfigureAwait(false);
        }

        if (item.FilePath is not { Length: > 0 } videoPath)
        {
            var noFile = new EngineMessage(
                TranscriptCodes.NoFile,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["itemId"] = item.Id.ToString(CultureInfo.InvariantCulture) },
                "The item has no downloaded file to put the transcript next to.");
            return await OnFailedAsync(job, new ErrorClassification(ErrorCategory.Unavailable, noFile), Output(run), null, settings)
                .ConfigureAwait(false);
        }

        var path = TranscriptFiles.PathFor(videoPath);
        try
        {
            var vtt = await File.ReadAllTextAsync(captionPath, Encoding.UTF8, CancellationToken.None).ConfigureAwait(false);
            var markdown = TranscriptMarkdown.Write(info, track, TranscriptLines.From(VttParser.Parse(vtt)));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, markdown, TranscriptFiles.Encoding, CancellationToken.None).ConfigureAwait(false);
            File.Delete(captionPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var writeFailed = new EngineMessage(
                TranscriptCodes.WriteFailed,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["path"] = path, ["reason"] = ex.Message },
                $"The transcript could not be written to {path}: {ex.Message}");
            return await OnFailedAsync(job, new ErrorClassification(ErrorCategory.LocalIo, writeFailed), Output(run), null, settings)
                .ConfigureAwait(false);
        }

        NoteSuccess();
        return await TranscriptDoneAsync(job, TranscriptState.Ready, path).ConfigureAwait(false);
    }

    private async Task<JobOutcome> TranscriptDoneAsync(Job job, TranscriptState state, string? path)
    {
        var outcome = new JobOutcome(true, false, null);
        await ReleaseCookiesAsync(job, outcome).ConfigureAwait(false);
        await queue.CompleteTranscriptAsync(job.Item.Id, state, path, CancellationToken.None).ConfigureAwait(false);
        LogTranscriptDone(logger, job.Item.Id, state);
        return outcome;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Started a transcript job for item {ItemId} (retry {Attempt})")]
    private static partial void LogTranscriptStarted(ILogger logger, long itemId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "The transcript of item {ItemId} is {State}")]
    private static partial void LogTranscriptDone(ILogger logger, long itemId, TranscriptState state);
}
