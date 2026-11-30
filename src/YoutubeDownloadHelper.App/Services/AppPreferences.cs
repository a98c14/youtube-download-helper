using System.IO;
using System.Text.Json;

namespace YoutubeDownloadHelper.App.Services;

/// <param name="UiLanguage">The last UI language (<see cref="Contracts.Settings.UiLanguages"/>).</param>
/// <param name="QueueColumns">The queue table's columns as the user left them; null for the defaults.</param>
/// <param name="CloseToTray">A copy of the engine's <c>closeToTray</c> setting; null until it was read.</param>
/// <param name="WatcherViewed">Per watcher id, the newest item id the user has seen in its sidebar entry ("N new", PLAN.md §7.1).</param>
/// <param name="LastCookieRefresh">When the last background browser cookie refresh ran (PLAN.md §5.7); null before the first.</param>
/// <param name="FirstRunCompleted">The first-run wizard was finished or closed (PLAN.md §7.2); it is not shown again.</param>
public sealed record AppPreferences(
    string? UiLanguage = null,
    IReadOnlyList<ColumnPreference>? QueueColumns = null,
    bool? CloseToTray = null,
    IReadOnlyDictionary<long, long>? WatcherViewed = null,
    DateTimeOffset? LastCookieRefresh = null,
    bool FirstRunCompleted = false)
{
    public bool Equals(AppPreferences? other) =>
        other is not null
        && string.Equals(UiLanguage, other.UiLanguage, StringComparison.Ordinal)
        && CloseToTray == other.CloseToTray
        && FirstRunCompleted == other.FirstRunCompleted
        && LastCookieRefresh == other.LastCookieRefresh
        && (QueueColumns ?? []).SequenceEqual(other.QueueColumns ?? [])
        && (WatcherViewed ?? new Dictionary<long, long>()).OrderBy(p => p.Key)
            .SequenceEqual((other.WatcherViewed ?? new Dictionary<long, long>()).OrderBy(p => p.Key));

    public override int GetHashCode() => HashCode.Combine(UiLanguage, QueueColumns?.Count ?? 0, CloseToTray);
}

/// <summary>One column of a table, as the user left it.</summary>
/// <param name="Key">The column (e.g. <c>Title</c>; <see cref="ViewModels.QueueColumn"/> for the queue).</param>
/// <param name="Width">Its width in device-independent pixels, or its share of the free space with <paramref name="Star"/>.</param>
/// <param name="Visible">Whether it is shown (the column chooser).</param>
/// <param name="DisplayIndex">Where it is, from 0 on the left.</param>
/// <param name="Star">The column fills the free space (<paramref name="Width"/> is its share).</param>
public sealed record ColumnPreference(string Key, double Width, bool Visible, int DisplayIndex, bool Star = false);

/// <summary>
/// The app's own small preferences file (<c>app.json</c> in the data folder, PLAN.md §8): UI-local things the engine
/// does not keep (the queue table's columns), and copies of the UI language and close-to-tray settings so the app can show it before the engine
/// answers, or when it does not. The engine's settings are the source of truth for the language.
/// </summary>
public sealed class AppPreferencesStore(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Lock _lock = new();

    public string Path { get; } = path;

    /// <summary>The preferences; the defaults when the file is missing or damaged.</summary>
    public AppPreferences Load()
    {
        // Not while this app writes it: an open file makes the write's move fail, and a read during the move fails.
        lock (_lock)
        {
            try
            {
                using var stream = File.OpenRead(Path);
                return JsonSerializer.Deserialize<AppPreferences>(stream, Json) ?? new AppPreferences();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new AppPreferences();
            }
        }
    }

    /// <summary>Writes the file atomically; false when it cannot be written (it is only a cache).</summary>
    public bool Save(AppPreferences preferences)
    {
        lock (_lock)
        {
            return Write(preferences);
        }
    }

    /// <summary>Changes some preferences and keeps the others; false when the file cannot be written.</summary>
    public bool Update(Func<AppPreferences, AppPreferences> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_lock)
        {
            return Write(change(Load()));
        }
    }

    private bool Write(AppPreferences preferences)
    {
        var temp = Path + ".tmp";
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(preferences, Json));
            File.Move(temp, Path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
