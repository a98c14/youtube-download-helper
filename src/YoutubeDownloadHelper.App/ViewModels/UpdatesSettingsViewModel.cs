using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Client.Store;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// Updates (PLAN.md §7.2, §9, §5.6): the app version with Check now (and Restart to update), the tools' versions with
/// a check for tool updates, yt-dlp's channel (saved with OK/Apply like the other settings) and Roll back yt-dlp. The
/// checks and the rollback act at once.
/// </summary>
public sealed partial class UpdatesSettingsViewModel : SettingsPageViewModel, IDisposable
{
    private readonly SettingsServices _services;
    private readonly UpdateService _updates;
    private SettingsInfo? _loaded;
    private ToolList? _toolList;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStable))]
    private bool _isNightly;

    [ObservableProperty]
    private IReadOnlyList<ToolRow> _tools = [];

    [ObservableProperty]
    private string? _toolsMessage;

    [ObservableProperty]
    private bool _toolsMessageIsError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckToolsCommand), nameof(RollbackCommand))]
    private bool _isToolBusy;

    public UpdatesSettingsViewModel(SettingsServices services)
        : base(services.Localization, nameof(Strings.Settings_Updates))
    {
        _services = services;
        _updates = services.Updates;
        _updates.PropertyChanged += OnUpdatesPropertyChanged;
        _services.Session.Store.PropertyChanged += OnStorePropertyChanged;
    }

    /// <summary>The Stable radio button: the opposite of <see cref="IsNightly"/>.</summary>
    public bool IsStable
    {
        get => !IsNightly;
        set => IsNightly = !value;
    }

    public string AppVersion => _updates.CurrentVersion ?? Localization[nameof(Strings.Updates_DevBuild)];

    /// <summary>Where the app update stands; null when there is nothing to say (not checked yet).</summary>
    public string? AppStatus => _updates.State switch
    {
        UpdateState.Disabled => Localization[nameof(Strings.Updates_Disabled)],
        UpdateState.Checking => Localization[nameof(Strings.Updates_Checking)],
        UpdateState.UpToDate => Localization[nameof(Strings.Updates_UpToDate)],
        UpdateState.Available => Localization.Format(nameof(Strings.Banner_UpdateAvailable), _updates.AvailableVersion ?? "?"),
        UpdateState.Downloading => Localization.Format(nameof(Strings.Banner_UpdateDownloading), _updates.AvailableVersion ?? "?", _updates.DownloadProgress),
        UpdateState.Applying => Localization[nameof(Strings.Banner_UpdateApplying)],
        UpdateState.Failed when _updates.Failure == UpdateFailure.Check => Localization[nameof(Strings.Updates_CheckFailed)],
        UpdateState.Failed => Localization.Format(nameof(Strings.Banner_UpdateFailed), _updates.AvailableVersion ?? "?"),
        _ => null,
    };

    public bool AppStatusIsError => _updates.State == UpdateState.Failed;

    public bool CanCheckApp => _updates.State is UpdateState.Idle or UpdateState.UpToDate or UpdateState.Available or UpdateState.Failed;

    public bool CanInstallApp => _updates.CanInstall;

    /// <summary>yt-dlp's previous version when it can be rolled back to; null otherwise.</summary>
    public string? RollbackVersion =>
        _toolList?.Tools.FirstOrDefault(t => t.Tool == ToolNames.YtDlp) is { Managed: true, PreviousVersion: { } previous } ? previous : null;

    public bool CanRollback => RollbackVersion is not null && !IsToolBusy;

    public bool CanCheckTools => !IsToolBusy;

    public override void Load(SettingsInfo settings, EngineClient client)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _loaded = settings;
        IsNightly = settings.YtDlpChannel == YtDlpChannel.Nightly;
        _ = RefreshToolsAsync();
    }

    public override SettingsPatch AddChanges(SettingsPatch patch)
    {
        var channel = IsNightly ? YtDlpChannel.Nightly : YtDlpChannel.Stable;
        return _loaded is null || channel == _loaded.YtDlpChannel ? patch : patch with { YtDlpChannel = channel };
    }

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(AppVersion));
        OnPropertyChanged(nameof(AppStatus));
        MakeRows();
    }

    /// <summary>Reads the tools (<c>GET /tools</c>) again; keeps the list when the engine does not answer.</summary>
    public async Task RefreshToolsAsync()
    {
        if (_services.Session.Store.Client is not { } client)
        {
            return;
        }

        try
        {
            _toolList = await client.GetToolsAsync();
            MakeRows();
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            ShowToolsProblem(ex);
        }
    }

    public void Dispose()
    {
        _updates.PropertyChanged -= OnUpdatesPropertyChanged;
        _services.Session.Store.PropertyChanged -= OnStorePropertyChanged;
    }

    [RelayCommand(CanExecute = nameof(CanCheckApp))]
    private Task CheckAppAsync() => _updates.CheckNowAsync();

    [RelayCommand(CanExecute = nameof(CanInstallApp))]
    private Task InstallAppAsync() => _updates.InstallAsync();

    [RelayCommand(CanExecute = nameof(CanCheckTools))]
    private async Task CheckToolsAsync()
    {
        if (_services.Session.Store.Client is not { } client)
        {
            ShowToolsMessage(Localization[nameof(Strings.Notice_EngineUnreachable)], isError: true);
            return;
        }

        IsToolBusy = true;
        try
        {
            // The engine answers at once; tools.changed (and with it a new list) follows when the check is done.
            await client.CheckToolsAsync();
            ShowToolsMessage(Localization[nameof(Strings.Updates_ToolsChecking)], isError: false);
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            ShowToolsProblem(ex);
        }
        finally
        {
            IsToolBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRollback))]
    private async Task RollbackAsync()
    {
        var current = _toolList?.Tools.FirstOrDefault(t => t.Tool == ToolNames.YtDlp)?.Version ?? "?";
        if (RollbackVersion is not { } previous
            || !_services.Prompts.Confirm(Localization[nameof(Strings.Updates_Rollback)], Localization.Format(nameof(Strings.Updates_ConfirmRollback), current, previous)))
        {
            return;
        }

        if (_services.Session.Store.Client is not { } client)
        {
            ShowToolsMessage(Localization[nameof(Strings.Notice_EngineUnreachable)], isError: true);
            return;
        }

        IsToolBusy = true;
        try
        {
            await client.RollbackToolAsync(ToolNames.YtDlp);
            ShowToolsMessage(Localization.Format(nameof(Strings.Updates_RolledBack), previous), isError: false);
            await RefreshToolsAsync();
        }
        catch (Exception ex) when (IsEngineProblem(ex))
        {
            ShowToolsProblem(ex);
        }
        finally
        {
            IsToolBusy = false;
        }
    }

    partial void OnIsToolBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRollback));
        OnPropertyChanged(nameof(CanCheckTools));
    }

    private static bool IsEngineProblem(Exception ex) =>
        ex is EngineApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException;

    private void ShowToolsProblem(Exception ex) => ShowToolsMessage(
        ex is EngineApiException api ? Localization.Localize(api.Error) : Localization[nameof(Strings.Notice_EngineUnreachable)],
        isError: true);

    private void ShowToolsMessage(string message, bool isError)
    {
        ToolsMessage = message;
        ToolsMessageIsError = isError;
    }

    private void MakeRows()
    {
        Tools = _toolList is null ? [] : [.. _toolList.Tools.Select(MakeRow)];
        OnPropertyChanged(nameof(RollbackVersion));
        OnPropertyChanged(nameof(CanRollback));
        RollbackCommand.NotifyCanExecuteChanged();
    }

    private ToolRow MakeRow(ToolDetails tool)
    {
        var details = new List<string>();
        if (tool.Channel is { } channel)
        {
            details.Add(Localization[channel == YtDlpChannel.Nightly ? nameof(Strings.Updates_Nightly) : nameof(Strings.Updates_Stable)]);
        }

        if (!tool.Managed)
        {
            details.Add(Localization[nameof(Strings.Updates_NotManaged)]);
        }

        if (tool.PreviousVersion is { } previous)
        {
            details.Add(Localization.Format(nameof(Strings.Updates_PreviousVersion), previous));
        }

        if (tool.LastCheck is { } lastCheck)
        {
            var local = TimeZoneInfo.ConvertTime(lastCheck, _services.Time.LocalTimeZone);
            details.Add(Localization.Format(nameof(Strings.Updates_LastCheck), local.ToString("g", Localization.Culture)));
        }

        var version = tool.Installed && tool.Version is { } v ? v : Localization[nameof(Strings.Updates_NotInstalled)];
        return new ToolRow(tool.Tool, version, string.Join(" · ", details));
    }

    private void OnUpdatesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(AppVersion));
        OnPropertyChanged(nameof(AppStatus));
        OnPropertyChanged(nameof(AppStatusIsError));
        OnPropertyChanged(nameof(CanCheckApp));
        OnPropertyChanged(nameof(CanInstallApp));
        CheckAppCommand.NotifyCanExecuteChanged();
        InstallAppCommand.NotifyCanExecuteChanged();
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // tools.changed: a check, an install or a rollback finished.
        if (e.PropertyName is nameof(EngineStore.Tools))
        {
            _ = RefreshToolsAsync();
        }
    }
}

/// <summary>One tool on the Updates page: its name, version (or "not installed") and details (channel, previous version, last check).</summary>
public sealed record ToolRow(string Name, string Version, string Details);
