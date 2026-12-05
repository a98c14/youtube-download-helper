using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// General: the download folder, start with Windows, close-to-tray, keep downloading after Exit, and the UI language
/// (switched live on save).
/// </summary>
public sealed partial class GeneralSettingsViewModel : SettingsPageViewModel
{
    private readonly SettingsServices _services;
    private SettingsInfo? _loaded;
    private bool _loadedAutostart;

    [ObservableProperty]
    private string _downloadFolder = string.Empty;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _closeToTray;

    [ObservableProperty]
    private bool _keepDownloadingAfterExit;

    [ObservableProperty]
    private LanguageOption _selectedLanguage;

    public GeneralSettingsViewModel(SettingsServices services)
        : base(services.Localization, nameof(Strings.Settings_General))
    {
        _services = services;
        _selectedLanguage = Languages[0];
    }

    public IReadOnlyList<LanguageOption> Languages => LanguageOption.All;

    public override void Load(SettingsInfo settings, EngineClient client)
    {
        _loaded = settings;
        DownloadFolder = settings.DownloadFolder;
        CloseToTray = settings.CloseToTray;
        KeepDownloadingAfterExit = settings.KeepDownloadingAfterExit;

        // The language the app shows: a switch not sent to the engine yet wins over its setting.
        SelectedLanguage = Languages.FirstOrDefault(l => string.Equals(l.Code, Localization.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
        _loadedAutostart = StartWithWindows = _services.Autostart.IsEnabled;
    }

    public override string? Validate()
    {
        var folder = DownloadFolder.Trim();
        return folder.Length == 0 || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(folder)
            ? Localization[nameof(Strings.Settings_InvalidFolder)]
            : null;
    }

    public override SettingsPatch AddChanges(SettingsPatch patch)
    {
        if (_loaded is not { } loaded)
        {
            return patch;
        }

        var folder = DownloadFolder.Trim();
        return patch with
        {
            DownloadFolder = string.Equals(folder, loaded.DownloadFolder, StringComparison.Ordinal) ? null : folder,
            CloseToTray = CloseToTray == loaded.CloseToTray ? null : CloseToTray,
            KeepDownloadingAfterExit = KeepDownloadingAfterExit == loaded.KeepDownloadingAfterExit ? null : KeepDownloadingAfterExit,
        };
    }

    public override async Task<string?> ApplyAsync(SettingsInfo saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        _services.CloseToTray.Set(saved.CloseToTray);

        // LanguageSwitcher stores the language in the engine itself (later, when it is not reachable now).
        await _services.Languages.SwitchAsync(SelectedLanguage.Code);
        return StartWithWindows == _loadedAutostart || _services.Autostart.Set(StartWithWindows)
            ? null
            : Localization[nameof(Strings.Settings_AutostartFailed)];
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_services.Prompts.PickFolder(DownloadFolder) is { } folder)
        {
            DownloadFolder = folder;
        }
    }
}

/// <summary>Downloads: the default preset, a preview of where a download goes with it, and "Save a transcript" (PLAN.md §5.8).</summary>
public sealed partial class DownloadsSettingsViewModel : SettingsPageViewModel
{
    private static readonly string[] PresetOrder = [PresetIds.Best, PresetIds.P1080, PresetIds.P720, PresetIds.AudioM4a, PresetIds.AudioMp3];

