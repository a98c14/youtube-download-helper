using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Api;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Core.Queue;
using YoutubeDownloadHelper.Engine.Tests.Events;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.Engine.Tests.Endpoints;

/// <summary>The transcript option, endpoints and events (PLAN.md §5.8, §6.2, §6.3).</summary>
public sealed class TranscriptEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_download_with_a_transcript_reports_the_transcript_states_in_item_events()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        await using var events = await SseClient.ConnectAsync(engine);
        using var client = engine.CreateClient();

        var id = await AddAsync(client, new AddItemsRequest(Urls: ["https://fake.test/success?id=engine00001&captions=manual"], Transcript: true));

        var states = new List<(ItemState State, TranscriptState Transcript)>();
        ItemInfo? last = null;
        while (last?.TranscriptState is not (TranscriptState.Ready or TranscriptState.NotAvailable or TranscriptState.Failed))
        {
            var message = await events.NextAsync() ?? throw new InvalidOperationException("The event stream ended.");
            if (message.Type is EventTypes.ItemAdded or EventTypes.ItemUpdated)
            {
                last = TestJson.Read<ItemInfo>(message.Data.GetProperty("item"));
                if (last.Id == id && (states.Count == 0 || states[^1] != (last.State, last.TranscriptState)))
                {
                    states.Add((last.State, last.TranscriptState));
                }
            }
        }

        Assert.Equal(
            [(ItemState.Completed, TranscriptState.Queued), (ItemState.Completed, TranscriptState.Fetching), (ItemState.Completed, TranscriptState.Ready)],
            states.SkipWhile(s => s.State != ItemState.Completed));
        Assert.All(states, s => Assert.NotEqual(TranscriptState.None, s.Transcript));
        Assert.True(last.Transcript);
        Assert.True(File.Exists(last.TranscriptPath));
        Assert.Null(last.TranscriptError);

        // Get again: 202, and the job writes it once more.
        File.Delete(last.TranscriptPath!);
        await PostAsync(client, ApiRoutes.ItemPath(ApiRoutes.ItemTranscript, id), HttpStatusCode.Accepted);
        await WaitForTranscriptFileAsync(client, id, last.TranscriptPath!);

        // Delete with files: the transcript goes too.
        using (var deleted = await client.DeleteAsync(ApiRoutes.ItemPath(ApiRoutes.Item, id) + "?deleteFiles=true", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.False(File.Exists(last.TranscriptPath));
    }

    [Fact]
    public async Task Get_transcript_answers_202_204_400_404_or_409()
    {
        // No tools: nothing runs, so transcripts stay queued.
        await using var engine = await TestEngine.StartAsync();
        using var client = engine.CreateClient();
        var completed = await CompletedItemAsync(engine, client, "https://fake.test/success?id=completed01");
        var queued = await AddAsync(client, new AddItemsRequest(Urls: ["https://fake.test/success?id=queued00001"]));

        await PostAsync(client, ApiRoutes.ItemPath(ApiRoutes.ItemTranscript, completed), HttpStatusCode.Accepted);
        var item = (await GetDetailAsync(client, completed)).Item;
        Assert.Equal((ItemState.Completed, TranscriptState.Queued), (item.State, item.TranscriptState));

        var conflict = await PostAsync(client, ApiRoutes.ItemPath(ApiRoutes.ItemTranscript, queued), HttpStatusCode.Conflict);
        Assert.Equal((QueueCodes.InvalidTransition, "Queued"), (conflict!.Code, conflict.Args["state"]));
        var missing = await PostAsync(client, ApiRoutes.ItemPath(ApiRoutes.ItemTranscript, 9999), HttpStatusCode.NotFound);
        Assert.Equal(QueueCodes.ItemNotFound, missing!.Code);

        // The batch form: all or nothing.
        Assert.Equal(QueueCodes.InvalidTransition, (await PostBatchAsync(client, new { ids = new[] { completed, queued } }, HttpStatusCode.Conflict))!.Code);
        Assert.Equal(QueueCodes.ItemNotFound, (await PostBatchAsync(client, new { ids = new[] { completed, 9999L } }, HttpStatusCode.NotFound))!.Code);
        Assert.Equal(ApiErrorCodes.InvalidParameter, (await PostBatchAsync(client, new { }, HttpStatusCode.BadRequest))!.Code);
        await PostBatchAsync(client, new { ids = Array.Empty<long>() }, HttpStatusCode.NoContent);
        await PostBatchAsync(client, new { ids = new[] { completed } }, HttpStatusCode.Accepted);
        Assert.Equal(TranscriptState.None, (await GetDetailAsync(client, queued)).Item.TranscriptState);
    }

    [Fact]
    public async Task The_transcript_option_defaults_to_the_save_transcript_setting()
    {
        await using var engine = await TestEngine.StartAsync();
        using var client = engine.CreateClient();
        Assert.False((await client.GetFromJsonAsync<SettingsInfo>(ApiRoutes.Settings, TestJson.Options, Ct))!.SaveTranscript);

        var off = await AddAsync(client, new AddItemsRequest(Urls: ["https://fake.test/success?id=default0001"]));
        using (var patched = await client.PatchAsJsonAsync(ApiRoutes.Settings, new SettingsPatch(SaveTranscript: true), TestJson.Options, Ct))
        {
            Assert.True((await TestJson.ReadAsync<SettingsInfo>(patched)).SaveTranscript);
        }

        var on = await AddAsync(client, new AddItemsRequest(Urls: ["https://fake.test/success?id=default0002"]));
        var overridden = await AddAsync(client, new AddItemsRequest(Urls: ["https://fake.test/success?id=default0003"], Transcript: false));

        Assert.Equal((false, TranscriptState.None), Transcript((await GetDetailAsync(client, off)).Item));
        Assert.Equal((true, TranscriptState.Queued), Transcript((await GetDetailAsync(client, on)).Item));
        Assert.Equal((false, TranscriptState.None), Transcript((await GetDetailAsync(client, overridden)).Item));
        Assert.True((await client.GetFromJsonAsync<SettingsInfo>(ApiRoutes.Settings, TestJson.Options, Ct))!.SaveTranscript);
    }

    /// <summary>An item taken through its states by hand (the scheduler starts nothing without tools).</summary>
    private static async Task<long> CompletedItemAsync(TestEngine engine, HttpClient client, string url)
    {
        var id = await AddAsync(client, new AddItemsRequest(Urls: [url]));
        var queue = engine.App.Services.GetRequiredService<QueueActor>();
        Assert.True((await queue.StartResolvingAsync(id, Ct)).Succeeded);
        Assert.True((await queue.MetadataResolvedAsync(id, new ItemMetadata(Title: "Done"), Ct)).Succeeded);
        var file = Path.Combine(engine.Paths.Root, "done.mp4");
        await File.WriteAllTextAsync(file, "video", Ct);
        Assert.True((await queue.CompleteAsync(id, file, 5, cancellationToken: Ct)).Succeeded);
        return id;
    }

    private static (bool, TranscriptState) Transcript(ItemInfo item) => (item.Transcript, item.TranscriptState);

    private static async Task WaitForTranscriptFileAsync(HttpClient client, long id, string path)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while ((await GetDetailAsync(client, id)).Item.TranscriptState != TranscriptState.Ready || !File.Exists(path))
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    private static async Task<long> AddAsync(HttpClient client, AddItemsRequest request)
    {
        using var response = await client.PostAsJsonAsync(ApiRoutes.Items, request, TestJson.Options, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await TestJson.ReadAsync<AddItemsResponse>(response)).Results[0].ItemId!.Value;
    }

    private static async Task<ItemDetail> GetDetailAsync(HttpClient client, long id) =>
        (await client.GetFromJsonAsync<ItemDetail>(ApiRoutes.ItemPath(ApiRoutes.Item, id), TestJson.Options, Ct))!;

    private static async Task<Contracts.Messages.EngineMessage?> PostAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.PostAsync(path, null, Ct);
        Assert.Equal(expected, response.StatusCode);
        return response.IsSuccessStatusCode ? null : await TestJson.ReadErrorAsync(response);
    }

    private static async Task<Contracts.Messages.EngineMessage?> PostBatchAsync(HttpClient client, object body, HttpStatusCode expected)
    {
        using var response = await client.PostAsJsonAsync(ApiRoutes.ItemsTranscript, body, TestJson.Options, Ct);
        Assert.Equal(expected, response.StatusCode);
        return response.IsSuccessStatusCode ? null : await TestJson.ReadErrorAsync(response);
    }
}
