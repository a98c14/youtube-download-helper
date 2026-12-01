using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Client.Events;
using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>The first page (PLAN.md §7.5): the UI language, switched live as soon as it is picked.</summary>
public sealed partial class LanguagePageViewModel : FirstRunPageViewModel
{
    private readonly FirstRunServices _services;

    [ObservableProperty]
    private LanguageOption _selectedLanguage;

    public LanguagePageViewModel(FirstRunServices services)
        : base(services.Localization, nameof(Strings.FirstRun_Language))
    {
        _services = services;
        _selectedLanguage = Languages.FirstOrDefault(l => string.Equals(l.Code, Localization.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
    }

    public IReadOnlyList<LanguageOption> Languages => LanguageOption.All;

    /// <summary>The last switch (for tests).</summary>
    public Task LastSwitch { get; private set; } = Task.CompletedTask;

    partial void OnSelectedLanguageChanged(LanguageOption value) => LastSwitch = _services.Languages.SwitchAsync(value.Code);
}

/// <summary>What the app does, in two sentences.</summary>
public sealed class WelcomePageViewModel(FirstRunServices services)
    : FirstRunPageViewModel(services.Localization, nameof(Strings.FirstRun_Welcome));

/// <summary>The download folder: the engine's setting, saved on Next when it changed.</summary>
public sealed partial class FolderPageViewModel : FirstRunPageViewModel, IDisposable
{
    private readonly FirstRunServices _services;
    private string? _loadedFolder;

    [ObservableProperty]
    private string _downloadFolder = string.Empty;

    public FolderPageViewModel(FirstRunServices services)
        : base(services.Localization, nameof(Strings.FirstRun_Folder))
    {
        _services = services;
        _services.Session.Connected += OnConnected;
    }

    /// <summary>The folder can be kept as the engine has it.</summary>
    public override bool CanSkip => true;

    /// <summary>Whether the engine's setting was read.</summary>
    public bool IsLoaded => _loadedFolder is not null;

    /// <summary>The last read of the engine's settings (for tests).</summary>
    public Task LastLoad { get; private set; } = Task.CompletedTask;

    public override void Enter()
    {
        if (!IsLoaded && _services.Session.Store.Client is { } client)
        {
            LastLoad = LoadAsync(client);
        }
    }

    public override async Task<bool> LeaveAsync()
    {
        var folder = DownloadFolder.Trim();
        if (folder.Length == 0 || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(folder))
        {
            Report(IsLoaded ? Localization[nameof(Strings.Settings_InvalidFolder)] : Localization[nameof(Strings.Notice_EngineUnreachable)], isError: true);
            return false;
        }

        if (string.Equals(folder, _loadedFolder, StringComparison.Ordinal))
        {
            Report(null, isError: false);
            return true;
        }

        if (_services.Session.Store.Client is not { } client)
        {
            Report(Localization[nameof(Strings.Notice_EngineUnreachable)], isError: true);
            return false;
        }

        try
        {
            var saved = await client.PatchSettingsAsync(new SettingsPatch(DownloadFolder: folder));
            _loadedFolder = saved.DownloadFolder;
            DownloadFolder = saved.DownloadFolder;
            Report(null, isError: false);
            return true;
        }
        catch (Exception ex) when (FirstRunErrors.IsEngineProblem(ex))
        {
            Report(FirstRunErrors.Describe(Localization, ex), isError: true);
            return false;
        }
    }

    public void Dispose() => _services.Session.Connected -= OnConnected;

    [RelayCommand]
    private void Browse()
    {
        if (_services.Prompts.PickFolder(DownloadFolder) is { } folder)
        {
            DownloadFolder = folder;
        }
    }

    private void OnConnected(object? sender, EngineClient client)
    {
        if (!IsLoaded)
        {
            LastLoad = LoadAsync(client);
        }
    }

    private async Task LoadAsync(EngineClient client)
    {
        try
        {
            var settings = await client.GetSettingsAsync();
            var typed = DownloadFolder.Trim();

            // A folder the user typed while the settings were on their way wins.
            if (typed.Length == 0)
            {
                DownloadFolder = settings.DownloadFolder;
            }

            _loadedFolder = settings.DownloadFolder;
            OnPropertyChanged(nameof(IsLoaded));
            if (Message is not null && !MessageIsError)
            {
                Report(null, isError: false);
            }
        }
        catch (Exception ex) when (FirstRunErrors.IsEngineProblem(ex))
        {
            Report(FirstRunErrors.Describe(Localization, ex), isError: true);
        }
    }
}

/// <summary>
/// The tools (PLAN.md §5.6): the engine installs them on its own at its first start; this page shows each one's
/// progress live (<c>tool.install</c> events) and its version once installed (<c>tools.changed</c>). Next is always
/// allowed: the installs go on in the background. Try again asks the engine to check every tool again.
/// </summary>
public sealed partial class ToolsPageViewModel : FirstRunPageViewModel, IDisposable
{
    private static readonly string[] Order = [ToolNames.YtDlp, ToolNames.Deno, ToolNames.Ffmpeg];

    private readonly FirstRunServices _services;
    private readonly Dictionary<string, ToolInstallData> _installs = new(StringComparer.Ordinal);

    [ObservableProperty]
    private IReadOnlyList<ToolProgressRow> _tools = [];

    [ObservableProperty]
    private bool _isReady;

    [ObservableProperty]
    private string _summary = string.Empty;

    public ToolsPageViewModel(FirstRunServices services)
        : base(services.Localization, nameof(Strings.FirstRun_Tools))
    {
        _services = services;
        _services.Session.Store.PropertyChanged += OnStorePropertyChanged;
        _services.Session.Store.EventReceived += OnEventReceived;
        MakeRows();
    }

    public override void Enter() => MakeRows();

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        MakeRows();
    }

    public void Dispose()
    {
        _services.Session.Store.PropertyChanged -= OnStorePropertyChanged;
        _services.Session.Store.EventReceived -= OnEventReceived;
    }

    /// <summary><c>POST /tools/check</c>: installs what is missing and retries what failed.</summary>
    [RelayCommand]
    private async Task RetryAsync()
    {
        if (_services.Session.Store.Client is not { } client)
        {
            Report(Localization[nameof(Strings.Notice_EngineUnreachable)], isError: true);
            return;
        }

        try
        {
            await client.CheckToolsAsync();
            lock (_installs)
            {
                foreach (var failed in _installs.Where(p => p.Value.Status == ToolInstallStatus.Failed).Select(p => p.Key).ToList())
                {
                    _installs.Remove(failed);
                }
            }

            Report(null, isError: false);
            MakeRows();
        }
        catch (Exception ex) when (FirstRunErrors.IsEngineProblem(ex))
        {
            Report(FirstRunErrors.Describe(Localization, ex), isError: true);
        }
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Client.Store.EngineStore.Tools) or nameof(Client.Store.EngineStore.ToolsReady))
        {
            MakeRows();
        }
    }

    private void OnEventReceived(object? sender, ServerEvent e)
    {
        if (string.Equals(e.Type, EventTypes.ToolsChanged, StringComparison.Ordinal))
        {
            // An install that worked ends with tools.changed; a failure stays until the next attempt.
            lock (_installs)
            {
                foreach (var done in _installs.Where(p => p.Value.Status != ToolInstallStatus.Failed).Select(p => p.Key).ToList())
                {
                    _installs.Remove(done);
                }
            }
        }
        else if (string.Equals(e.Type, EventTypes.ToolInstall, StringComparison.Ordinal))
        {
            ToolInstallData install;
            try
            {
                install = e.GetData<ToolInstallData>();
            }
            catch (JsonException)
            {
                return;
            }

            lock (_installs)
            {
                _installs[install.Tool] = install;
            }
        }
        else
        {
            return;
        }

        MakeRows();
    }

    private void MakeRows()
    {
        var store = _services.Session.Store;
        var tools = store.Tools;
        Dictionary<string, ToolInstallData> installs;
        lock (_installs)
        {
            installs = new Dictionary<string, ToolInstallData>(_installs, StringComparer.Ordinal);
        }

        Tools = [.. Order.Select(name => Row(name, tools.FirstOrDefault(t => string.Equals(t.Tool, name, StringComparison.Ordinal)), installs.GetValueOrDefault(name)))];
        IsReady = store.Client is not null && store.ToolsReady && tools.Count > 0;
        Summary = IsReady
            ? Localization[nameof(Strings.FirstRun_ToolsReady)]
            : Localization[nameof(Strings.FirstRun_ToolsPending)];
    }

    private ToolProgressRow Row(string name, ToolInfo? tool, ToolInstallData? install)
    {
        var display = name switch
        {
            ToolNames.YtDlp => "yt-dlp",
            ToolNames.Deno => "Deno",
            _ => "FFmpeg",
        };

        if (install is not null)
        {
            var percent = install is { BytesReceived: { } received, TotalBytes: > 0 and var total }
                ? (double?)Math.Clamp(received * 100.0 / total, 0, 100)
                : null;
            var status = install.Status switch
            {
                ToolInstallStatus.Downloading when percent is { } p =>
                    Localization.Format(nameof(Strings.FirstRun_ToolDownloading), Math.Floor(p).ToString("0", Localization.Culture)),
                ToolInstallStatus.Downloading => Localization[nameof(Strings.FirstRun_ToolDownloadingNoSize)],
                ToolInstallStatus.Verifying => Localization[nameof(Strings.FirstRun_ToolVerifying)],
                ToolInstallStatus.Extracting => Localization[nameof(Strings.FirstRun_ToolExtracting)],
                ToolInstallStatus.Testing => Localization[nameof(Strings.FirstRun_ToolTesting)],
                ToolInstallStatus.Switching => Localization[nameof(Strings.FirstRun_ToolSwitching)],
                _ => install.Error is { } error ? Localization.Localize(error) : Localization[nameof(Strings.FirstRun_ToolFailed)],
            };
            return new ToolProgressRow(name, display, status, install.Status == ToolInstallStatus.Downloading ? percent : null,
                IsBusy: install.Status != ToolInstallStatus.Failed, IsFailed: install.Status == ToolInstallStatus.Failed, IsInstalled: tool?.Installed == true);
        }

        return tool is { Installed: true }
            ? new ToolProgressRow(name, display, Localization.Format(nameof(Strings.FirstRun_ToolInstalled), tool.Version ?? "?"), null, IsBusy: false, IsFailed: false, IsInstalled: true)
            : new ToolProgressRow(name, display, Localization[nameof(Strings.FirstRun_ToolWaiting)], null, IsBusy: true, IsFailed: false, IsInstalled: false);
    }
}

