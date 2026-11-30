using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

public static class TestWatchers
{
    /// <summary>A channel watcher of Videos, checked once at <see cref="TestItems.Start"/>.</summary>
    public static WatcherInfo Watcher(
        long id,
        string? title = "Kanal",
        WatcherKind kind = WatcherKind.Channel,
        WatcherIncludes? include = null,
        string? folder = null,
        bool enabled = true,
        DateTimeOffset? lastCheckedAt = null,
        EngineMessage? lastError = null,
        bool needsLogin = false) =>
        new(
            id,
            kind == WatcherKind.Channel ? $"https://www.youtube.com/@kanal{id}" : $"https://www.youtube.com/playlist?list=PL{id}",
            "UC" + id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            kind == WatcherKind.Playlist ? "PL" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            title,
            kind,
            include ?? new WatcherIncludes(),
            PresetIds.Best,
            folder,
            WatcherLimits.DefaultIntervalMinutes,
            enabled,
            WatcherBackfill.None,
            null,
            TestItems.Start,
            lastCheckedAt ?? TestItems.Start,
            lastError,
            needsLogin,
            enabled ? TestItems.Start.AddHours(1) : null);
}

/// <summary>The editor "dialog": <see cref="OnEdit"/> plays the user and answers saved or cancelled.</summary>
public sealed class FakeWatcherEditor : IWatcherEditor
{
    private readonly List<WatcherEditorViewModel> _shown = [];

    public IReadOnlyList<WatcherEditorViewModel> Shown => _shown;

    public Func<WatcherEditorViewModel, bool> OnEdit { get; set; } = _ => false;

    public bool Edit(WatcherEditorViewModel editor)
    {
        _shown.Add(editor);
        return OnEdit(editor);
    }
}
