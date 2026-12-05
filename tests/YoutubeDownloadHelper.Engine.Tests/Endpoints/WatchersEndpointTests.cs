using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Api;
using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Engine.Tests.Events;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.Engine.Tests.Endpoints;

/// <summary>
/// The watcher endpoints and events (PLAN.md §5.5, §6.2, §6.3) against FakeYtDlp channel listings. The channel's tabs list
/// as many videos as the count file says, newest first.
/// </summary>
public sealed class WatchersEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_watcher_is_created_polled_checked_changed_and_deleted()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        await using var events = await SseClient.ConnectAsync(engine);
        using var client = engine.CreateClient();
        var countFile = SetUploads(engine, 3);
        var url = $"https://fake.test/channel/videos?countfile={Uri.EscapeDataString(countFile)}";

        using var created = await client.PostAsJsonAsync(
            ApiRoutes.Watchers,
            new CreateWatcherRequest(url, PresetId: "720p", FolderOverride: "İzlenen", IntervalMinutes: 30),
            TestJson.Options,
            Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var watcher = await TestJson.ReadAsync<WatcherInfo>(created);
        Assert.Equal(ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id), created.Headers.Location?.OriginalString);
        Assert.Equal(
            (WatcherKind.Channel, "UCfakechannel000000000aa", "Fake Channel", url.Replace("/videos?", "?", StringComparison.Ordinal), "720p", "İzlenen", 30, true),
            (watcher.Kind, watcher.ChannelId, watcher.Title, watcher.Url, watcher.PresetId, watcher.FolderOverride, watcher.IntervalMinutes, watcher.Enabled));
        Assert.Equal(new WatcherIncludes(), watcher.Include);
        Assert.Null(watcher.LastCheckedAt);

        // The first poll runs at once and records the 3 videos as seen.
        var first = TestJson.Read<WatcherCheckedData>((await events.WaitForAsync(EventTypes.WatcherChecked)).Data);
        Assert.Equal((watcher.Id, 0, false), (first.WatcherId, first.NewItemIds.Count, first.NeedsLogin));
        var listed = Assert.Single((await client.GetFromJsonAsync<WatcherList>(ApiRoutes.Watchers, TestJson.Options, Ct))!.Watchers);
        Assert.NotNull(listed.LastCheckedAt);
        Assert.NotNull(listed.NextCheckAt);
        Assert.Empty((await client.GetFromJsonAsync<ItemList>(ApiRoutes.Items, TestJson.Options, Ct))!.Items);

        // Two new uploads; Check now queues them with the watcher's preset and folder, and notifies.
        File.WriteAllText(countFile, "5");
        using (var check = await client.PostAsync(ApiRoutes.WatcherPath(ApiRoutes.WatcherCheck, watcher.Id), null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, check.StatusCode);
        }

        var second = await events.WaitForAsync(m => m.Type == EventTypes.WatcherChecked && TestJson.Read<WatcherCheckedData>(m.Data).NewItemIds.Count > 0, "a check with new items");
        var newIds = TestJson.Read<WatcherCheckedData>(second.Data).NewItemIds;
        Assert.Equal(2, newIds.Count);
        var notify = TestJson.Read<NotifyData>((await events.WaitForAsync(
            m => m.Type == EventTypes.Notify && TestJson.Read<NotifyData>(m.Data).Message.Code == NotifyCodes.WatcherNewItems,
            "the new videos notification")).Data);
        Assert.Equal(NotifyCodes.WatcherNewItems, notify.Message.Code);
        Assert.Equal(("2", "Fake Channel", watcher.Id.ToString(CultureInfo.InvariantCulture)), (notify.Message.Args["count"], notify.Message.Args["title"], notify.Message.Args["watcherId"]));
        var added = events.Received.Where(m => m.Type == EventTypes.ItemAdded).Select(m => TestJson.Read<ItemAddedData>(m.Data).Item).ToList();
        Assert.Equal(newIds, added.Select(i => i.Id));
        Assert.All(added, i => Assert.Equal(("720p", "İzlenen", (long?)watcher.Id), (i.PresetId, i.Folder, i.WatcherId)));
        Assert.Equal(["fkv00000004", "fkv00000005"], added.Select(i => i.VideoId));

        // PATCH changes only what it names; an empty folder clears the override.
        using (var patched = await client.PatchAsJsonAsync(
            ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id),
            new WatcherPatch(Include: new WatcherIncludes(Videos: true, Shorts: true), FolderOverride: "", Enabled: false),
            TestJson.Options,
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
            var body = await TestJson.ReadAsync<WatcherInfo>(patched);
            Assert.Equal((new WatcherIncludes(Videos: true, Shorts: true), (string?)null, false, "720p", (DateTimeOffset?)null), (body.Include, body.FolderOverride, body.Enabled, body.PresetId, body.NextCheckAt));
        }

        await events.WaitForAsync(m => m.Type == EventTypes.WatcherUpdated && !TestJson.Read<WatcherUpdatedData>(m.Data).Watcher.Enabled, "the disabled watcher");

        using (var deleted = await client.DeleteAsync(ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal(watcher.Id, TestJson.Read<WatcherRemovedData>((await events.WaitForAsync(EventTypes.WatcherRemoved)).Data).WatcherId);
        using (var gone = await client.GetAsync(ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            Assert.Equal(WatcherCodes.NotFound, (await TestJson.ReadErrorAsync(gone)).Code);
        }

        // Its items stay, with no watcher.
        foreach (var id in newIds)
        {
            var detail = (await client.GetFromJsonAsync<ItemDetail>(ApiRoutes.ItemPath(ApiRoutes.Item, id), TestJson.Options, Ct))!;
            Assert.Null(detail.Item.WatcherId);
        }
    }

    [Fact]
    public async Task Members_only_uploads_without_a_login_mark_the_watcher_needs_login()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        await using var events = await SseClient.ConnectAsync(engine);
        using var client = engine.CreateClient();
        var countFile = SetUploads(engine, 2);

        using var created = await client.PostAsJsonAsync(
            ApiRoutes.Watchers,
            new CreateWatcherRequest(
                $"https://fake.test/channel?countfile={Uri.EscapeDataString(countFile)}",
                new WatcherIncludes(Videos: true, MembersOnly: true),
                Backfill: WatcherBackfill.LastN,
                BackfillCount: 1),
            TestJson.Options,
            Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var checkedData = TestJson.Read<WatcherCheckedData>((await events.WaitForAsync(EventTypes.WatcherChecked)).Data);
        Assert.True(checkedData.NeedsLogin);
        Assert.Null(checkedData.Error);
        Assert.Single(checkedData.NewItemIds);
        var watcher = Assert.Single((await client.GetFromJsonAsync<WatcherList>(ApiRoutes.Watchers, TestJson.Options, Ct))!.Watchers);
        Assert.True(watcher.NeedsLogin);
        Assert.Equal((WatcherBackfill.LastN, (int?)1), (watcher.Backfill, watcher.BackfillCount));
    }

    [Fact]
    public async Task Creating_a_watcher_answers_errors_for_bad_input_videos_and_duplicates()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        using var client = engine.CreateClient();

        await AssertInvalidAsync(client, new CreateWatcherRequest("not a url"), "url");
        await AssertInvalidAsync(client, new CreateWatcherRequest("https://fake.test/channel", IntervalMinutes: 29), "intervalMinutes");
        await AssertInvalidAsync(client, new CreateWatcherRequest("https://fake.test/channel", new WatcherIncludes(Videos: false)), "include");
        await AssertInvalidAsync(client, new CreateWatcherRequest("https://fake.test/channel", PresetId: "8k"), "presetId");
        await AssertInvalidAsync(client, new CreateWatcherRequest("https://fake.test/channel", Backfill: WatcherBackfill.LastN), "backfillCount");
        await AssertInvalidAsync(client, new CreateWatcherRequest("https://fake.test/channel", Backfill: WatcherBackfill.LastN, BackfillCount: 31), "backfillCount");

        using (var video = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://fake.test/success"), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, video.StatusCode);
            Assert.Equal(WatcherCodes.NotChannelOrPlaylist, (await TestJson.ReadErrorAsync(video)).Code);
        }

        using (var unsupported = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://unsupported.test/x"), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, unsupported.StatusCode);
            Assert.Equal(ErrorCodes.UnsupportedUrl, (await TestJson.ReadErrorAsync(unsupported)).Code);
        }

        using (var first = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://fake.test/channel", Enabled: false), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        }

        using (var again = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://fake.test/channel/shorts"), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            var error = await TestJson.ReadErrorAsync(again);
            Assert.Equal((WatcherCodes.AlreadyWatched, "1"), (error.Code, error.Args["watcherId"]));
        }
    }

    [Fact]
    public async Task The_transcript_flag_defaults_to_the_setting_and_can_be_changed()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        using var client = engine.CreateClient();

        WatcherInfo watcher;
        using (var created = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://fake.test/channel", Enabled: false), TestJson.Options, Ct))
        {
            watcher = await TestJson.ReadAsync<WatcherInfo>(created);
        }

        Assert.False(watcher.Transcript);
        using (var patched = await client.PatchAsJsonAsync(ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id), new WatcherPatch(Transcript: true), TestJson.Options, Ct))
        {
            Assert.True((await TestJson.ReadAsync<WatcherInfo>(patched)).Transcript);
        }

        Assert.True((await client.GetFromJsonAsync<WatcherInfo>(ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id), TestJson.Options, Ct))!.Transcript);

        using (var setting = await client.PatchAsJsonAsync(ApiRoutes.Settings, new SettingsPatch(SaveTranscript: true), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, setting.StatusCode);
        }

        using (var byDefault = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://fake.test/playlist?list=PLfake", Enabled: false), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, byDefault.StatusCode);
            Assert.True((await TestJson.ReadAsync<WatcherInfo>(byDefault)).Transcript);
        }
    }

    [Fact]
    public async Task Unknown_watchers_and_bad_patches_are_refused()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        using var client = engine.CreateClient();
        using (var created = await client.PostAsJsonAsync(ApiRoutes.Watchers, new CreateWatcherRequest("https://fake.test/channel", Enabled: false), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        foreach (var response in new[]
        {
            await client.PatchAsJsonAsync(ApiRoutes.WatcherPath(ApiRoutes.Watcher, 99), new WatcherPatch(Enabled: true), TestJson.Options, Ct),
            await client.DeleteAsync(ApiRoutes.WatcherPath(ApiRoutes.Watcher, 99), Ct),
            await client.PostAsync(ApiRoutes.WatcherPath(ApiRoutes.WatcherCheck, 99), null, Ct),
        })
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                var error = await TestJson.ReadErrorAsync(response);
                Assert.Equal((WatcherCodes.NotFound, "99"), (error.Code, error.Args["watcherId"]));
            }
        }

        foreach (var (patch, parameter) in new (WatcherPatch, string)[]
        {
            (new WatcherPatch(IntervalMinutes: 20_000), "intervalMinutes"),
            (new WatcherPatch(PresetId: "nope"), "presetId"),
            (new WatcherPatch(Include: new WatcherIncludes(Videos: false)), "include"),
            (new WatcherPatch(FolderOverride: "  "), "folderOverride"),
        })
        {
            using var response = await client.PatchAsJsonAsync(ApiRoutes.WatcherPath(ApiRoutes.Watcher, 1), patch, TestJson.Options, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = await TestJson.ReadErrorAsync(response);
            Assert.Equal((ApiErrorCodes.InvalidParameter, parameter), (error.Code, error.Args["parameter"]));
        }
    }

    private static async Task AssertInvalidAsync(HttpClient client, CreateWatcherRequest request, string parameter)
    {
        using var response = await client.PostAsJsonAsync(ApiRoutes.Watchers, request, TestJson.Options, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await TestJson.ReadErrorAsync(response);
        Assert.Equal((ApiErrorCodes.InvalidParameter, parameter), (error.Code, error.Args["parameter"]));
    }

    private static string SetUploads(TestEngine engine, int count)
    {
        var path = Path.Combine(engine.Paths.Root, "uploads.txt");
        Directory.CreateDirectory(engine.Paths.Root);
        File.WriteAllText(path, count.ToString(CultureInfo.InvariantCulture));
        return path;
    }
}
