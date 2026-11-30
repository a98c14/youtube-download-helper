using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Keeps the UI language in step with the engine's <c>uiLanguage</c> setting (PLAN.md §7.5). At start-up the app shows
/// the language it last used (<c>app.json</c>, Turkish on first run); once connected, the engine's setting wins. A
/// switch in the app applies at once, is saved locally, and is sent to the engine (on the next connection when there is
/// none now).
/// </summary>
public sealed partial class LanguageSwitcher
{
    private readonly LocalizationService _localization;
    private readonly AppPreferencesStore _preferences;
    private readonly EngineSession _session;
    private readonly ILogger _logger;
    private string? _unsent;
    private int _version;

    public LanguageSwitcher(
        LocalizationService localization,
        AppPreferencesStore preferences,
        EngineSession session,
        ILogger<LanguageSwitcher>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(session);
        _localization = localization;
        _preferences = preferences;
        _session = session;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _localization.SetLanguage(_preferences.Load().UiLanguage);
        _session.Connected += (_, client) => _ = SyncAsync(client);
    }

    /// <summary>The last sync with the engine (for tests).</summary>
    public Task LastSync { get; private set; } = Task.CompletedTask;

    /// <summary>Switches the UI language and stores it in the engine's settings.</summary>
    public async Task SwitchAsync(string language)
    {
        if (!LocalizationService.IsSupported(language) || string.Equals(language, _localization.Language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _version++;
        _localization.SetLanguage(language);
        _preferences.Update(p => p with { UiLanguage = _localization.Language });
        _unsent = _localization.Language;
        if (_session.Store.Client is { } client)
        {
            await SendAsync(client);
        }
    }

    private Task SyncAsync(EngineClient client) => LastSync = _unsent is null ? ReadAsync(client) : SendAsync(client);

    private async Task SendAsync(EngineClient client)
    {
        var language = _unsent;
        if (language is null)
        {
            return;
        }

        try
        {
            await client.PatchSettingsAsync(new SettingsPatch(UiLanguage: language));
            if (string.Equals(_unsent, language, StringComparison.Ordinal))
            {
                _unsent = null;
            }
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            // Sent on the next connection.
            LogSyncFailed(_logger, ex);
        }
    }

    private async Task ReadAsync(EngineClient client)
    {
        var version = _version;
        try
        {
            var settings = await client.GetSettingsAsync();

            // A switch in the app while the settings were on their way wins.
            if (version == _version && _unsent is null && _localization.SetLanguage(settings.UiLanguage))
            {
                _preferences.Update(p => p with { UiLanguage = _localization.Language });
            }
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            LogSyncFailed(_logger, ex);
        }
    }

    private static bool IsEngineProblem(Exception ex) =>
        ex is HttpRequestException or EngineApiException or OperationCanceledException or JsonException or ObjectDisposedException;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not sync the UI language with the engine")]
    private static partial void LogSyncFailed(ILogger logger, Exception exception);
}
