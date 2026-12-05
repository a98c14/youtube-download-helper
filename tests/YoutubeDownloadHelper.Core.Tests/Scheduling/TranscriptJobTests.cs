using System.Text;
using Microsoft.EntityFrameworkCore;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Core.Errors;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Transcripts;
using YoutubeDownloadHelper.Core.Tests.Persistence;

namespace YoutubeDownloadHelper.Core.Tests.Scheduling;

/// <summary>
/// The transcript job kind end to end against <c>YoutubeDownloadHelper.FakeYtDlp</c> (PLAN.md §5.8): with a download,
/// for past items, its place in the scheduler, retries, crash recovery and removal.
/// </summary>
public sealed class TranscriptJobTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_download_with_a_transcript_completes_then_writes_the_md_next_to_the_video_and_no_caption_files()
    {
        await using var h = await SchedulerHarness.StartAsync();

        var id = await AddAsync(h, "https://fake.test/success?id=transcript1&captions=auto&title=%C4%B0zmir", transcript: true);
        Assert.Equal(TranscriptState.Queued, (await h.ItemAsync(id)).TranscriptState);

        var item = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);

        var expected = TranscriptFiles.PathFor(item.FilePath!);
        Assert.Equal(expected, item.TranscriptPath);
        Assert.EndsWith("İzmir.transcript.md", expected, StringComparison.Ordinal);
        var markdown = await File.ReadAllTextAsync(expected, Encoding.UTF8, Ct);
        Assert.StartsWith("# İzmir\n", markdown, StringComparison.Ordinal);
        Assert.Contains("- **Captions:** automatic (speech recognition), en", markdown, StringComparison.Ordinal);
        Assert.Contains("[01:19] For over 250 years, America's led and inspired the world", markdown, StringComparison.Ordinal);
        Assert.False(Directory.Exists(h.Root.Paths.WorkDirFor(id)));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(item.FilePath!)!, "*.vtt"));

        // The download itself ran without caption options; the caption job is a run of its own.
        var downloadLog = await File.ReadAllTextAsync(h.Root.Paths.JobLogFor(id, 0), Ct);
        Assert.DoesNotContain("--write-auto-subs", downloadLog, StringComparison.Ordinal);
        var transcriptLog = await File.ReadAllTextAsync(h.Root.Paths.TranscriptLogFor(id, 0), Ct);
        Assert.Contains("--skip-download", transcriptLog, StringComparison.Ordinal);
        Assert.Contains("--write-auto-subs", transcriptLog, StringComparison.Ordinal);

        // Item events: Completed (transcript queued) → Fetching → Ready, the item staying Completed.
        var states = TranscriptStates(h.DrainEvents(), id);
        Assert.Equal([TranscriptState.Queued, TranscriptState.Fetching, TranscriptState.Ready], states.SkipWhile(s => s != TranscriptState.Queued).Distinct());
        Assert.Equal(ItemState.Completed, (await h.ItemAsync(id)).State);
    }

    [Fact]
    public async Task A_video_without_captions_ends_completed_with_the_transcript_not_available()
    {
        await using var h = await SchedulerHarness.StartAsync();

        var id = await AddAsync(h, "https://fake.test/success?id=nocaptions1&captions=none", transcript: true);
        var item = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.NotAvailable);

        Assert.Null(item.TranscriptPath);
        Assert.Null(item.TranscriptErrorCode);
        Assert.Null(item.ErrorCode);
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(item.FilePath!)!, "*.md"));
    }

    [Fact]
    public async Task A_download_without_a_transcript_queues_no_transcript_job()
    {
        await using var h = await SchedulerHarness.StartAsync();

        var id = await AddAsync(h, "https://fake.test/success?id=notranscrip&captions=auto", transcript: false);
        await h.WaitForAsync(id, ItemState.Completed);
        await h.WaitIdleAsync();

        var item = await h.ItemAsync(id);
        Assert.Equal(TranscriptState.None, item.TranscriptState);
        Assert.False(File.Exists(h.Root.Paths.TranscriptLogFor(id, 0)));
    }

    [Fact]
    public async Task A_caption_429_retries_with_backoff_and_the_item_stays_completed()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var mode = Path.Combine(h.Root.Paths.Root, "captions-mode.txt");
        await File.WriteAllTextAsync(mode, "429", Ct);

        var id = await AddAsync(h, $"https://fake.test/success?id=captions429&captionsfile={Uri.EscapeDataString(mode)}", transcript: true);
        var waiting = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptAttempt == 1);

        Assert.Equal(TranscriptState.Queued, waiting.TranscriptState);
        Assert.Equal(TranscriptWait.Retry, waiting.TranscriptWait);
        Assert.Equal(ErrorCodes.RateLimited, waiting.TranscriptErrorCode);
        Assert.Equal(nameof(ErrorCategory.Transient), waiting.TranscriptErrorCategory);
        Assert.Null(waiting.ErrorCode);
        var delay = waiting.TranscriptNextAttemptAt!.Value - h.Time.GetUtcNow();
        Assert.InRange(delay, RetryPolicy.Backoff[0] * 0.79, RetryPolicy.Backoff[0] * 1.21);

        // Before the timer nothing runs; after it the job runs again, and this time the captions come.
        await h.AdvanceAsync(delay - TimeSpan.FromSeconds(1));
        Assert.Equal(TranscriptWait.Retry, (await h.ItemAsync(id)).TranscriptWait);
        await File.WriteAllTextAsync(mode, "auto", Ct);
        await h.AdvanceAsync(TimeSpan.FromSeconds(2));

        var ready = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
        Assert.Null(ready.TranscriptErrorCode);
        Assert.True(File.Exists(ready.TranscriptPath));
    }

    [Fact]
    public async Task Caption_429s_fail_the_transcript_after_the_backoff_but_never_the_item()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var id = await AddAsync(h, "https://fake.test/success?id=always42900&captions=429", transcript: true);

        for (var retry = 0; retry < RetryPolicy.Backoff.Count; retry++)
        {
            var expected = retry + 1;
            var waiting = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptAttempt == expected && i.TranscriptState == TranscriptState.Queued);
            await h.AdvanceAsync(waiting.TranscriptNextAttemptAt!.Value - h.Time.GetUtcNow() + TimeSpan.FromSeconds(1));
        }

        var failed = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Failed);
        Assert.Equal(ErrorCodes.RateLimited, failed.TranscriptErrorCode);
        Assert.Null(failed.ErrorCode);
        Assert.Null(failed.TranscriptPath);
    }

    [Fact]
    public async Task A_past_item_gets_a_transcript_and_again_on_request()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var id = await AddAsync(h, "https://fake.test/success?id=pastitem001&captions=manual", transcript: false);
        var completed = await h.WaitForAsync(id, ItemState.Completed);
        await h.WaitIdleAsync();

        var (result, queued) = await h.Actor.RequestTranscriptsAsync([id], Ct);
        Assert.True(result.Succeeded);
        Assert.Equal(1, queued);
        var ready = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
        Assert.Contains("- **Captions:** manual, en", await File.ReadAllTextAsync(ready.TranscriptPath!, Ct), StringComparison.Ordinal);
        Assert.Equal(completed.UpdatedAt, ready.UpdatedAt);
        Assert.False(ready.Transcript);

        // "Get again" replaces it.
        await File.WriteAllTextAsync(ready.TranscriptPath!, "old", Ct);
        h.DrainEvents();
        Assert.True((await h.Actor.RequestTranscriptsAsync([id], Ct)).Result.Succeeded);
        await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
        await h.WaitIdleAsync();
        Assert.StartsWith("# ", await File.ReadAllTextAsync(ready.TranscriptPath!, Ct), StringComparison.Ordinal);
        Assert.Equal([TranscriptState.Queued, TranscriptState.Fetching, TranscriptState.Ready], TranscriptStates(h.DrainEvents(), id));
    }

    [Fact]
    public async Task Transcripts_are_for_completed_items_only_all_or_nothing()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var completed = await AddAsync(h, "https://fake.test/success?id=completed01&captions=auto", transcript: false);
        await h.WaitForAsync(completed, ItemState.Completed);
        var paused = await h.AddAsync("https://fake.test/success?id=pausedvideo", paused: true);

        var (invalid, queued) = await h.Actor.RequestTranscriptsAsync([completed, paused], Ct);
        Assert.Equal(QueueCodes.InvalidTransition, invalid.Rejection?.Code);
        Assert.Equal(0, queued);
        Assert.Equal("GetTranscript", invalid.Rejection!.Args["trigger"]);

        var (notFound, _) = await h.Actor.RequestTranscriptsAsync([completed, 9999], Ct);
        Assert.Equal(QueueCodes.ItemNotFound, notFound.Rejection?.Code);

        await h.WaitIdleAsync();
        Assert.Equal(TranscriptState.None, (await h.ItemAsync(completed)).TranscriptState);

        Assert.True((await h.Actor.RemoveAsync(paused, cancellationToken: Ct)).Succeeded);
        Assert.Equal(QueueCodes.ItemNotFound, (await h.Actor.RequestTranscriptsAsync([paused], Ct)).Result.Rejection?.Code);
    }

    [Fact]
    public async Task A_transcript_job_waits_for_the_waiting_downloads()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var past = await AddAsync(h, "https://fake.test/success?id=pastvideo01&captions=auto", transcript: false);
        await h.WaitForAsync(past, ItemState.Completed);

        // Both slots busy, one download waiting.
        var first = await h.AddAsync("https://fake.test/hang?id=hang0000001");
        var second = await h.AddAsync("https://fake.test/hang?id=hang0000002");
        await h.WaitForAsync(first, ItemState.Downloading);
        await h.WaitForAsync(second, ItemState.Downloading);
        var waiting = await h.AddAsync("https://fake.test/success?id=waiting0001");
        Assert.True((await h.Actor.RequestTranscriptsAsync([past], Ct)).Result.Succeeded);
        await Task.Delay(300, Ct);
        Assert.Equal(TranscriptState.Queued, (await h.ItemAsync(past)).TranscriptState);
        h.DrainEvents();

        // The freed slot goes to the waiting download first.
        Assert.True((await h.Actor.PauseAsync(first, Ct)).Succeeded);
        await h.WaitForAsync(past, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
        await h.WaitForAsync(waiting, ItemState.Completed);

        var events = h.DrainEvents().OfType<ItemUpdatedEvent>().ToList();
        var downloadStarted = events.FindIndex(e => e.Item.Id == waiting && e.Item.State == ItemState.Resolving);
        var transcriptStarted = events.FindIndex(e => e.Item.Id == past && e.Item.TranscriptState == TranscriptState.Fetching);
        Assert.InRange(downloadStarted, 0, transcriptStarted - 1);
        Assert.Equal(ItemState.Downloading, (await h.ItemAsync(second)).State);
    }

    [Fact]
    public async Task A_transcript_job_interrupted_by_a_crash_is_queued_again_and_runs()
    {
        await using var root = await new TestDataRoot().InitializedAsync();
        long id;
        await using (var first = await SchedulerHarness.StartAsync(root))
        {
            id = await AddAsync(first, "https://fake.test/success?id=crashtrans1&captions=auto", transcript: false);
            await first.WaitForAsync(id, ItemState.Completed);
            await first.WaitIdleAsync();
            await first.CrashAsync();
        }

        // As if the engine died while the caption job ran.
        await using (var db = root.CreateContext())
        {
            await db.Items.Where(i => i.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.TranscriptState, TranscriptState.Fetching), Ct);
        }

        await using var second = await SchedulerHarness.StartAsync(root);
        var item = await second.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
        Assert.True(File.Exists(item.TranscriptPath));
    }

    [Fact]
    public async Task Pause_all_puts_a_running_transcript_job_back_and_resume_runs_it()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var id = await AddAsync(h, "https://fake.test/success?id=pausealltr1&captions=auto", transcript: false);
        await h.WaitForAsync(id, ItemState.Completed);
        await h.WaitIdleAsync();

        await h.Actor.PauseAllAsync(Ct);
        Assert.True((await h.Actor.RequestTranscriptsAsync([id], Ct)).Result.Succeeded);
        await Task.Delay(300, Ct);
        Assert.Equal(TranscriptState.Queued, (await h.ItemAsync(id)).TranscriptState);

        await h.Actor.ResumeAllAsync(Ct);
        await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
    }

    [Fact]
    public async Task Removing_with_delete_files_deletes_the_transcript_too()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var id = await AddAsync(h, "https://fake.test/success?id=deletefile1&captions=auto", transcript: true);
        var item = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);
        Assert.True(File.Exists(item.TranscriptPath));

        Assert.True((await h.Actor.RemoveAsync(id, deleteFiles: true, Ct)).Succeeded);

        Assert.False(File.Exists(item.FilePath));
        Assert.False(File.Exists(item.TranscriptPath));
        var removed = await h.ItemAsync(id);
        Assert.Null(removed.TranscriptPath);
        Assert.Equal(TranscriptState.None, removed.TranscriptState);
    }

    [Fact]
    public async Task The_transcript_goes_to_the_folder_of_a_deleted_video()
    {
        await using var h = await SchedulerHarness.StartAsync();
        var id = await AddAsync(h, "https://fake.test/success?id=filegone001&captions=auto", transcript: false);
        var item = await h.WaitForAsync(id, ItemState.Completed);
        await h.WaitIdleAsync();
        File.Delete(item.FilePath!);
        Directory.Delete(Path.GetDirectoryName(item.FilePath!)!);

        Assert.True((await h.Actor.RequestTranscriptsAsync([id], Ct)).Result.Succeeded);
        var ready = await h.WaitForAsync(id, ItemState.Completed, i => i.TranscriptState == TranscriptState.Ready);

        Assert.Equal(TranscriptFiles.PathFor(item.FilePath!), ready.TranscriptPath);
        Assert.True(File.Exists(ready.TranscriptPath));
    }

    private static async Task<long> AddAsync(SchedulerHarness h, string url, bool transcript) =>
        (await h.Actor.AddAsync(new AddItemRequest(url, "best", Transcript: transcript), Ct)).Id;

    /// <summary>The transcript states the item's events carried, in order, without repeats in a row.</summary>
    private static List<TranscriptState> TranscriptStates(IEnumerable<Events.EngineEvent> events, long id)
    {
        var states = new List<TranscriptState>();
        foreach (var e in events.OfType<ItemUpdatedEvent>().Where(e => e.Item.Id == id && e.Item.State == ItemState.Completed))
        {
            if (states.Count == 0 || states[^1] != e.Item.TranscriptState)
            {
                states.Add(e.Item.TranscriptState);
            }
        }

        return states;
    }
}
