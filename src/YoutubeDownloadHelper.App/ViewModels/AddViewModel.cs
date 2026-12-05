using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Messages;
using YoutubeDownloadHelper.Contracts.Presets;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Resolve;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The Add dialog (PLAN.md §7.2): URLs one per line (prefilled from the clipboard when it holds YouTube URLs), the
/// preset, "Save a transcript", the destination (empty: the download folder, one subfolder per channel) and "Add paused". YouTube video URLs
/// and non-URLs go to <c>POST /items</c> as they are (the engine reports invalid ones); every other URL is resolved first:
/// a video is added as it is, a playlist or channel opens the picker, whose selection is added as <c>videoIds</c> (or
/// URLs for non-YouTube entries). Each input then has a result row. When everything was added the dialog closes;
/// otherwise what can be tried again stays in the box.
/// </summary>
public sealed partial class AddViewModel : ObservableObject
{
    private static readonly string[] PresetOrder = [PresetIds.Best, PresetIds.P1080, PresetIds.P720, PresetIds.AudioM4a, PresetIds.AudioMp3];

    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;
    private readonly IUserPrompts _prompts;
    private readonly IPlaylistPicker _picker;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _urls = string.Empty;

    [ObservableProperty]
    private PresetOption? _selectedPreset;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomFolder))]
    [NotifyCanExecuteChangedFor(nameof(UseDefaultFolderCommand))]
    private string _folder = string.Empty;

    [ObservableProperty]
    private string? _defaultFolderText;

    [ObservableProperty]
    private bool _addPaused;

    /// <summary>Save a transcript with each video (PLAN.md §5.8); starts from the <c>saveTranscript</c> setting.</summary>
    [ObservableProperty]
    private bool _saveTranscript;

    [ObservableProperty]
    private string? _status;

    [ObservableProperty]
    private string? _message;

    public AddViewModel(EngineSession session, LocalizationService localization, DisplayFormatter format, IUserPrompts prompts, IPlaylistPicker picker)
    {
        ArgumentNullException.ThrowIfNull(localization);
        _session = session;
        _localization = localization;
        _format = format;
        _prompts = prompts;
        _picker = picker;
        Presets = [.. PresetOrder.Select(id => new PresetOption(id, ItemTexts.Preset(localization, id)))];
        _selectedPreset = Presets[0];
    }

    /// <summary>Everything was added: the dialog closes.</summary>
    public event EventHandler? Completed;

    public IReadOnlyList<PresetOption> Presets { get; }

    /// <summary>One row per input of the last Add (and per picked video), in order.</summary>
    public ObservableCollection<AddResultViewModel> Results { get; } = [];

    public bool HasCustomFolder => !string.IsNullOrWhiteSpace(Folder);

    /// <summary>
    /// Prefills the URL box from the clipboard (when it is empty and the clipboard holds YouTube URLs), and the preset
    /// and default folder from the engine's settings. Settings that cannot be read leave the defaults.
    /// </summary>
    public async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(Urls) && AddUrls.FromClipboard(_prompts.ReadText()) is { } clipboard)
        {
            Urls = clipboard;
        }

        if (_session.Store.Client is not { } client)
        {
            return;
        }

        try
        {
            var settings = await client.GetSettingsAsync();
            SelectedPreset = Presets.FirstOrDefault(p => string.Equals(p.Id, settings.DefaultPresetId, StringComparison.Ordinal)) ?? SelectedPreset;
            DefaultFolderText = _localization.Format(nameof(Strings.Add_DefaultFolder), settings.DownloadFolder);
            SaveTranscript = settings.SaveTranscript;
        }
        catch (Exception ex) when (ex is EngineApiException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            // The defaults stand; adding reports an unreachable engine.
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

    private bool CanAdd() => AddUrls.Lines(Urls).Count > 0;

    [RelayCommand(CanExecute = nameof(CanAdd), IncludeCancelCommand = true)]
    private async Task AddAsync(CancellationToken cancellationToken)
    {
        Message = null;
        Results.Clear();
        if (_session.Store.Client is not { } client)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return;
        }

        var batch = new AddBatch();
        try
        {
            foreach (var line in AddUrls.Lines(Urls))
            {
                if (!AddUrls.IsHttpUrl(line) || AddUrls.IsYouTubeVideo(line))
                {
                    batch.Urls.Add(line);
                    continue;
                }

                Status = _localization.Format(nameof(Strings.Add_Resolving), line);
                await ResolveAsync(client, line, batch, cancellationToken);
            }

            if (batch.Urls.Count + batch.VideoIds.Count > 0)
            {
                Status = _localization[nameof(Strings.Add_Adding)];
                var response = await client.AddItemsAsync(
                    new AddItemsRequest(
                        Urls: batch.Urls.Count > 0 ? batch.Urls : null,
                        VideoIds: batch.VideoIds.Count > 0 ? batch.VideoIds : null,
                        PresetId: SelectedPreset?.Id,
                        Folder: HasCustomFolder ? Folder.Trim() : null,
                        Paused: AddPaused,
                        Transcript: SaveTranscript),
                    cancellationToken);
                foreach (var result in response.Results)
                {
                    batch.Rows.Add(Row(
                        batch.Titles.GetValueOrDefault(result.Input, result.Input),
                        result.Input,
                        ToKind(result.Outcome),
                        Reason(result.Message)));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled by the user: nothing more is added; the box stays as it is.
            Status = null;
            return;
        }
        catch (EngineApiException ex)
        {
            Message = _localization.Localize(ex.Error);
            Status = null;
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            Status = null;
            return;
        }

        Status = null;
        Show(batch);
    }

    private async Task ResolveAsync(EngineClient client, string url, AddBatch batch, CancellationToken cancellationToken)
    {
        ResolveResponse resolved;
        try
        {
            resolved = await client.ResolveAsync(new ResolveRequest(url), cancellationToken);
        }
        catch (EngineApiException ex) when (ex.StatusCode is System.Net.HttpStatusCode.UnprocessableEntity or System.Net.HttpStatusCode.ServiceUnavailable)
        {
            // A yt-dlp failure or missing tools: this URL fails, the others go on.
            batch.Rows.Add(Row(url, url, AddResultKind.Failed, _localization.Localize(ex.Error)));
            return;
        }

        if (resolved.Kind == ResolveKind.Video)
        {
            batch.Urls.Add(url);
            if (resolved.Title is { } title)
            {
                batch.Titles[url] = title;
            }

            return;
        }

        var picker = new PlaylistPickerViewModel(client, _localization, _format, resolved);
        if (!_picker.Pick(picker))
        {
            batch.Rows.Add(Row(resolved.Title ?? url, url, AddResultKind.Skipped, _localization[nameof(Strings.Add_SelectionCancelled)]));
            return;
        }

        foreach (var entry in picker.SelectedEntries)
        {
            var key = entry.Entry.VideoId;
            if (key is null)
            {
                key = entry.Entry.Url;
                batch.Urls.Add(key);
            }
            else
            {
                batch.VideoIds.Add(key);
            }

            batch.Titles[key] = entry.Title;
        }
    }

    /// <summary>Shows the rows: URLs first, then the picked videos (the engine's order), then what was not sent.</summary>
    private void Show(AddBatch batch)
    {
        var rows = batch.Rows.Where(r => r.Kind != AddResultKind.Failed && r.Kind != AddResultKind.Skipped)
            .Concat(batch.Rows.Where(r => r.Kind is AddResultKind.Failed or AddResultKind.Skipped))
            .ToList();
        foreach (var row in rows)
        {
            Results.Add(row);
        }

        if (rows.All(r => r.Kind == AddResultKind.Added))
        {
            Completed?.Invoke(this, EventArgs.Empty);
            return;
        }

        Message = _localization.Format(
            nameof(Strings.Add_Summary),
            rows.Count(r => r.Kind == AddResultKind.Added),
            rows.Count(r => r.Kind == AddResultKind.Duplicate),
            rows.Count(r => r.Kind is AddResultKind.Invalid or AddResultKind.Failed or AddResultKind.Skipped));

        // What may work another time stays in the box: invalid and failed URLs, and playlists whose picker was closed.
        Urls = string.Join(
            Environment.NewLine,
            rows.Where(r => r.Kind is AddResultKind.Invalid or AddResultKind.Failed or AddResultKind.Skipped && !IsPickedVideo(batch, r))
                .Select(r => r.Input)
                .Distinct(StringComparer.Ordinal));
    }

    private static bool IsPickedVideo(AddBatch batch, AddResultViewModel row) =>
        batch.VideoIds.Contains(row.Input, StringComparer.Ordinal);

    private AddResultViewModel Row(string title, string input, AddResultKind kind, string? reason) =>
        new(title, input, kind, _localization.TryGet("AddResult_" + kind.ToString()) ?? kind.ToString(), reason);

    private string? Reason(EngineMessage? message) => message is null ? null : _localization.Localize(message);

    private static AddResultKind ToKind(AddItemOutcome outcome) => outcome switch
    {
        AddItemOutcome.Added => AddResultKind.Added,
        AddItemOutcome.Duplicate => AddResultKind.Duplicate,
        AddItemOutcome.Invalid => AddResultKind.Invalid,
        _ => AddResultKind.Failed,
    };

    private sealed class AddBatch
    {
        public List<string> Urls { get; } = [];

        public List<string> VideoIds { get; } = [];

        /// <summary>Display titles by input (URL or video ID), where known.</summary>
        public Dictionary<string, string> Titles { get; } = new(StringComparer.Ordinal);

        public List<AddResultViewModel> Rows { get; } = [];
    }
}

/// <summary>A preset in the Add dialog's dropdown.</summary>
public sealed record PresetOption(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>What happened to one input of the Add dialog.</summary>
public enum AddResultKind
{
    Added,
    Duplicate,
    Invalid,

    /// <summary>Looking it up (or expanding it) failed: a yt-dlp error or missing tools.</summary>
    Failed,

    /// <summary>A playlist or channel whose picker was closed without adding.</summary>
    Skipped,
}

/// <summary>A result row of the Add dialog.</summary>
/// <param name="Title">The video or playlist title when known, else <paramref name="Input"/>.</param>
/// <param name="Input">The URL or YouTube video ID sent.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Outcome">What happened, localized ("Added", "Already there", …).</param>
/// <param name="Reason">Why it was not added, localized; null when added.</param>
public sealed record AddResultViewModel(string Title, string Input, AddResultKind Kind, string Outcome, string? Reason)
{
    public bool IsAdded => Kind == AddResultKind.Added;
}
