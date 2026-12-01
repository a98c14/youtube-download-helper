using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The YouTube login from the app's side (PLAN.md §5.7): log in through the login window, import a <c>cookies.txt</c>,
/// log out. Settings → Account, the status bar's "Log in" link and the "login expired" toast
/// (<see cref="AppEvents.LoginRequested"/>) all come here. The login status itself is the store's
/// <see cref="Client.Store.EngineStore.Auth"/>, which <c>auth.changed</c> keeps current.
/// </summary>
public sealed partial class AccountService : ObservableObject
{
    private readonly EngineSession _session;
    private readonly IBrowserLogin _browser;
    private readonly LocalizationService _localization;
    private readonly ILogger _logger;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>How the last login, import or log out went; null while one runs.</summary>
    [ObservableProperty]
    private string? _message;

    /// <summary>Whether <see cref="Message"/> reports a failure.</summary>
    [ObservableProperty]
    private bool _failed;

    private Task<bool>? _login;

    public AccountService(
        EngineSession session,
        IBrowserLogin browser,
        LocalizationService localization,
        AppEvents? events = null,
        ILogger<AccountService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(localization);
        _session = session;
        _browser = browser;
        _localization = localization;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        if (events is not null)
        {
            events.LoginRequested += (_, _) => _ = LogInAsync();
        }
    }

    /// <summary>
    /// Opens the login window and stores the cookies it read; true once the engine has them. While a login runs,
    /// another call brings its window to the front and waits for it.
    /// </summary>
    public Task<bool> LogInAsync()
    {
        if (_login is { IsCompleted: false } running)
        {
            _ = _browser.SignInAsync();
            return running;
        }

        return _login = RunLogInAsync();
    }

    /// <summary>Stores the cookies of a Netscape <c>cookies.txt</c>; true once the engine has them.</summary>
    public Task<bool> ImportAsync(string netscape)
    {
        ArgumentNullException.ThrowIfNull(netscape);
        return RunAsync(async client =>
        {
            var response = await client.SetCookiesAsync(new SetCookiesRequest(Netscape: netscape));
            return response.SkippedLines.Count == 0
                ? _localization.Format(nameof(Strings.Account_Imported), response.Stored)
                : _localization.Format(nameof(Strings.Account_ImportedSkipped), response.Stored, string.Join(", ", response.SkippedLines.Select(l => l.ToString(CultureInfo.InvariantCulture))));
        });
    }

    /// <summary>Reads a <c>cookies.txt</c> and imports it (<see cref="ImportAsync"/>).</summary>
    public async Task<bool> ImportFileAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string text;
        try
        {
            text = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Report(_localization.Format(nameof(Strings.Account_ReadFailed), ex.Message), failed: true);
            return false;
        }

        return await ImportAsync(text);
    }

    /// <summary>The login status as Settings → Account and the status bar show it.</summary>
    public string StatusText(AuthInfo? auth) => auth switch
    {
        null => _localization[nameof(Strings.Notice_EngineUnreachable)],
        { Status: AuthStatus.Valid, Account: { Length: > 0 } account } => _localization.Format(nameof(Strings.AuthStatus_ValidAs), account),
        { Status: AuthStatus.Valid } => _localization[nameof(Strings.AuthStatus_Valid)],
        { Status: AuthStatus.Expired } => _localization[nameof(Strings.AuthStatus_Expired)],
        { Status: AuthStatus.Unknown } => _localization[nameof(Strings.AuthStatus_Unknown)],
        _ => _localization[nameof(Strings.AuthStatus_NotLoggedIn)],
    };

    /// <summary>Deletes the stored cookies (<c>DELETE /auth/cookies</c>) and then the WebView2 profile.</summary>
    public Task<bool> LogOutAsync() => RunAsync(async client =>
    {
        await client.LogOutAsync();
        if (!await _browser.DeleteProfileAsync())
        {
            _logger.LogWarning("Logged out, but the WebView2 profile could not be deleted.");
            return null;
        }

        return _localization[nameof(Strings.Account_LoggedOut)];
    }, failureWhenNull: nameof(Strings.Account_ProfileNotDeleted));

    private async Task<bool> RunLogInAsync()
    {
        if (_session.Store.Client is null)
        {
            Report(_localization[nameof(Strings.Notice_EngineUnreachable)], failed: true);
            return false;
        }

        IsBusy = true;
        Message = null;
        BrowserLoginResult result;
        try
        {
            result = await _browser.SignInAsync();
        }
        finally
        {
            IsBusy = false;
        }

        switch (result.Outcome)
        {
            case BrowserLoginOutcome.SignedIn:
                return await RunAsync(async client =>
                {
                    await client.SetCookiesAsync(new SetCookiesRequest(Cookies: result.Cookies));
                    return _localization[nameof(Strings.Account_LoggedIn)];
                });
            case BrowserLoginOutcome.ImportFile when result.ImportPath is { } path:
                return await ImportFileAsync(path);
            case BrowserLoginOutcome.RuntimeMissing:
                Report(_localization[nameof(Strings.Account_RuntimeMissing)], failed: true);
                return false;
            case BrowserLoginOutcome.Failed:
                _logger.LogWarning("The login window failed: {Error}", result.Error);
                Report(_localization[nameof(Strings.Account_LoginFailed)], failed: true);
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// Runs an engine call with the busy flag; its text (or <paramref name="failureWhenNull"/>'s when it returns null) or
    /// the engine's error becomes <see cref="Message"/>.
    /// </summary>
    private async Task<bool> RunAsync(Func<EngineClient, Task<string?>> action, string? failureWhenNull = null)
    {
        if (_session.Store.Client is not { } client)
        {
            Report(_localization[nameof(Strings.Notice_EngineUnreachable)], failed: true);
            return false;
        }

        IsBusy = true;
        Message = null;
        try
        {
            var text = await action(client);
            if (text is null && failureWhenNull is not null)
            {
                Report(_localization[failureWhenNull], failed: true);
                return false;
            }

            Report(text, failed: false);
            return true;
        }
        catch (Exception ex) when (ex is EngineApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            Report(ex is EngineApiException api ? _localization.Localize(api.Error) : _localization[nameof(Strings.Notice_EngineUnreachable)], failed: true);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Report(string? message, bool failed)
    {
        Failed = failed;
        Message = message;
    }
}