/// <summary>One tool on the wizard's tools page.</summary>
/// <param name="Tool">One of <see cref="ToolNames"/>.</param>
/// <param name="Name">How the tool is shown.</param>
/// <param name="Status">Where its install is, or its version.</param>
/// <param name="Percent">The download's progress, when its size is known.</param>
/// <param name="IsBusy">An install is running or waiting (an indeterminate bar when there is no <paramref name="Percent"/>).</param>
/// <param name="IsFailed">The last install failed.</param>
/// <param name="IsInstalled">A working version is installed.</param>
public sealed record ToolProgressRow(string Tool, string Name, string Status, double? Percent, bool IsBusy, bool IsFailed, bool IsInstalled)
{
    public bool HasPercent => Percent is not null;

    public double PercentValue => Percent ?? 0;
}

/// <summary>
/// The YouTube login (PLAN.md §5.7), optional: needed for members-only videos and Premium. Log in first installs the
/// WebView2 runtime when it is missing (PLAN.md §9, Microsoft's Evergreen bootstrapper), then opens the login window.
/// </summary>
public sealed partial class LoginPageViewModel : FirstRunPageViewModel, IDisposable
{
    private readonly FirstRunServices _services;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LogInCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _runtimeMissing;

    public LoginPageViewModel(FirstRunServices services)
        : base(services.Localization, nameof(Strings.FirstRun_Login))
    {
        _services = services;
        _services.Session.Store.PropertyChanged += OnStorePropertyChanged;
    }

