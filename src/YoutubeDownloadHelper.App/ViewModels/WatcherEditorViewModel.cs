using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Resolve;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The watcher's Add/Edit dialog (PLAN.md §7.2, §5.5): the URL (looked up to show the channel name or playlist title;
/// fixed once the watcher exists), the channel parts to poll (Videos / Shorts / Past streams / Members-only; not for a
/// playlist), the preset, the folder, and, for a new watcher, "Also download the latest N existing videos". Save creates
/// the watcher (the engine resolves the URL again) or changes what was changed.
/// </summary>
public sealed partial class WatcherEditorViewModel : ObservableObject
{
    /// <summary>The default N of "Also download the latest N existing videos".</summary>
    public const int DefaultBackfillCount = 5;

    private static readonly string[] PresetOrder = [PresetIds.Best, PresetIds.P1080, PresetIds.P720, PresetIds.AudioM4a, PresetIds.AudioMp3];

    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly IUserPrompts _prompts;
    private readonly WatcherInfo? _existing;
    private string? _lookedUp;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(LookUpCommand))]
    private string _url = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResolvedName))]
    private string? _resolvedName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannel))]
    [NotifyPropertyChangedFor(nameof(NeedsAPart))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isPlaylist;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAPart))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _videos = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAPart))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _shorts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAPart))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _pastStreams;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsAPart))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _membersOnly;

    [ObservableProperty]
    private PresetOption? _selectedPreset;

    /// <summary>The items it queues also get a transcript (PLAN.md §5.8); a new watcher starts from the setting.</summary>
    [ObservableProperty]
    private bool _saveTranscript;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomFolder))]
    [NotifyCanExecuteChangedFor(nameof(UseDefaultFolderCommand))]
    private string _folder = string.Empty;

    [ObservableProperty]
    private string? _defaultFolderText;

    [ObservableProperty]
    private bool _backfill;

    [ObservableProperty]
    private int _backfillCount = DefaultBackfillCount;

    [ObservableProperty]
    private string? _message;

    public WatcherEditorViewModel(EngineSession session, LocalizationService localization, IUserPrompts prompts, WatcherInfo? existing = null)
    {
        ArgumentNullException.ThrowIfNull(localization);
        _session = session;
        _localization = localization;
        _prompts = prompts;
        _existing = existing;
        Presets = [.. PresetOrder.Select(id => new PresetOption(id, ItemTexts.Preset(localization, id)))];
        _selectedPreset = Presets[0];
        if (existing is null)
        {
            return;
        }

        _url = existing.Url;
        _resolvedName = existing.Title;
        _isPlaylist = existing.Kind == WatcherKind.Playlist;
        (_videos, _shorts, _pastStreams, _membersOnly) = (existing.Include.Videos, existing.Include.Shorts, existing.Include.PastStreams, existing.Include.MembersOnly);
        _selectedPreset = Presets.FirstOrDefault(p => string.Equals(p.Id, existing.PresetId, StringComparison.Ordinal))
            ?? new PresetOption(existing.PresetId, ItemTexts.Preset(localization, existing.PresetId));
        if (!Presets.Contains(_selectedPreset))
        {
            Presets = [.. Presets, _selectedPreset];
        }

        _folder = existing.FolderOverride ?? string.Empty;
        _saveTranscript = existing.Transcript;
    }

    /// <summary>Saved: the dialog closes. The argument is the watcher as the engine answered.</summary>
    public event EventHandler<WatcherInfo>? Completed;

    public bool IsNew => _existing is null;

    /// <summary>The URL of an existing watcher cannot change.</summary>
    public bool IsUrlReadOnly => !IsNew;

    public string Title => _localization[IsNew ? nameof(Strings.WatcherEditor_AddTitle) : nameof(Strings.WatcherEditor_EditTitle)];

    public IReadOnlyList<PresetOption> Presets { get; }

    public bool HasResolvedName => !string.IsNullOrEmpty(ResolvedName);

    /// <summary>The channel parts apply (not to a playlist).</summary>
    public bool IsChannel => !IsPlaylist;

    /// <summary>A channel watcher with no part to poll cannot be saved.</summary>
    public bool NeedsAPart => IsChannel && !(Videos || Shorts || PastStreams || MembersOnly);

    public bool HasCustomFolder => !string.IsNullOrWhiteSpace(Folder);

    public int MaxBackfillCount => WatcherLimits.MaxBackfillCount;

    /// <summary>The preset, "Save a transcript" and the default folder from the engine's settings; settings that cannot be read leave the defaults.</summary>
    public async Task LoadAsync()
    {
        if (_session.Store.Client is not { } client)
        {
            return;
        }

        try
        {
            var settings = await client.GetSettingsAsync();
            if (IsNew)
            {
                SelectedPreset = Presets.FirstOrDefault(p => string.Equals(p.Id, settings.DefaultPresetId, StringComparison.Ordinal)) ?? SelectedPreset;
                SaveTranscript = settings.SaveTranscript;
            }

            DefaultFolderText = _localization.Format(nameof(Strings.Add_DefaultFolder), settings.DownloadFolder);
        }
        catch (Exception ex) when (ex is EngineApiException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            // The defaults stand.
        }
    }

    partial void OnUrlChanged(string value)
    {
        if (!IsNew || string.Equals(value.Trim(), _lookedUp, StringComparison.Ordinal))
        {
            return;
        }

        // Another URL: what was looked up no longer applies.
        _lookedUp = null;
        ResolvedName = null;
        IsPlaylist = false;
    }

    private bool CanLookUp() => IsNew && !string.IsNullOrWhiteSpace(Url);

    /// <summary>Resolves the URL to show the channel name or playlist title (and whether the channel parts apply).</summary>
    [RelayCommand(CanExecute = nameof(CanLookUp), IncludeCancelCommand = true)]
    private async Task LookUpAsync(CancellationToken cancellationToken)
    {
        Message = null;
        if (_session.Store.Client is not { } client)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return;
        }

        var url = Url.Trim();
        try
        {
            var resolved = await client.ResolveAsync(new ResolveRequest(url, Limit: 1), cancellationToken);
            if (resolved.Kind == ResolveKind.Video)
            {
                Message = _localization.Localize(new EngineMessage(
                    WatcherCodes.NotChannelOrPlaylist, new Dictionary<string, string> { ["input"] = url }, "Not a channel or playlist."));
                return;
            }

            // A channel (or one of its tabs) is listed under its own id; any other listing is a playlist.
            var isChannel = resolved.ChannelId is { } channelId && string.Equals(resolved.Id, channelId, StringComparison.Ordinal);
            _lookedUp = url;
            IsPlaylist = !isChannel;
            ResolvedName = (isChannel ? resolved.Channel ?? resolved.Title : resolved.Title) ?? url;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled: nothing changes.
        }
        catch (EngineApiException ex)
        {
            Message = _localization.Localize(ex.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_prompts.PickFolder(HasCustomFolder ? Folder : null) is { } folder)
        {
            Folder = folder;
        }
    }

    [RelayCommand(CanExecute = nameof(HasCustomFolder))]
    private void UseDefaultFolder() => Folder = string.Empty;

    private bool CanSave() => !NeedsAPart && (!IsNew || !string.IsNullOrWhiteSpace(Url));

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        Message = null;
        if (_session.Store.Client is not { } client)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return;
        }

        try
        {
            var saved = _existing is null ? await CreateAsync(client) : await PatchAsync(client, _existing);
            Completed?.Invoke(this, saved);
        }
        catch (EngineApiException ex)
        {
            Message = _localization.Localize(ex.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
        }
    }

    private Task<WatcherInfo> CreateAsync(EngineClient client) =>
        client.CreateWatcherAsync(new CreateWatcherRequest(
            Url.Trim(),
            Include: IsChannel ? Includes() : null,
            PresetId: SelectedPreset?.Id,
            FolderOverride: HasCustomFolder ? Folder.Trim() : null,
            Backfill: Backfill ? WatcherBackfill.LastN : WatcherBackfill.None,
            BackfillCount: Backfill ? Math.Clamp(BackfillCount, 1, WatcherLimits.MaxBackfillCount) : null,
            Transcript: SaveTranscript));

    /// <summary>Sends only what changed; nothing changed answers the watcher as it is.</summary>
    private Task<WatcherInfo> PatchAsync(EngineClient client, WatcherInfo existing)
    {
        var include = Includes();
        var folder = HasCustomFolder ? Folder.Trim() : null;
        var patch = new WatcherPatch(
            Include: IsChannel && include != existing.Include ? include : null,
            PresetId: SelectedPreset is { } preset && !string.Equals(preset.Id, existing.PresetId, StringComparison.Ordinal) ? preset.Id : null,
            FolderOverride: string.Equals(folder, existing.FolderOverride, StringComparison.Ordinal) ? null : folder ?? string.Empty,
            Transcript: SaveTranscript != existing.Transcript ? SaveTranscript : null);
        return patch == new WatcherPatch() ? Task.FromResult(existing) : client.PatchWatcherAsync(existing.Id, patch);
    }

    private WatcherIncludes Includes() => new(Videos, Shorts, PastStreams, MembersOnly);

    /// <summary>A "Look up" in progress stops when the dialog closes.</summary>
    public void Cancel()
    {
        if (LookUpCommand.IsRunning)
        {
            LookUpCancelCommand.Execute(null);
        }
    }
}
