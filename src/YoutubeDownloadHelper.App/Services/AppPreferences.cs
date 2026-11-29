using System.IO;
using System.Text.Json;

namespace YoutubeDownloadHelper.App.Services;

/// <param name="UiLanguage">The last UI language (<see cref="Contracts.Settings.UiLanguages"/>).</param>
public sealed record AppPreferences(string? UiLanguage = null);

/// <summary>
/// The app's own small preferences file (<c>app.json</c> in the data folder, PLAN.md §8). The engine's settings are
/// the source of truth; this copy lets the app show the right language before the engine answers, or when it does not.
/// </summary>
public sealed class AppPreferencesStore(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Path { get; } = path;

    /// <summary>The preferences; the defaults when the file is missing or damaged.</summary>
    public AppPreferences Load()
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

    /// <summary>Writes the file atomically; false when it cannot be written (it is only a cache).</summary>
    public bool Save(AppPreferences preferences)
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
