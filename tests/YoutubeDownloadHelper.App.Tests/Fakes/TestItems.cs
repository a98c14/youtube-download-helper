using YoutubeDownloadHelper.Contracts.Errors;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>Queue items for the fake engine.</summary>
public static class TestItems
{
    public static readonly DateTimeOffset Start = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);

    /// <summary>An item; <c>position</c> is its place in the queue, 0 for history.</summary>
    public static ItemInfo Item(
        long id,
        ItemState state,
        long position,
        string? title = null,
        string? channel = "Kanal",
        string? filePath = null,
        string? folder = null,
        EngineMessage? error = null,
        ItemProgressInfo? progress = null,
        long? size = null,
        string presetId = PresetIds.Best,
        string? availability = "public",
        string? liveStatus = "not_live",
        DateTimeOffset? updatedAt = null) =>
        new(
            id,
            $"https://fake.test/success?id=item{id:0000000}",
            "youtube",
            $"item{id:0000000}",
            title ?? $"Video {id}",
            channel,
            "UC0000000000000000000000",
            new DateOnly(2026, 1, 2),
            125,
            availability,
            liveStatus,
            presetId,
            folder,
            false,
            state,
            position,
            0,
            null,
            error is null ? null : ErrorCategory.Unavailable,
            error,
            filePath,
            size,
            null,
            Start.AddMinutes(id),
            updatedAt ?? Start.AddMinutes(id),
            progress);

    public static EngineMessage Error(string code, string message, params (string Name, string Value)[] args) =>
        new(code, args.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal), message);
}
