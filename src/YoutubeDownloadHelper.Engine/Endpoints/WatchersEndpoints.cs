using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Watchers;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Presets;
using YoutubeDownloadHelper.Core.Watchers;
using YoutubeDownloadHelper.Engine.Hosting;

namespace YoutubeDownloadHelper.Engine.Endpoints;

public static class WatchersEndpoints
{
    public static IEndpointRouteBuilder MapWatchersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var watchers = endpoints.MapGroup(string.Empty).WithTags("Watchers");

        watchers.MapGet(ApiRoutes.Watchers, ListAsync)
            .WithName("listWatchers")
            .WithSummary("Every watcher, oldest first, with its status.");
        watchers.MapPost(ApiRoutes.Watchers, CreateAsync)
            .WithName("createWatcher")
            .WithSummary("Watches a channel or playlist: resolves the URL, then polls it at once.")
            .WithDescription(
                "The first poll records the videos already there as seen, so they are not downloaded; with backfill lastN " +
                "the newest backfillCount of them are queued. 422 with the yt-dlp error (error.* code) when the URL does " +
                "not resolve, or watcher.notChannelOrPlaylist for a video; 409 watcher.alreadyWatched; 503 " +
                "resolve.toolsMissing while yt-dlp is not installed.")
            .Produces<EngineMessage>(StatusCodes.Status503ServiceUnavailable);
        watchers.MapGet(ApiRoutes.Watcher, GetAsync)
            .WithName("getWatcher")
            .WithSummary("A watcher with its status.");
        watchers.MapPatch(ApiRoutes.Watcher, PatchAsync)
            .WithName("patchWatcher")
            .WithSummary("Changes the fields present in the body, all or nothing; answers the watcher.")
            .WithDescription("An empty folderOverride clears it. A newly included part records what is there at the next poll, without downloading it.");
        watchers.MapDelete(ApiRoutes.Watcher, DeleteAsync)
            .WithName("deleteWatcher")
            .WithSummary("Deletes a watcher. The items it queued stay, with no watcher.");
        watchers.MapPost(ApiRoutes.WatcherCheck, CheckAsync)
            .WithName("checkWatcher")
            .WithSummary("Polls the watcher now, in the background; watcher.checked follows on the event stream.");
        return endpoints;
    }

    private static async Task<Ok<WatcherList>> ListAsync(WatcherManager manager, CancellationToken cancellationToken) =>
        TypedResults.Ok(new WatcherList([.. (await manager.ListAsync(cancellationToken)).Select(ApiMapper.ToInfo)]));

    private static async Task<Results<Ok<WatcherInfo>, NotFound<EngineMessage>>> GetAsync(
        long id,
        WatcherManager manager,
        CancellationToken cancellationToken) =>
        await manager.GetAsync(id, cancellationToken) is { } watcher
            ? TypedResults.Ok(ApiMapper.ToInfo(watcher))
            : TypedResults.NotFound(NotFound(id));

    private static async Task<Results<Created<WatcherInfo>, BadRequest<EngineMessage>, Conflict<EngineMessage>, UnprocessableEntity<EngineMessage>, JsonHttpResult<EngineMessage>>> CreateAsync(
        CreateWatcherRequest request,
        WatcherManager manager,
        SettingsStore settingsStore,
        PresetRegistry presets,
        CancellationToken cancellationToken)
    {
        if (ResolveEndpoints.HttpUrl(request.Url) is not { } url)
        {
            return TypedResults.BadRequest(ApiErrors.InvalidParameter("url", "Not an http or https URL."));
        }

        var include = request.Include ?? new WatcherIncludes();
        var backfill = request.Backfill ?? WatcherBackfill.None;
        if (Validate(include, request.PresetId, request.FolderOverride, request.IntervalMinutes, presets) is { } invalid)
        {
            return TypedResults.BadRequest(invalid);
        }

        if (!Enum.IsDefined(backfill))
        {
            return TypedResults.BadRequest(ApiErrors.InvalidParameter("backfill", "Backfill: none or lastN."));
        }

        if (backfill == WatcherBackfill.LastN && request.BackfillCount is not (>= 1 and <= WatcherLimits.MaxBackfillCount))
        {
            return TypedResults.BadRequest(ApiErrors.InvalidParameter(
                "backfillCount",
                $"With lastN, the backfill count must be between 1 and {WatcherLimits.MaxBackfillCount.ToString(CultureInfo.InvariantCulture)}."));
        }

        var presetId = request.PresetId;
        var transcript = request.Transcript;
        if (presetId is null || transcript is null)
        {
            var settings = await settingsStore.LoadAsync(cancellationToken);
            presetId ??= presets.Contains(settings.DefaultPresetId) ? settings.DefaultPresetId : presets.Default.Id;
            transcript ??= settings.SaveTranscript;
        }

        var result = await manager.CreateAsync(
            new NewWatcher(
                url,
                include,
                presetId,
                string.IsNullOrEmpty(request.FolderOverride) ? null : request.FolderOverride,
                request.IntervalMinutes ?? WatcherLimits.DefaultIntervalMinutes,
                request.Enabled ?? true,
                backfill,
                request.BackfillCount,
                transcript.Value),
            cancellationToken);
        return result switch
        {
            { Watcher: { } watcher } => TypedResults.Created(ApiRoutes.WatcherPath(ApiRoutes.Watcher, watcher.Id), ApiMapper.ToInfo(watcher)),
            { Failure: WatcherCreateFailure.ToolsMissing } => TypedResults.Json(result.Error!, statusCode: StatusCodes.Status503ServiceUnavailable),
            { Failure: WatcherCreateFailure.AlreadyWatched } => TypedResults.Conflict(result.Error!),
            _ => TypedResults.UnprocessableEntity(result.Error!),
        };
    }

    private static async Task<Results<Ok<WatcherInfo>, BadRequest<EngineMessage>, NotFound<EngineMessage>>> PatchAsync(
        long id,
        WatcherPatch patch,
        WatcherManager manager,
        PresetRegistry presets,
        CancellationToken cancellationToken)
    {
        if (Validate(patch.Include, patch.PresetId, patch.FolderOverride, patch.IntervalMinutes, presets, allowEmptyFolder: true) is { } invalid)
        {
            return TypedResults.BadRequest(invalid);
        }

        var watcher = await manager.UpdateAsync(
            id,
            new WatcherChange(patch.Include, patch.PresetId, patch.FolderOverride, patch.IntervalMinutes, patch.Enabled, patch.Transcript),
            cancellationToken);
        return watcher is null ? TypedResults.NotFound(NotFound(id)) : TypedResults.Ok(ApiMapper.ToInfo(watcher));
    }

    private static async Task<Results<NoContent, NotFound<EngineMessage>>> DeleteAsync(
        long id,
        WatcherManager manager,
        CancellationToken cancellationToken) =>
        await manager.DeleteAsync(id, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound(NotFound(id));

    private static async Task<Results<Accepted, NotFound<EngineMessage>>> CheckAsync(
        long id,
        WatcherManager manager,
        CancellationToken cancellationToken) =>
        await manager.RequestCheckAsync(id, cancellationToken) ? TypedResults.Accepted((string?)null) : TypedResults.NotFound(NotFound(id));

    private static EngineMessage? Validate(
        WatcherIncludes? include,
        string? presetId,
        string? folder,
        int? intervalMinutes,
        PresetRegistry presets,
        bool allowEmptyFolder = false)
    {
        if (include is { Videos: false, Shorts: false, PastStreams: false, MembersOnly: false })
        {
            return ApiErrors.InvalidParameter("include", "Include at least one of videos, shorts, pastStreams and membersOnly.");
        }

        if (presetId is not null && !presets.Contains(presetId))
        {
            return ApiErrors.InvalidParameter("presetId", $"Unknown preset '{presetId}'.");
        }

        if (folder is not null && !(allowEmptyFolder && folder.Length == 0)
            && (string.IsNullOrWhiteSpace(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0))
        {
            return ApiErrors.InvalidParameter("folderOverride", "The folder is not a valid path.");
        }

        if (intervalMinutes is { } interval && interval is < WatcherLimits.MinIntervalMinutes or > WatcherLimits.MaxIntervalMinutes)
        {
            return ApiErrors.InvalidParameter(
                "intervalMinutes",
                $"The interval must be between {WatcherLimits.MinIntervalMinutes.ToString(CultureInfo.InvariantCulture)} and {WatcherLimits.MaxIntervalMinutes.ToString(CultureInfo.InvariantCulture)} minutes.");
        }

        return null;
    }

    private static EngineMessage NotFound(long id) => new(
        WatcherCodes.NotFound,
        new Dictionary<string, string>(StringComparer.Ordinal) { ["watcherId"] = id.ToString(CultureInfo.InvariantCulture) },
        $"Watcher {id.ToString(CultureInfo.InvariantCulture)} does not exist.");
}
