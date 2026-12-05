using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Core.Watchers;

namespace YoutubeDownloadHelper.Core.Tests.Watchers;

/// <summary>Watcher polls end to end (PLAN.md §5.5): FakeYtDlp channel listings, the queue actor and the database.</summary>
public sealed class WatcherPollerTests
{
    private const string FakeChannelId = "UCfakechannel000000000aa";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_watcher_records_the_videos_already_there_as_seen()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);

        var watcher = await h.CreateAsync(h.ChannelUrl.Replace("/channel?", "/channel/videos?", StringComparison.Ordinal));
        h.DrainEvents();
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(WatcherKind.Channel, watcher.Kind);
        Assert.Equal(FakeChannelId, watcher.ChannelId);
        Assert.Equal("Fake Channel", watcher.Title);
        Assert.Equal(h.ChannelUrl, watcher.Url);
        Assert.NotNull(outcome);
        Assert.Empty(outcome.Queued);
        Assert.Equal(5, outcome.Seen);

        var items = await h.ItemsAsync();
        Assert.Equal(5, items.Count);
        Assert.All(items, i =>
        {
            Assert.Equal(ItemState.Seen, i.State);
            Assert.Equal(watcher.Id, i.WatcherId);
            Assert.Equal(0, i.Position);
            Assert.Equal("youtube", i.Extractor);
        });
        Assert.Equal(["fkv00000005", "fkv00000004", "fkv00000003", "fkv00000002", "fkv00000001"], items.Select(i => i.VideoId));

        // Seen markers are not in the queue: no item events, only the watcher's.
        var events = h.DrainEvents();
        Assert.DoesNotContain(events, e => e is ItemAddedEvent or ItemUpdatedEvent);
        var checkedEvent = Assert.Single(events.OfType<WatcherCheckedEvent>());
        Assert.Empty(checkedEvent.NewItemIds);
        Assert.Equal(WatcherTabs.Videos, checkedEvent.Watcher.SeededTabs);
        Assert.NotNull(checkedEvent.Watcher.LastCheckedAt);
        Assert.Single(events.OfType<WatcherUpdatedEvent>());

        var snapshot = await h.Actor.GetSnapshotAsync(Ct);
        Assert.Empty(snapshot.Items);
    }

    [Fact]
    public async Task New_uploads_are_queued_oldest_first_with_the_watchers_preset_and_folder()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync(presetId: "720p", folder: "Kanal İı");
        await h.Poller.CheckAsync(watcher.Id, Ct);
        h.DrainEvents();

        h.SetUploads(7);
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.NotNull(outcome);
        Assert.Equal(["fkv00000006", "fkv00000007"], outcome.Queued.Select(i => i.VideoId));
        Assert.All(outcome.Queued, i =>
        {
            Assert.Equal(ItemState.Queued, i.State);
            Assert.Equal("720p", i.PresetId);
            Assert.Equal("Kanal İı", i.Folder);
            Assert.Equal(watcher.Id, i.WatcherId);
            Assert.Equal("https://fake.test/success?id=" + i.VideoId, i.Url);
            Assert.Equal("Fake Channel", i.Channel);
        });
        Assert.Equal(["Fake entry 6", "Fake entry 7"], outcome.Queued.Select(i => i.Title));
        Assert.Equal([1L, 2L], outcome.Queued.Select(i => i.Position));

        var events = h.DrainEvents();
        Assert.Equal(outcome.Queued.Select(i => i.Id), events.OfType<ItemAddedEvent>().Select(e => e.Item.Id));
        var checkedEvent = Assert.Single(events.OfType<WatcherCheckedEvent>());
        Assert.Equal(outcome.Queued.Select(i => i.Id), checkedEvent.NewItemIds);
        Assert.True(events.IndexOf(checkedEvent) > events.FindLastIndex(e => e is ItemAddedEvent));

        // Nothing new: nothing queued.
        Assert.Empty((await h.Poller.CheckAsync(watcher.Id, Ct))!.Queued);
    }

    [Fact]
    public async Task The_watchers_transcript_flag_is_stored_editable_and_applied_to_the_items_it_queues()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync(transcript: true);
        Assert.True(watcher.Transcript);
        await h.Poller.CheckAsync(watcher.Id, Ct);

        h.SetUploads(6);
        var queued = Assert.Single((await h.Poller.CheckAsync(watcher.Id, Ct))!.Queued);
        Assert.True(queued.Transcript);
        Assert.Equal(TranscriptState.Queued, queued.TranscriptState);

        var changed = await h.Manager.UpdateAsync(watcher.Id, new WatcherChange(Transcript: false), Ct);
        Assert.False(changed!.Transcript);
        h.SetUploads(7);
        queued = Assert.Single((await h.Poller.CheckAsync(watcher.Id, Ct))!.Queued);
        Assert.False(queued.Transcript);
        Assert.Equal(TranscriptState.None, queued.TranscriptState);

        // Other changes leave it alone.
        await h.Manager.UpdateAsync(watcher.Id, new WatcherChange(Transcript: true), Ct);
        Assert.True((await h.Manager.UpdateAsync(watcher.Id, new WatcherChange(IntervalMinutes: 120), Ct))!.Transcript);
    }

    [Fact]
    public async Task Backfill_LastN_queues_the_newest_N_videos_already_there()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync(backfill: WatcherBackfill.LastN, backfillCount: 2);

        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(["fkv00000004", "fkv00000005"], outcome!.Queued.Select(i => i.VideoId));
        Assert.Equal(3, outcome.Seen);

        // The backfill is a one-off: later polls queue only what is new.
        h.SetUploads(6);
        Assert.Equal(["fkv00000006"], (await h.Poller.CheckAsync(watcher.Id, Ct))!.Queued.Select(i => i.VideoId));
    }

    [Fact]
    public async Task A_video_the_user_removed_or_already_has_is_not_queued_again()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var mine = await h.Actor.AddAsync(
            new AddItemRequest("https://fake.test/success?id=fkv00000005", "best", Metadata: new ItemMetadata("youtube", "fkv00000005")),
            Ct);
        h.SetUploads(4);
        var watcher = await h.CreateAsync();
        await h.Poller.CheckAsync(watcher.Id, Ct);

        h.SetUploads(6);
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);
        Assert.Equal(["fkv00000006"], outcome!.Queued.Select(i => i.VideoId));
        Assert.True((await h.Actor.RemoveAsync(outcome.Queued[0].Id, cancellationToken: Ct)).Succeeded);

        h.SetUploads(7);
        outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(["fkv00000007"], outcome!.Queued.Select(i => i.VideoId));
        var items = await h.ItemsAsync();
        Assert.Null(items.Single(i => i.Id == mine.Id).WatcherId);
        Assert.Single(items, i => i.VideoId == "fkv00000006");
    }

    [Fact]
    public async Task Members_only_uploads_are_skipped_with_needs_login_until_the_user_logs_in()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync(include: new WatcherIncludes(Videos: true, MembersOnly: true));

        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.True(outcome!.Watcher.NeedsLogin);
        Assert.Null(outcome.Watcher.LastError);
        Assert.Equal(WatcherTabs.Videos, outcome.Watcher.SeededTabs);
        Assert.Equal(0, h.Verification.Count);

        await h.LogInAsync();
        outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        // The members-only uploads' first listing records them; it downloads nothing old.
        Assert.False(outcome!.Watcher.NeedsLogin);
        Assert.Equal(WatcherTabs.Videos | WatcherTabs.MembersOnly, outcome.Watcher.SeededTabs);
        Assert.Empty(outcome.Queued);
        Assert.Equal(5, outcome.Seen);

        h.SetUploads(6);
        outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(["fkv00000006", "fkm00000006"], outcome!.Queued.Select(i => i.VideoId));
        Assert.Equal("subscriber_only", outcome.Queued[1].Availability);
    }

    [Fact]
    public async Task A_members_tab_without_access_marks_the_watcher_needs_login_and_the_rest_of_the_check_works()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);

        // A session Google no longer accepts: the engine does not know yet (status Unknown), FakeYtDlp sees no login.
        await h.LogInAsync("psidts-0-dead");
        var watcher = await h.CreateAsync(include: new WatcherIncludes(Videos: true, Shorts: true, MembersOnly: true));
        await h.Poller.CheckAsync(watcher.Id, Ct);

        h.SetUploads(6);
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.True(outcome!.Watcher.NeedsLogin);
        Assert.Null(outcome.Watcher.LastError);
        Assert.Equal(WatcherTabs.Videos | WatcherTabs.Shorts, outcome.Watcher.SeededTabs);
        Assert.Equal(["fkv00000006", "fks00000006"], outcome.Queued.Select(i => i.VideoId));

        // "The playlist does not exist" is how YouTube shows the members' playlist to others: not an auth error, so no
        // verification is asked for.
        Assert.Equal(0, h.Verification.Count);
    }

    [Fact]
    public async Task A_members_tab_auth_error_asks_for_a_verification()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        await h.LogInAsync("psidts-0-dead");
        var watcher = await h.CreateAsync(h.ChannelUrlWith("membersfail=login"), include: new WatcherIncludes(Videos: true, MembersOnly: true));

        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.True(outcome!.Watcher.NeedsLogin);
        Assert.Null(outcome.Watcher.LastError);
        Assert.Equal(5, outcome.Seen);
        Assert.Equal(1, h.Verification.Count);
    }

    [Fact]
    public async Task A_failing_tab_is_the_watchers_last_error_and_does_not_fail_the_others()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync(h.ChannelUrlWith("failtab=shorts"), include: new WatcherIncludes(Videos: true, Shorts: true));
        await h.Poller.CheckAsync(watcher.Id, Ct);

        h.SetUploads(6);
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(["fkv00000006"], outcome!.Queued.Select(i => i.VideoId));
        Assert.Equal(ErrorCodes.ServerError, outcome.Watcher.LastError?.Code);
        Assert.Equal(WatcherTabs.Videos, outcome.Watcher.SeededTabs);
        Assert.False(outcome.Watcher.NeedsLogin);
        var stored = (await h.WatcherAsync(watcher.Id)).LastError;
        Assert.Equal((outcome.Watcher.LastError!.Code, outcome.Watcher.LastError.Message), (stored?.Code, stored?.Message));
        Assert.Equal(outcome.Watcher.LastError.Args, stored!.Args);
    }

    [Fact]
    public async Task A_part_included_later_is_recorded_not_downloaded()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync();
        await h.Poller.CheckAsync(watcher.Id, Ct);

        var changed = await h.Manager.UpdateAsync(watcher.Id, new WatcherChange(Include: new WatcherIncludes(Videos: true, Shorts: true)), Ct);
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(WatcherTabs.Videos, changed!.SeededTabs);
        Assert.Empty(outcome!.Queued);
        Assert.Equal(5, outcome.Seen);
        Assert.Equal(WatcherTabs.Videos | WatcherTabs.Shorts, outcome.Watcher.SeededTabs);

        // Leaving a part out forgets that it was listed.
        changed = await h.Manager.UpdateAsync(watcher.Id, new WatcherChange(Include: new WatcherIncludes(Videos: false, Shorts: true)), Ct);
        Assert.Equal(WatcherTabs.Shorts, changed!.SeededTabs);
    }

    [Fact]
    public async Task A_playlist_watcher_polls_the_playlist()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var url = h.ChannelUrl.Replace("/channel?", "/playlist?", StringComparison.Ordinal);
        var watcher = await h.CreateAsync(url, include: new WatcherIncludes(Videos: true, MembersOnly: true));
        await h.Poller.CheckAsync(watcher.Id, Ct);

        h.SetUploads(6);
        var outcome = await h.Poller.CheckAsync(watcher.Id, Ct);

        Assert.Equal(WatcherKind.Playlist, watcher.Kind);
        Assert.Equal("PLfakeplaylist", watcher.PlaylistId);
        Assert.Equal("Fake playlist", watcher.Title);
        Assert.Equal(url, watcher.Url);
        Assert.Equal(["fkp00000006"], outcome!.Queued.Select(i => i.VideoId));
        Assert.False(outcome.Watcher.NeedsLogin);
    }

    [Fact]
    public async Task Creating_a_watcher_refuses_a_video_a_duplicate_and_an_unsupported_url()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        await h.CreateAsync();

        var video = await h.Manager.CreateAsync(New("https://fake.test/success?id=fkvideo0001"), Ct);
        var duplicate = await h.Manager.CreateAsync(New(h.ChannelUrlWith("x=1")), Ct);
        var unsupported = await h.Manager.CreateAsync(New("https://unsupported.test/x"), Ct);
        h.ToolHealth.Ready = false;
        var noTools = await h.Manager.CreateAsync(New(h.ChannelUrl), Ct);

        Assert.Equal((WatcherCreateFailure.NotChannelOrPlaylist, WatcherCodes.NotChannelOrPlaylist), (video.Failure, video.Error?.Code));
        Assert.Equal((WatcherCreateFailure.AlreadyWatched, WatcherCodes.AlreadyWatched), (duplicate.Failure, duplicate.Error?.Code));
        Assert.Equal(1, duplicate.ExistingId);
        Assert.Equal((WatcherCreateFailure.ResolveFailed, ErrorCodes.UnsupportedUrl), (unsupported.Failure, unsupported.Error?.Code));
        Assert.Equal(WatcherCreateFailure.ToolsMissing, noTools.Failure);
        Assert.Single(await h.Manager.ListAsync(Ct));
    }

    [Fact]
    public async Task Deleting_a_watcher_keeps_its_items_without_it()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync();
        await h.Poller.CheckAsync(watcher.Id, Ct);
        h.SetUploads(6);
        var queued = (await h.Poller.CheckAsync(watcher.Id, Ct))!.Queued.Single();
        h.DrainEvents();

        Assert.True(await h.Manager.DeleteAsync(watcher.Id, Ct));

        var items = await h.ItemsAsync();
        Assert.Equal(6, items.Count);
        Assert.All(items, i => Assert.Null(i.WatcherId));
        var events = h.DrainEvents();
        var updated = Assert.Single(events.OfType<ItemUpdatedEvent>());
        Assert.Equal((queued.Id, null, null), (updated.Item.Id, updated.Item.WatcherId, updated.FromState));
        Assert.Equal(watcher.Id, Assert.Single(events.OfType<WatcherRemovedEvent>()).WatcherId);
        Assert.Null((await h.Actor.GetSnapshotAsync(Ct)).Items.Single().WatcherId);

        // A poll that finishes after the delete is dropped; deleting again finds nothing.
        Assert.Null(await h.Manager.ApplyPollAsync(watcher.Id, new WatcherPoll([], null, false), Ct));
        Assert.Null(await h.Poller.CheckAsync(watcher.Id, Ct));
        Assert.False(await h.Manager.DeleteAsync(watcher.Id, Ct));
    }

    [Fact]
    public async Task A_new_watcher_is_polled_at_once_then_again_after_its_interval()
    {
        await using var h = await WatcherHarness.StartAsync();
        var watcher = await h.CreateAsync(intervalMinutes: 30);
        await h.WaitIdleAsync(1);
        Assert.Equal(5, (await h.ItemsAsync()).Count(i => i.State == ItemState.Seen));
        var polled = await h.WatcherAsync(watcher.Id);
        Assert.Equal(h.Time.GetUtcNow(), polled.LastCheckedAt);
        Assert.Equal(h.Time.GetUtcNow() + TimeSpan.FromMinutes(30), polled.NextCheckAt);

        h.SetUploads(6);
        await h.AdvanceAsync(1, TimeSpan.FromMinutes(29));
        await h.AdvanceAsync(1, TimeSpan.FromMinutes(1));
        await h.WaitIdleAsync(2);

        Assert.Single(await h.ItemsAsync(), i => i.State == ItemState.Queued);
    }

    [Fact]
    public async Task Check_now_polls_a_disabled_watcher_which_otherwise_never_polls()
    {
        await using var h = await WatcherHarness.StartAsync();
        var watcher = await h.CreateAsync(enabled: false);
        await h.WaitIdleAsync(1);
        Assert.Null((await h.WatcherAsync(watcher.Id)).NextCheckAt);

        h.SetUploads(6);
        await h.AdvanceAsync(1, TimeSpan.FromHours(3));
        Assert.Equal(1, (await h.WaitIdleAsync(1)).Polls);
        Assert.DoesNotContain(await h.ItemsAsync(), i => i.State == ItemState.Queued);

        Assert.True(await h.Manager.RequestCheckAsync(watcher.Id, Ct));
        await h.WaitIdleAsync(2);

        Assert.Single(await h.ItemsAsync(), i => i.State == ItemState.Queued);
        Assert.False(await h.Manager.RequestCheckAsync(999, Ct));
    }

    [Fact]
    public async Task Polls_due_together_are_staggered()
    {
        var options = new WatcherOptions { MinPollGap = TimeSpan.FromSeconds(30), MaxPollGap = TimeSpan.FromSeconds(30), IntervalJitter = 0 };
        await using var h = await WatcherHarness.StartAsync(options);
        await h.CreateAsync();
        await h.CreateAsync(h.ChannelUrl.Replace("/channel?", "/playlist?", StringComparison.Ordinal));

        // Created ones are polled at once ("Check now" skips the gap), so both polls end at the same time.
        await h.WaitIdleAsync(2);
        await h.AdvanceAsync(2, TimeSpan.FromMinutes(60));
        var idle = await h.WaitIdleAsync(3);

        Assert.Equal(h.Time.GetUtcNow() + TimeSpan.FromSeconds(30), idle.WakeAt);
        h.Time.Advance(TimeSpan.FromSeconds(30));
        await h.WaitIdleAsync(4);
    }

    [Fact]
    public async Task Polls_wait_while_yt_dlp_is_missing()
    {
        await using var h = await WatcherHarness.StartAsync(poller: false);
        var watcher = await h.CreateAsync();
        h.ToolHealth.Ready = false;
        await h.Poller.StartAsync(Ct);

        await h.WaitIdleAsync(1);
        Assert.Null((await h.WatcherAsync(watcher.Id)).LastCheckedAt);
        Assert.Empty(await h.ItemsAsync());

        h.ToolHealth.Ready = true;
        await h.AdvanceAsync(1, h.Options.ToolsMissingRetry);
        await h.WaitIdleAsync(2);

        Assert.NotNull((await h.WatcherAsync(watcher.Id)).LastCheckedAt);
        Assert.Equal(5, (await h.ItemsAsync()).Count);
    }

    [Fact]
    public async Task Valid_cookies_again_make_needs_login_watchers_poll_soon()
    {
        await using var h = await WatcherHarness.StartAsync();
        var watcher = await h.CreateAsync(include: new WatcherIncludes(Videos: true, MembersOnly: true));
        await h.WaitIdleAsync(1);
        Assert.True((await h.WatcherAsync(watcher.Id)).NeedsLogin);

        await h.LogInAsync();
        await h.Auth.SetVerifiedAsync(await h.Auth.CheckOutCurrentAsync(Ct) ?? throw new InvalidOperationException(), AuthStatus.Valid, cancellationToken: Ct);
        await h.WaitIdleAsync(2);

        Assert.False((await h.WatcherAsync(watcher.Id)).NeedsLogin);
    }

    private static NewWatcher New(string url) =>
        new(url, new WatcherIncludes(), "best", null, 60, true, WatcherBackfill.None, null);
}