    public override bool CanSkip => true;

    public bool IsLoggedIn => _services.Session.Store.Auth?.Status == AuthStatus.Valid;

    public string StatusText => _services.Account.StatusText(_services.Session.Store.Auth);

    public override void Enter() => RuntimeMissing = !_services.WebView2.IsInstalled;

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(StatusText));
    }

    public void Dispose() => _services.Session.Store.PropertyChanged -= OnStorePropertyChanged;

    private bool CanLogIn() => !IsBusy;

    /// <summary>Installs the WebView2 runtime when needed, then logs in through the login window.</summary>
    [RelayCommand(CanExecute = nameof(CanLogIn))]
    private async Task LogInAsync()
    {
        IsBusy = true;
        try
        {
            if (!_services.WebView2.IsInstalled)
            {
                Report(Localization[nameof(Strings.FirstRun_RuntimeInstalling)], isError: false);
                var outcome = await _services.WebView2.InstallAsync();
                RuntimeMissing = !_services.WebView2.IsInstalled;
                if (outcome != WebView2InstallOutcome.Installed || RuntimeMissing)
                {
                    Report(Localization[outcome == WebView2InstallOutcome.DownloadFailed
                        ? nameof(Strings.FirstRun_RuntimeDownloadFailed)
                        : nameof(Strings.FirstRun_RuntimeInstallFailed)], isError: true);
                    return;
                }
            }

            Report(null, isError: false);
            await _services.Account.LogInAsync();
            Report(_services.Account.Message, _services.Account.Failed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Client.Store.EngineStore.Auth))
        {
            OnPropertyChanged(nameof(IsLoggedIn));
            OnPropertyChanged(nameof(StatusText));
        }
    }
}

