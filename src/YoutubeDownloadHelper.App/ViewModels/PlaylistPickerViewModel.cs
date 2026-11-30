using System.ComponentModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Resolve;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The playlist/channel picker (PLAN.md §7.2): a checklist of a resolved playlist's videos with title, duration, the
/// Members/Premium badge and the "already downloaded/queued" marker. Videos that would be duplicates start unchecked.
/// A channel URL without a tab lists its tabs (and a playlists tab its playlists) first: opening one resolves it and
/// shows its videos; <see cref="BackCommand"/> returns. What is checked in every listing opened counts, once per video.
/// </summary>
public sealed partial class PlaylistPickerViewModel : ObservableObject
{
    private readonly EngineClient _client;
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;
    private readonly Dictionary<string, PickerListing> _listings = new(StringComparer.Ordinal);
    private readonly Stack<PickerListing> _back = new();
    private bool _bulk;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Channel), nameof(Videos), nameof(Tabs), nameof(TruncatedNotice), nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(SelectAllCommand), nameof(SelectNoneCommand))]
    private PickerListing _current;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedText))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private int _selectedCount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenTabCommand), nameof(BackCommand), nameof(ConfirmCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private string? _message;

    public PlaylistPickerViewModel(EngineClient client, LocalizationService localization, DisplayFormatter format, ResolveResponse resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        _client = client;
        _localization = localization;
        _format = format;
        Source = resolved;
        _current = Load(resolved);
    }

    /// <summary>The user confirmed the selection; the window closes.</summary>
    public event EventHandler? Confirmed;

    /// <summary>The URL the user entered, as resolved.</summary>
    public ResolveResponse Source { get; }

    public string Title => Current.Resolved.Title ?? Current.Resolved.Url;

    public string? Channel => Current.Resolved.Channel;

    /// <summary>The current listing's videos.</summary>
    public IReadOnlyList<PickerEntryViewModel> Videos => Current.Videos;

    /// <summary>The current listing's tabs or playlists, to open.</summary>
    public IReadOnlyList<PickerTabViewModel> Tabs => Current.Tabs;

    /// <summary>Set when the listing stops at the resolve limit.</summary>
    public string? TruncatedNotice => Current.Resolved.Truncated
        ? _localization.Format(nameof(Strings.Picker_Truncated), Current.Resolved.Entries.Count)
        : null;

    public bool IsEmpty => Current.Videos.Count == 0 && Current.Tabs.Count == 0;

    public string SelectedText => _localization.Format(nameof(Strings.Picker_Selected), SelectedCount);

    /// <summary>The checked videos of every listing opened, in the order seen, each video once.</summary>
    public IReadOnlyList<PickerEntryViewModel> SelectedEntries =>
        [.. _listings.Values.SelectMany(l => l.Videos).Where(v => v.IsSelected).DistinctBy(v => v.Key, StringComparer.Ordinal)];

    private bool HasVideos() => Current.Videos.Count > 0;

    [RelayCommand(CanExecute = nameof(HasVideos))]
    private void SelectAll() => SetAll(true);

    [RelayCommand(CanExecute = nameof(HasVideos))]
    private void SelectNone() => SetAll(false);

    private bool CanOpenTab(PickerTabViewModel? tab) => tab is not null && !IsLoading;

    /// <summary>Lists a tab's or nested playlist's videos (resolved once; its checks are kept when coming back).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenTab))]
    private async Task OpenTabAsync(PickerTabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        Message = null;
        if (_listings.TryGetValue(tab.Url, out var known))
        {
            _back.Push(Current);
            Current = known;
            return;
        }

        IsLoading = true;
        try
        {
            var resolved = await _client.ResolveAsync(new ResolveRequest(tab.Url));
            _back.Push(Current);
            Current = Load(resolved, tab.Url);
        }
        catch (EngineApiException ex)
        {
            Message = _localization.Localize(ex.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanGoBack() => _back.Count > 0 && !IsLoading;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        Message = null;
        Current = _back.Pop();
    }

    private bool CanConfirm() => SelectedCount > 0 && !IsLoading;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => Confirmed?.Invoke(this, EventArgs.Empty);

    private PickerListing Load(ResolveResponse resolved, string? key = null)
    {
        var videos = new List<PickerEntryViewModel>();
        var tabs = new List<PickerTabViewModel>();
        foreach (var entry in resolved.Entries)
        {
            if (entry.Kind == ResolvedEntryKind.Playlist)
            {
                tabs.Add(new PickerTabViewModel(entry.Url, entry.Title ?? entry.Url));
                continue;
            }

            var video = new PickerEntryViewModel(entry, _localization, _format);
            video.PropertyChanged += OnVideoChanged;
            videos.Add(video);
        }

        var listing = new PickerListing(resolved, videos, tabs);
        _listings[key ?? resolved.Url] = listing;
        Recount();
        return listing;
    }

    private void SetAll(bool selected)
    {
        _bulk = true;
        try
        {
            foreach (var video in Current.Videos)
            {
                video.IsSelected = selected;
            }
        }
        finally
        {
            _bulk = false;
        }

        Recount();
    }

    private void OnVideoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_bulk && e.PropertyName == nameof(PickerEntryViewModel.IsSelected))
        {
            Recount();
        }
    }

    private void Recount() => SelectedCount = SelectedEntries.Count;
}

/// <summary>One resolved playlist or tab in the picker.</summary>
public sealed record PickerListing(ResolveResponse Resolved, IReadOnlyList<PickerEntryViewModel> Videos, IReadOnlyList<PickerTabViewModel> Tabs);

/// <summary>A channel tab or nested playlist the picker can open.</summary>
public sealed record PickerTabViewModel(string Url, string Title);

/// <summary>A video row of the picker.</summary>
public sealed partial class PickerEntryViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public PickerEntryViewModel(ResolvedEntry entry, LocalizationService localization, DisplayFormatter format)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(format);
        Entry = entry;
        Title = entry.Title ?? entry.Url;
        Duration = entry.DurationSeconds is { } seconds ? format.Duration(seconds) : null;
        Badge = ItemTexts.AvailabilityBadge(localization, entry.Availability);
        LiveBadge = ItemTexts.LiveBadge(localization, entry.LiveStatus);
        DuplicateMarker = entry.Duplicate switch
        {
            EntryDuplicate.Downloaded => localization[nameof(Strings.Picker_AlreadyDownloaded)],
            EntryDuplicate.Queued => localization[nameof(Strings.Picker_AlreadyQueued)],
            _ => null,
        };
        _isSelected = entry.Duplicate is null;
    }

    public ResolvedEntry Entry { get; }

    /// <summary>How <c>POST /items</c> takes it: the YouTube video ID, else the URL.</summary>
    public string Key => Entry.VideoId ?? Entry.Url;

    public string Title { get; }

    public string? Duration { get; }

    /// <summary>Members or Premium; null for other videos.</summary>
    public string? Badge { get; }

    public string? LiveBadge { get; }

    /// <summary>"Already downloaded" or "Already queued"; null when it would be added.</summary>
    public string? DuplicateMarker { get; }

    public bool IsDuplicate => DuplicateMarker is not null;
}