    private readonly SettingsServices _services;
    private readonly GeneralSettingsViewModel _general;
    private SettingsInfo? _loaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilenamePreview))]
    private PresetOption? _selectedPreset;

    [ObservableProperty]
    private IReadOnlyList<PresetOption> _presets = [];

    /// <summary>The <c>saveTranscript</c> setting: the default of "Save a transcript" in the Add dialog and watcher editor.</summary>
    [ObservableProperty]
    private bool _saveTranscript;

    public DownloadsSettingsViewModel(SettingsServices services, GeneralSettingsViewModel general)
        : base(services.Localization, nameof(Strings.Settings_Downloads))
    {
        ArgumentNullException.ThrowIfNull(general);
        _services = services;
        _general = general;
        MakePresets();
        _selectedPreset = Presets[0];
        _general.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GeneralSettingsViewModel.DownloadFolder))
            {
                OnPropertyChanged(nameof(FilenamePreview));
            }
        };
    }

    /// <summary>
    /// Where a video downloaded today would go: the engine's output template
    /// (<c>&lt;folder&gt;\&lt;channel&gt;\&lt;upload date&gt; - &lt;title&gt;.&lt;ext&gt;</c>, PLAN.md §5.4) with sample names.
    /// </summary>
    public string FilenamePreview
    {
        get
        {
            var date = _services.Time.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var file = $"{date} - {Localization[nameof(Strings.Settings_SampleTitle)]}.{Extension(SelectedPreset?.Id)}";
            return Path.Join(_general.DownloadFolder.Trim(), Localization[nameof(Strings.Settings_SampleChannel)], file);
        }
    }

    public override void Load(SettingsInfo settings, EngineClient client)
    {
        _loaded = settings;
        SelectedPreset = Presets.FirstOrDefault(p => string.Equals(p.Id, settings.DefaultPresetId, StringComparison.Ordinal)) ?? Presets[0];
        SaveTranscript = settings.SaveTranscript;
    }

    public override SettingsPatch AddChanges(SettingsPatch patch)
    {
        if (_loaded is null)
        {
            return patch;
        }

        if (SelectedPreset is not null && !string.Equals(SelectedPreset.Id, _loaded.DefaultPresetId, StringComparison.Ordinal))
        {
            patch = patch with { DefaultPresetId = SelectedPreset.Id };
        }

        return SaveTranscript == _loaded.SaveTranscript ? patch : patch with { SaveTranscript = SaveTranscript };
    }

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        var selected = SelectedPreset?.Id;
        MakePresets();
        SelectedPreset = Presets.FirstOrDefault(p => string.Equals(p.Id, selected, StringComparison.Ordinal)) ?? Presets[0];
        OnPropertyChanged(nameof(FilenamePreview));
    }

    /// <summary>The usual extension: Best keeps yt-dlp's container (MKV when it merges WebM), the others are fixed (PLAN.md §5.3).</summary>
    private static string Extension(string? presetId) => presetId switch
    {
        PresetIds.P1080 or PresetIds.P720 => "mp4",
        PresetIds.AudioM4a => "m4a",
        PresetIds.AudioMp3 => "mp3",
        _ => "mkv",
    };

    private void MakePresets() => Presets = [.. PresetOrder.Select(id => new PresetOption(id, ItemTexts.Preset(Localization, id)))];
}

/// <summary>Advanced: the API port, the API token, and the data and log folders.</summary>
public sealed partial class AdvancedSettingsViewModel : SettingsPageViewModel
{
    private readonly SettingsServices _services;
    private SettingsInfo? _loaded;

    [ObservableProperty]
    private string _apiPort = string.Empty;

    [ObservableProperty]
    private string? _currentPortText;

    [ObservableProperty]
    private string? _status;

    public AdvancedSettingsViewModel(SettingsServices services)
        : base(services.Localization, nameof(Strings.Settings_Advanced))
    {
        _services = services;
    }

    public string DataFolder => _services.Paths.DataRoot;

    public bool CanExportDiagnostics => _services.Diagnostics.IsAvailable;

    public override void Load(SettingsInfo settings, EngineClient client)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(client);
        _loaded = settings;
        ApiPort = settings.ApiPort.ToString(CultureInfo.InvariantCulture);
        CurrentPortText = Uri.TryCreate(client.Engine.BaseUrl, UriKind.Absolute, out var url)
            ? Localization.Format(nameof(Strings.Settings_CurrentPort), url.Port.ToString(CultureInfo.InvariantCulture))
            : null;
    }

    public override string? Validate() =>
        TryParsePort(ApiPort, out _) ? null : Localization[nameof(Strings.Settings_InvalidPort)];

    public override SettingsPatch AddChanges(SettingsPatch patch) =>
        _loaded is not null && TryParsePort(ApiPort, out var port) && port != _loaded.ApiPort ? patch with { ApiPort = port } : patch;

    private static bool TryParsePort(string text, out int port) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    [RelayCommand]
    private void CopyToken()
    {
        // The token changes on every engine start, so it is read from the current connection.
        var token = _services.Session.Store.Client?.Engine.Token;
        Status = token is null
            ? Localization[nameof(Strings.Notice_EngineUnreachable)]
            : _services.Prompts.CopyText(token)
                ? Localization[nameof(Strings.Settings_TokenCopied)]
                : Localization[nameof(Strings.Settings_CopyFailed)];
    }

    [RelayCommand]
    private void OpenDataFolder() => Open(_services.Paths.DataRoot);

    [RelayCommand]
    private void OpenLogs() => Open(_services.Paths.LogsDir);

    [RelayCommand]
    private Task ExportDiagnosticsAsync() => _services.Diagnostics.ExportAsync();

    private void Open(string folder) =>
        Status = _services.Shell.OpenFolder(folder) ? null : Localization.Format(nameof(Strings.Settings_OpenFailed), folder);
}
