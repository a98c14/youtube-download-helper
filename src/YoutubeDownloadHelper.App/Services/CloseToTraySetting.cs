using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.Client;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Whether the main window's close button minimizes to the tray (PLAN.md §7.3): the engine's <c>closeToTray</c>
/// setting. The window has to decide at once, so the app keeps a copy (<c>app.json</c>, on by default) and reads the
/// setting again on every connection. The Settings window (#55) calls <see cref="Set"/> after changing it.
/// </summary>
public sealed partial class CloseToTraySetting
{
    private readonly AppPreferencesStore _preferences;
    private readonly ILogger _logger;

    public CloseToTraySetting(AppPreferencesStore preferences, EngineSession session, ILogger<CloseToTraySetting>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(session);
        _preferences = preferences;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Value = preferences.Load().CloseToTray ?? true;
        session.Connected += (_, client) => LastSync = ReadAsync(client);
    }

    public bool Value { get; private set; }

    /// <summary>The last read from the engine (for tests).</summary>
    public Task LastSync { get; private set; } = Task.CompletedTask;

    /// <summary>Takes a new value (already stored in the engine's settings).</summary>
    public void Set(bool value)
    {
        Value = value;
        _preferences.Update(p => p with { CloseToTray = value });
    }

    private async Task ReadAsync(EngineClient client)
    {
        try
        {
            Set((await client.GetSettingsAsync()).CloseToTray);
        }
        catch (Exception ex) when (ex is HttpRequestException or EngineApiException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            // The copy stays; read again on the next connection.
            LogReadFailed(_logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the close-to-tray setting")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);
}