/// <summary>Start with Windows (PLAN.md §9): on by default, so watchers run; applied on Next.</summary>
public sealed partial class AutostartPageViewModel : FirstRunPageViewModel
{
    private readonly FirstRunServices _services;

    [ObservableProperty]
    private bool _startWithWindows = true;

    public AutostartPageViewModel(FirstRunServices services)
        : base(services.Localization, nameof(Strings.FirstRun_Autostart))
    {
        _services = services;
    }

    public override bool CanSkip => true;

    public override Task<bool> LeaveAsync()
    {
        if (StartWithWindows == _services.Autostart.IsEnabled || _services.Autostart.Set(StartWithWindows))
        {
            Report(null, isError: false);
            return Task.FromResult(true);
        }

        Report(Localization[nameof(Strings.Settings_AutostartFailed)], isError: true);
        return Task.FromResult(false);
    }
}

/// <summary>The last page: how to add a download, and a note while the tools are still installing.</summary>
public sealed class DonePageViewModel(FirstRunServices services)
    : FirstRunPageViewModel(services.Localization, nameof(Strings.FirstRun_Done))
{
    public bool ToolsPending => !services.Session.Store.ToolsReady;

    public override void Enter() => OnPropertyChanged(nameof(ToolsPending));
}

internal static class FirstRunErrors
{
    public static bool IsEngineProblem(Exception ex) =>
        ex is EngineApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException;

    public static string Describe(LocalizationService localization, Exception ex) => ex is EngineApiException api
        ? localization.Localize(api.Error)
        : localization[nameof(Strings.Notice_EngineUnreachable)];
}
