using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client.Store;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>A UI language as the picker shows it: in its own language, so it is found whatever the current one is.</summary>
public sealed record LanguageOption(string Code, string NativeName)
{
    /// <summary>The UI languages, by their own names.</summary>
    public static IReadOnlyList<LanguageOption> All { get; } = [new(UiLanguages.Turkish, "Türkçe"), new(UiLanguages.English, "English")];
}

/// <summary>
/// The main window (PLAN.md §7.1, §7.4): the toolbar, the sidebar and queue table (<see cref="Queue"/>), the details
/// pane (<see cref="Details"/>), the queue-block banners, the status bar (engine connection, total speed, yt-dlp
/// version), the "Reconnecting…" banner, and the error panel when the engine cannot be started.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly LanguageSwitcher _languages;
    private readonly IDiagnosticsExporter _diagnostics;
    private readonly IShellLauncher _shell;
    private readonly AppPaths _paths;
    private readonly EngineSupervisorOptions _supervisorOptions;
    private readonly IAddItemsDialog _addDialog;
    private readonly ISettingsWindow _settings;
    private readonly IWatchersWindow? _watchers;
    private readonly AccountService? _account;
    private readonly UpdateService? _updates;

    public MainWindowViewModel(
        EngineSession session,
        LocalizationService localization,
        LanguageSwitcher languages,
        IDiagnosticsExporter diagnostics,
        IShellLauncher shell,
        AppPaths paths,
        QueueViewModel queue,
        ItemDetailsViewModel details,
        IAddItemsDialog addDialog,
        ISettingsWindow settings,
        EngineSupervisorOptions? supervisorOptions = null,
        IWatchersWindow? watchers = null,
        AccountService? account = null,
        UpdateService? updates = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        Queue = queue;
        Details = details;
        Blocks = new BlockBannersViewModel(session, localization, queue.ResumeQueueCommand);
        _addDialog = addDialog;
        _settings = settings;
        _watchers = watchers;
        _account = account;
        if (account is not null)
        {
            account.PropertyChanged += (_, _) => OnPropertyChanged(nameof(AuthMessage));
        }

        _updates = updates;
        if (updates is not null)
        {
            updates.PropertyChanged += (_, _) => RefreshUpdate();
        }

        _session = session;
        _localization = localization;
        _languages = languages;
        _diagnostics = diagnostics;
        _shell = shell;
        _paths = paths;
        _supervisorOptions = supervisorOptions ?? new EngineSupervisorOptions();
        _session.PropertyChanged += (_, _) => Refresh();
        _session.Store.PropertyChanged += OnStorePropertyChanged;
        _localization.LanguageChanged += (_, _) => Refresh();
    }

    public static string Title => AppIdentity.DisplayName;

    public QueueViewModel Queue { get; }

    public ItemDetailsViewModel Details { get; }

    public BlockBannersViewModel Blocks { get; }

    /// <summary>The queue shows while connected, and while reconnecting (as it was last known).</summary>
    public bool ShowMain => Status is EngineConnectionStatus.Connected or EngineConnectionStatus.Reconnecting;

    public bool CanOpenSettings => _settings.IsAvailable;

    /// <summary>The Watchers window needs the engine (its list and commands).</summary>
    public bool CanOpenWatchers => _watchers is not null && IsConnected;

    public IReadOnlyList<LanguageOption> Languages => LanguageOption.All;

    public EngineConnectionStatus Status => _session.Status;

    public bool IsConnected => Status == EngineConnectionStatus.Connected;

    public bool IsStarting => Status == EngineConnectionStatus.Starting;

    /// <summary>Not while an update stops the engine: the app is about to exit.</summary>
    public bool ShowReconnectBanner => Status == EngineConnectionStatus.Reconnecting && _updates?.State != UpdateState.Applying;

    /// <summary>The app update banner (PLAN.md §9): a newer version, its download, or why installing it failed.</summary>
    public bool ShowUpdateBanner => _updates is { AvailableVersion: not null }
        && _updates.State is UpdateState.Available or UpdateState.Downloading or UpdateState.Applying or UpdateState.Failed;

    public string UpdateText => _updates switch
    {
        null => string.Empty,
        { State: UpdateState.Downloading } u => _localization.Format(nameof(Strings.Banner_UpdateDownloading), u.AvailableVersion ?? "?", u.DownloadProgress),
        { State: UpdateState.Applying } => _localization[nameof(Strings.Banner_UpdateApplying)],
        { State: UpdateState.Failed } u => _localization.Format(nameof(Strings.Banner_UpdateFailed), u.AvailableVersion ?? "?"),
        var u => _localization.Format(nameof(Strings.Banner_UpdateAvailable), u.AvailableVersion ?? "?"),
    };

    public bool CanInstallUpdate => _updates?.CanInstall == true;

    public bool ShowErrorPanel => Status == EngineConnectionStatus.Failed;

    public bool CanExportDiagnostics => _diagnostics.IsAvailable;

    /// <summary>The status bar's connection text.</summary>
    public string ConnectionText => _localization[Status switch
    {
        EngineConnectionStatus.Connected => nameof(Strings.Status_Connected),
        EngineConnectionStatus.Reconnecting => nameof(Strings.Status_Reconnecting),
        EngineConnectionStatus.Failed => nameof(Strings.Status_Failed),
        _ => nameof(Strings.Status_Starting),
    }];

    /// <summary>The banner's text while reconnecting: which restart attempt is running, if any.</summary>
    public string ReconnectText => _session.SupervisorStatus is { State: SupervisorState.Starting, IsRestart: true } restart
        ? _localization.Format(nameof(Strings.Banner_Restarting), restart.Attempt, restart.MaxAttempts)
        : _localization[nameof(Strings.Banner_Reconnecting)];

    /// <summary>Why the engine could not be started (the error panel).</summary>
    public string ErrorText => _session.SupervisorStatus switch
    {
        { Failure: EngineFailure.EngineMissing } => _localization.Format(nameof(Strings.Error_EngineMissing), AppIdentity.EngineExecutableName),
        { Failure: EngineFailure.EngineExited, ExitCode: { } code } => _localization.Format(nameof(Strings.Error_EngineExited), code),
        { Failure: EngineFailure.Incompatible } => _localization[nameof(Strings.Error_Incompatible)],
        { Failure: EngineFailure.EngineLost } => _localization[nameof(Strings.Error_EngineLost)],
        _ => _localization.Format(nameof(Strings.Error_StartTimeout), (int)_supervisorOptions.StartTimeout.TotalSeconds),
    };

    /// <summary>The status bar's yt-dlp version; empty until the engine has told it.</summary>
    public string YtDlpText
    {
        get
        {
            if (_session.Store.Info is null)
            {
                return string.Empty;
            }

            var ytDlp = _session.Store.Tools.FirstOrDefault(t => string.Equals(t.Tool, ToolNames.YtDlp, StringComparison.Ordinal));
            return ytDlp is { Installed: true }
                ? _localization.Format(nameof(Strings.Status_YtDlpVersion), ytDlp.Version ?? "?")
                : _localization[nameof(Strings.Status_YtDlpMissing)];
        }
    }

    /// <summary>The status bar shows the YouTube login once the engine has told it.</summary>
    public bool ShowAuth => _account is not null && IsConnected && _session.Store.Auth is not null;

    /// <summary>The status bar's login text.</summary>
    public string AuthText => _account is null ? string.Empty : _localization.Format(nameof(Strings.Status_Auth), _account.StatusText(_session.Store.Auth));

    /// <summary>The status bar's "Log in" link: not logged in, or the login expired.</summary>
    public bool ShowLogInLink => ShowAuth && _session.Store.Auth?.Status is AuthStatus.NotLoggedIn or AuthStatus.Expired;

    /// <summary>How the last login went (the login text's tooltip).</summary>
    public string? AuthMessage => _account?.Message;

    public LanguageOption SelectedLanguage
    {
        get => Languages.FirstOrDefault(l => string.Equals(l.Code, _localization.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
        set
        {
            if (value is not null && !string.Equals(value.Code, _localization.Language, StringComparison.OrdinalIgnoreCase))
            {
                _ = _languages.SwitchAsync(value.Code);
            }
        }
    }

    [RelayCommand]
    private void Retry() => _session.Supervisor.Retry();

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void Add() => _addDialog.Show();

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private void OpenSettings() => _settings.Show();

    [RelayCommand(CanExecute = nameof(CanOpenWatchers))]
    private void OpenWatchers() => _watchers?.Show();

    [RelayCommand]
    private Task LogInAsync() => _account?.LogInAsync() ?? Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private Task InstallUpdateAsync() => _updates?.InstallAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private void OpenLogs() => _shell.OpenFolder(_paths.LogsDir);

    [RelayCommand(CanExecute = nameof(CanExportDiagnostics))]
    private Task ExportDiagnosticsAsync() => _diagnostics.ExportAsync();

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EngineStore.Tools) or nameof(EngineStore.Info))
        {
            OnPropertyChanged(nameof(YtDlpText));
        }

        if (e.PropertyName is nameof(EngineStore.Auth) or nameof(EngineStore.Info))
        {
            OnPropertyChanged(nameof(ShowAuth));
            OnPropertyChanged(nameof(AuthText));
            OnPropertyChanged(nameof(ShowLogInLink));
        }
    }

    /// <summary>Every derived text changes with the status and the language.</summary>
    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        AddCommand.NotifyCanExecuteChanged();
        OpenWatchersCommand.NotifyCanExecuteChanged();
        InstallUpdateCommand.NotifyCanExecuteChanged();
    }

    private void RefreshUpdate()
    {
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(UpdateText));
        OnPropertyChanged(nameof(CanInstallUpdate));
        OnPropertyChanged(nameof(ShowReconnectBanner));
        InstallUpdateCommand.NotifyCanExecuteChanged();
    }
}
