using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Queue;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>What the engine's item commands accept in each state (PLAN.md §5.1), so the UI offers only those.</summary>
public static class ItemCommands
{
    public static bool IsRunning(ItemState state) =>
        state is ItemState.Resolving or ItemState.Downloading or ItemState.PostProcessing;

    public static bool IsWaiting(ItemState state) =>
        state is ItemState.WaitingRetry or ItemState.WaitingAuth or ItemState.WaitingToolFix;

    public static bool CanPause(ItemState state) =>
        state is ItemState.Added or ItemState.Queued || IsRunning(state) || IsWaiting(state);

    public static bool CanResume(ItemState state) => state == ItemState.Paused;

    public static bool CanRetry(ItemState state) => state == ItemState.Failed || IsWaiting(state);
}

/// <summary>Display texts of item data the engine sends as codes.</summary>
public static class ItemTexts
{
    private static readonly Dictionary<string, string> PresetCodeById = new(StringComparer.Ordinal)
    {
        [PresetIds.Best] = PresetCodes.Best,
        [PresetIds.P1080] = PresetCodes.P1080,
        [PresetIds.P720] = PresetCodes.P720,
        [PresetIds.AudioM4a] = PresetCodes.AudioM4a,
        [PresetIds.AudioMp3] = PresetCodes.AudioMp3,
    };

    /// <summary>The preset's localized name; its ID when it is not one the app knows.</summary>
    public static string Preset(LocalizationService localization, string presetId)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return PresetCodeById.TryGetValue(presetId, out var code) && localization.TryGet(code) is { } name ? name : presetId;
    }

    /// <summary>The state's name (e.g. "Downloading"); with the retry time for an item waiting to retry.</summary>
    public static string State(LocalizationService localization, DisplayFormatter format, ItemInfo item)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(item);
        if (item is { State: ItemState.WaitingRetry, NextAttemptAt: { } at })
        {
            return localization.Format(nameof(Strings.State_WaitingRetryAt), format.Time(at));
        }

        return State(localization, item.State);
    }

    public static string State(LocalizationService localization, ItemState state)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return localization.TryGet("State_" + state.ToString()) ?? state.ToString();
    }

    /// <summary>
    /// A reason the engine gave (an <c>error.*</c> code, or why the state changed, e.g. <c>user.pause</c>), localized;
    /// <paramref name="message"/> supplies the args when it is that code. Null when there is none; the code itself when
    /// the app has no text for it.
    /// </summary>
    public static string? Reason(LocalizationService localization, string? code, EngineMessage? message = null, int? exitCode = null)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        if (message is not null && string.Equals(message.Code, code, StringComparison.Ordinal))
        {
            return localization.Localize(message);
        }

        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        if (exitCode is { } exit)
        {
            args["exitCode"] = exit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return localization.Localize(new EngineMessage(code, args, code));
    }

    /// <summary>The availability badge: Members or Premium; null for other videos.</summary>
    public static string? AvailabilityBadge(LocalizationService localization, string? availability)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return availability switch
        {
            "subscriber_only" => localization[nameof(Strings.Badge_Members)],
            "premium_only" => localization[nameof(Strings.Badge_Premium)],
            _ => null,
        };
    }

    /// <summary>The live badge from yt-dlp's <c>live_status</c>; null for a normal video.</summary>
    public static string? LiveBadge(LocalizationService localization, string? liveStatus)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return liveStatus switch
        {
            "is_live" or "post_live" => localization[nameof(Strings.Badge_Live)],
            "is_upcoming" => localization[nameof(Strings.Badge_Upcoming)],
            "was_live" => localization[nameof(Strings.Badge_WasLive)],
            _ => null,
        };
    }
}
