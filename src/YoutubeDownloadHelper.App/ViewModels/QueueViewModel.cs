using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Client.Store;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Transcripts;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The queue table and the sidebar (PLAN.md §7.1): the store's queue and history as rows, filtered by the sidebar entry
/// and the search box, sorted by a column, with the commands for the selected rows. Rows are kept per item ID and
/// updated in place, and the visible list changes one row at a time, so a large queue with live progress stays cheap.
/// Everything runs on the store's synchronization context.
/// </summary>
public sealed partial class QueueViewModel : ObservableObject
{
    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;
    private readonly IShellLauncher _shell;
    private readonly IUserPrompts _prompts;
    private readonly WatcherViewedMarks _viewed;
    private readonly Dictionary<long, QueueItemViewModel> _rows = [];
    private readonly HashSet<long> _inQueue = [];
    private readonly HashSet<long> _inHistory = [];
    private readonly HashSet<QueueItemViewModel> _visible = [];
    private Comparison<QueueItemViewModel> _comparison;
    private List<QueueItemViewModel> _selected = [];
    private SidebarFilterViewModel _selectedFilter;
    private string _searchText = string.Empty;
    private double _totalSpeed;

    [ObservableProperty]
    private string? _notice;

    public QueueViewModel(
        EngineSession session,
        LocalizationService localization,
        DisplayFormatter format,
        IShellLauncher shell,
        IUserPrompts prompts,
        WatcherViewedMarks? viewed = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _localization = localization;
        _format = format;
        _shell = shell;
        _prompts = prompts;
        _viewed = viewed ?? new WatcherViewedMarks();
        Filters = [.. StatusFilter.All.Select(f => new SidebarFilterViewModel(f, "Filter_" + f.Kind.ToString(), localization))];
        _selectedFilter = Filters[0];
        _comparison = QueueSort.For(QueueColumn.Position, localization.Culture);

        ((INotifyCollectionChanged)Store.Items).CollectionChanged += (_, e) => OnStoreChanged(e, _inQueue);
        ((INotifyCollectionChanged)Store.History).CollectionChanged += (_, e) => OnStoreChanged(e, _inHistory);
        ((INotifyCollectionChanged)Store.Watchers).CollectionChanged += (_, e) => OnWatchersChanged(e);
        _localization.LanguageChanged += (_, _) => OnLanguageChanged();
        SyncWatchers();
        Rebuild();
    }

    /// <summary>The selection changed (set by the view).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>The visible rows, filtered and sorted.</summary>
    public RowCollection<QueueItemViewModel> Rows { get; } = [];

    /// <summary>The sidebar's status entries with their counts.</summary>
    public IReadOnlyList<SidebarFilterViewModel> Filters { get; }

    /// <summary>The sidebar's watchers section: an entry per watcher (oldest first) with its count and new count.</summary>
    public ObservableCollection<SidebarFilterViewModel> WatcherFilters { get; } = [];

    public bool HasWatchers => WatcherFilters.Count > 0;

    public SidebarFilterViewModel SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (value is not null && SetProperty(ref _selectedFilter, value))
            {
                OnPropertyChanged(nameof(SelectedStatusFilter));
                OnPropertyChanged(nameof(SelectedWatcherFilter));
                ApplyView();
            }
        }
    }

    /// <summary>The selected entry when it is a status entry, else null (the sidebar's status list).</summary>
    public SidebarFilterViewModel? SelectedStatusFilter
    {
        get => _selectedFilter.WatcherId is null ? _selectedFilter : null;
        set => SelectedFilter = value!;
    }

    /// <summary>The selected entry when it is a watcher's, else null (the sidebar's watchers list).</summary>
    public SidebarFilterViewModel? SelectedWatcherFilter
    {
        get => _selectedFilter.WatcherId is null ? null : _selectedFilter;
        set => SelectedFilter = value!;
    }

    /// <summary>Matches title, channel or URL, ignoring case (in the UI language).</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyView();
            }
        }
    }

    public QueueColumn SortColumn { get; private set; } = QueueColumn.Position;

    public bool SortDescending { get; private set; }

    /// <summary>Rows can be dragged to new places: only in queue order.</summary>
    public bool CanReorder => SortColumn == QueueColumn.Position && !SortDescending;

    /// <summary>Every row (queue and history), whether shown or not.</summary>
    public int TotalCount => _rows.Count;

    public bool IsEmpty => _rows.Count == 0;

    /// <summary>The table has nothing to show, though there are items (another filter or search finds them).</summary>
    public bool ShowNoMatch => _rows.Count > 0 && Rows.Count == 0;

    /// <summary>The sum of the running downloads' speeds, in bytes per second.</summary>
    public double TotalSpeed => _totalSpeed;

    public string TotalSpeedText => _localization.Format(nameof(Strings.Status_TotalSpeed), _format.Speed(_totalSpeed));

    public IReadOnlyList<QueueItemViewModel> SelectedItems => _selected;

    private EngineStore Store => _session.Store;

    /// <summary>Shows a watcher's items (its sidebar entry); false when there is no such watcher.</summary>
    public bool SelectWatcher(long watcherId)
    {
        if (WatcherFilters.FirstOrDefault(f => f.WatcherId == watcherId) is not { } filter)
        {
            return false;
        }

        SelectedFilter = filter;
        return true;
    }

    /// <summary>The row of an item, shown or not.</summary>
    public QueueItemViewModel? Find(long id) => _rows.GetValueOrDefault(id);

    /// <summary>The view's selection (the table's selected rows).</summary>
    public void Select(IEnumerable<QueueItemViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var selected = rows.Where(_visible.Contains).Distinct().ToList();
        if (selected.SequenceEqual(_selected))
        {
            return;
        }

        _selected = selected;
        OnSelectionChanged();
    }

    /// <summary>Sorts by a column: ascending, or the other way when it already sorts by it.</summary>
    public void SortBy(QueueColumn column) => Sort(column, column == SortColumn && !SortDescending);

    public void Sort(QueueColumn column, bool descending)
    {
        SortColumn = column;
        SortDescending = descending;
        var ascending = QueueSort.For(column, _localization.Culture);
        _comparison = descending ? (a, b) => ascending(b, a) : ascending;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        OnPropertyChanged(nameof(CanReorder));
        ApplyView();
    }

    /// <summary>Whether these rows can be dragged (in queue order, and at least one is in the queue).</summary>
    public bool CanMove(IReadOnlyCollection<QueueItemViewModel> rows) =>
        CanReorder && rows is not null && rows.Any(r => r.InQueue);

    /// <summary>
    /// Drag and drop: moves the rows (in their queue order) just before <paramref name="target"/>, or just after it
    /// with <paramref name="after"/>; to the bottom when there is no target. Positions are in the whole queue, also when
    /// a filter hides some of it. Nothing is sent when the order would not change.
    /// </summary>
    public async Task MoveAsync(IReadOnlyCollection<QueueItemViewModel> rows, QueueItemViewModel? target, bool after)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var moving = rows.Where(r => r.InQueue).OrderBy(r => r.Item.Position).ToList();
        if (moving.Count == 0)
        {
            return;
        }

        var queue = _rows.Values.Where(r => r.InQueue).OrderBy(r => r.Item.Position).ToList();
        var start = target is { InQueue: true } ? queue.IndexOf(target) + (after ? 1 : 0) : queue.Count;
        var set = moving.ToHashSet();
        var anchor = queue.Skip(start).FirstOrDefault(r => !set.Contains(r));

        var result = queue.Where(r => !set.Contains(r)).ToList();
        result.InsertRange(anchor is null ? result.Count : result.IndexOf(anchor), moving);
        if (result.SequenceEqual(queue))
        {
            return;
        }

        var request = anchor is null ? new MoveItemRequest(MoveTarget.Bottom) : new MoveItemRequest(MoveTarget.Before, anchor.Id);
        await RunAsync(moving, (client, row) => client.MoveItemAsync(row.Id, request));
    }

    [RelayCommand(CanExecute = nameof(CanPauseSelection))]
    private Task PauseAsync() => RunAsync(_selected.Where(r => r.CanPause), (client, row) => client.PauseItemAsync(row.Id));

    [RelayCommand(CanExecute = nameof(CanResumeSelection))]
    private Task ResumeAsync() => RunAsync(_selected.Where(r => r.CanResume), (client, row) => client.ResumeItemAsync(row.Id));

    [RelayCommand(CanExecute = nameof(CanRetrySelection))]
    private Task RetryAsync() => RunAsync(_selected.Where(r => r.CanRetry), (client, row) => client.RetryItemAsync(row.Id));

    /// <summary>The selected rows to the top, keeping their order.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveSelection))]
    private Task MoveToTopAsync() =>
        RunAsync(
            _selected.Where(r => r.InQueue).OrderByDescending(r => r.Item.Position),
            (client, row) => client.MoveItemAsync(row.Id, new MoveItemRequest(MoveTarget.Top)));

    /// <summary>The selected rows to the bottom, keeping their order.</summary>
    [RelayCommand(CanExecute = nameof(CanMoveSelection))]
    private Task MoveToBottomAsync() =>
        RunAsync(
            _selected.Where(r => r.InQueue).OrderBy(r => r.Item.Position),
            (client, row) => client.MoveItemAsync(row.Id, new MoveItemRequest(MoveTarget.Bottom)));

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task RemoveAsync() => RunAsync([.. _selected], (client, row) => client.RemoveItemAsync(row.Id));

    /// <summary>Removes the selected items and deletes their downloaded files, once the user confirms.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task RemoveAndDeleteFilesAsync()
    {
        var rows = _selected.ToList();
        var message = rows.Count == 1
            ? _localization.Format(nameof(Strings.Confirm_DeleteOne), rows[0].Title)
            : _localization.Format(nameof(Strings.Confirm_DeleteMany), rows.Count);
        return _prompts.Confirm(_localization[nameof(Strings.Confirm_DeleteTitle)], message)
            ? RunAsync(rows, (client, row) => client.RemoveItemAsync(row.Id, deleteFiles: true))
            : Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private void OpenFile()
    {
        var path = _selected[0].Item.FilePath!;
        if (!_shell.OpenFile(path))
        {
            Notice = _localization.Format(nameof(Strings.Notice_OpenFailed), path);
        }
    }

    /// <summary>Explorer on the downloaded file, or on the item's own folder before it has one.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenFolder()
    {
        var item = _selected[0].Item;
        var opened = item.FilePath is { Length: > 0 } file ? _shell.ShowInFolder(file) : _shell.OpenFolder(item.Folder!);
        if (!opened)
        {
            Notice = _localization.Format(nameof(Strings.Notice_OpenFailed), item.FilePath ?? item.Folder);
        }
    }

    /// <summary>Opens the selected item's transcript (PLAN.md §5.8).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenTranscript))]
    private void OpenTranscript()
    {
        var path = _selected[0].Item.TranscriptPath!;
        if (!_shell.OpenFile(path))
        {
            Notice = _localization.Format(nameof(Strings.Notice_OpenFailed), path);
        }
    }

    /// <summary>Explorer on the selected item's transcript.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenTranscript))]
    private void ShowTranscriptInFolder()
    {
        var path = _selected[0].Item.TranscriptPath!;
        if (!_shell.ShowInFolder(path))
        {
            Notice = _localization.Format(nameof(Strings.Notice_OpenFailed), path);
        }
    }

    /// <summary>
    /// "Get transcript" (again) for the selected <c>Completed</c> items, in one all-or-nothing request (PLAN.md §5.8); the
    /// others in the selection are left out, so Ctrl+A in the Completed filter covers the whole history.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGetTranscript))]
    private Task GetTranscriptAsync()
    {
        var ids = _selected.Where(r => r.CanGetTranscript).Select(r => r.Id).ToList();
        return ids.Count == 0 ? Task.CompletedTask : SendAsync([client => client.GetTranscriptsAsync(ids)]);
    }

    /// <summary>"Get transcript again" when every selected item it applies to already had one asked for, else "Get transcript".</summary>
    public string GetTranscriptHeader =>
        _localization[_selected.Where(r => r.CanGetTranscript).ToList() is { Count: > 0 } rows && rows.All(r => r.Item.TranscriptState != TranscriptState.None)
            ? nameof(Strings.Menu_GetTranscriptAgain)
            : nameof(Strings.Menu_GetTranscript)];

    /// <summary>The selected items' URLs, one per line.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void CopyUrl()
    {
        if (!_prompts.CopyText(string.Join(Environment.NewLine, _selected.Select(r => r.Item.Url))))
        {
            Notice = _localization[nameof(Strings.Notice_ClipboardBusy)];
        }
    }

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    private bool HasSelection() => _selected.Count > 0;

    private bool CanPauseSelection() => _selected.Any(r => r.CanPause);

    private bool CanResumeSelection() => _selected.Any(r => r.CanResume);

    private bool CanRetrySelection() => _selected.Any(r => r.CanRetry);

    private bool CanMoveSelection() => _selected.Any(r => r.InQueue);

    private bool CanOpenFile() => _selected is [{ HasFile: true }];

    private bool CanOpenFolder() => _selected is [{ HasFile: true } or { Item.Folder.Length: > 0 }];

    private bool CanOpenTranscript() => _selected is [{ HasTranscript: true }];

    private bool CanGetTranscript() => _selected.Any(r => r.CanGetTranscript);

    /// <summary>Pauses the whole queue (the user's pause, PLAN.md §5.1; the tray's Pause all).</summary>
    [RelayCommand]
    private Task PauseQueueAsync() => SendAsync([client => client.PauseQueueAsync()]);

    /// <summary>Resumes the whole queue (lifts the user's pause, PLAN.md §5.1).</summary>
    [RelayCommand]
    private Task ResumeQueueAsync() => SendAsync([client => client.ResumeQueueAsync()]);

    /// <summary>Sends a command for each row in turn.</summary>
    private Task RunAsync(IEnumerable<QueueItemViewModel> rows, Func<EngineClient, QueueItemViewModel, Task> command) =>
        SendAsync([.. rows.Select(row => (Func<EngineClient, Task>)(client => command(client, row)))]);

    /// <summary>Sends requests in turn; a failure is shown as the notice, and the others still run.</summary>
    private async Task SendAsync(IReadOnlyList<Func<EngineClient, Task>> requests)
    {
        if (requests.Count == 0)
        {
            return;
        }

        if (Store.Client is not { } client)
        {
            Notice = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return;
        }

        string? problem = null;
        foreach (var request in requests)
        {
            try
            {
                await request(client);
            }
            catch (EngineApiException ex)
            {
                problem ??= _localization.Localize(ex.Error);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
            {
                problem ??= _localization[nameof(Strings.Notice_EngineUnreachable)];
            }
        }

        Notice = problem;
    }

    private void OnStoreChanged(NotifyCollectionChangedEventArgs e, HashSet<long> source)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
            case NotifyCollectionChangedAction.Replace:
                foreach (ItemInfo item in e.NewItems!)
                {
                    source.Add(item.Id);
                    Upsert(item);
                }

                break;
            case NotifyCollectionChangedAction.Remove:
                foreach (ItemInfo item in e.OldItems!)
                {
                    source.Remove(item.Id);
                    if (!_inQueue.Contains(item.Id) && !_inHistory.Contains(item.Id))
                    {
                        RemoveRow(item.Id);
                    }
                }

                break;
            case NotifyCollectionChangedAction.Move:
                // The new positions came with the replaced items.
                return;
            default:
                Rebuild();
                return;
        }

        UpdateTotalSpeed();
    }

    /// <summary>Every row again from the store (after a resync), reusing the rows of items that are still there.</summary>
    private void Rebuild()
    {
        _inQueue.Clear();
        _inHistory.Clear();
        var items = new Dictionary<long, ItemInfo>();
        foreach (var item in Store.History)
        {
            _inHistory.Add(item.Id);
            items[item.Id] = item;
        }

        foreach (var item in Store.Items)
        {
            _inQueue.Add(item.Id);
            items[item.Id] = item;
        }

        foreach (var id in _rows.Keys.Where(id => !items.ContainsKey(id)).ToList())
        {
            _rows.Remove(id);
        }

        foreach (var item in items.Values)
        {
            if (_rows.TryGetValue(item.Id, out var row))
            {
                row.Update(item);
            }
            else
            {
                _rows[item.Id] = new QueueItemViewModel(item, _localization, _format);
            }
        }

        ApplyView();
        UpdateTotalSpeed();
    }

    private void Upsert(ItemInfo item)
    {
        if (_rows.TryGetValue(item.Id, out var row))
        {
            var state = row.State;
            if (!row.Update(item))
            {
                return;
            }

            Place(row);
            if (state != item.State)
            {
                Recount();
            }

            if (_selected.Contains(row))
            {
                NotifyCommands();
            }

            return;
        }

        row = new QueueItemViewModel(item, _localization, _format);
        _rows[item.Id] = row;
        Place(row);
        Recount();
    }

    private void RemoveRow(long id)
    {
        if (!_rows.Remove(id, out var row))
        {
            return;
        }

        if (_visible.Remove(row))
        {
            Rows.Remove(row);
            Deselect(row);
            RaiseViewState();
        }

        Recount();
    }

    /// <summary>Shows, hides or moves one row after it changed.</summary>
    private void Place(QueueItemViewModel row)
    {
        var shown = _visible.Contains(row);
        if (!Matches(row))
        {
            if (shown)
            {
                _visible.Remove(row);
                Rows.Remove(row);
                Deselect(row);
                RaiseViewState();
            }

            return;
        }

        if (!shown)
        {
            _visible.Add(row);
            Rows.Insert(IndexFor(row, skip: -1), row);
            RaiseViewState();
            return;
        }

        var index = Rows.IndexOf(row);
        var inOrder = (index == 0 || _comparison(Rows[index - 1], row) <= 0)
            && (index == Rows.Count - 1 || _comparison(row, Rows[index + 1]) <= 0);
        if (!inOrder)
        {
            Rows.Move(index, IndexFor(row, skip: index));
        }
    }

    /// <summary>Where the row goes among the other visible rows (which are in order), leaving out the one at <paramref name="skip"/>.</summary>
    private int IndexFor(QueueItemViewModel row, int skip)
    {
        var count = Rows.Count - (skip >= 0 ? 1 : 0);
        int At(int i) => skip >= 0 && i >= skip ? i + 1 : i;
        var low = 0;
        var high = count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_comparison(Rows[At(middle)], row) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>Refills the visible rows (another filter, search or sort).</summary>
    private void ApplyView()
    {
        var rows = _rows.Values.Where(Matches).ToList();
        rows.Sort(_comparison);
        _visible.Clear();
        _visible.UnionWith(rows);
        Rows.ReplaceAll(rows);
        var selected = _selected.Where(_visible.Contains).ToList();
        if (selected.Count != _selected.Count)
        {
            _selected = selected;
            OnSelectionChanged();
        }

        Recount();
        RaiseViewState();
    }

    private bool Matches(QueueItemViewModel row)
    {
        if (!_selectedFilter.Filter.Matches(row.Item))
        {
            return false;
        }

        var search = _searchText.Trim();
        if (search.Length == 0)
        {
            return true;
        }

        var compare = _localization.Culture.CompareInfo;
        return compare.IndexOf(row.Title, search, CompareOptions.IgnoreCase) >= 0
            || compare.IndexOf(row.Channel, search, CompareOptions.IgnoreCase) >= 0
            || compare.IndexOf(row.Item.Url, search, CompareOptions.IgnoreCase) >= 0;
    }

    private void Recount()
    {
        foreach (var filter in Filters)
        {
            var count = 0;
            foreach (var row in _rows.Values)
            {
                if (filter.Filter.Matches(row.Item))
                {
                    count++;
                }
            }

            filter.Count = count;
        }

        RecountWatchers();
    }

    /// <summary>
    /// Each watcher's items, and the new ones: queued after the newest the user has seen in its entry. The items of the
    /// selected entry are seen as they come.
    /// </summary>
    private void RecountWatchers()
    {
        if (WatcherFilters.Count == 0)
        {
            return;
        }

        if (_selectedFilter.WatcherId is { } selected)
        {
            var newest = 0L;
            foreach (var row in _rows.Values)
            {
                if (row.Item.WatcherId == selected && row.Id > newest)
                {
                    newest = row.Id;
                }
            }

            _viewed.Set(selected, newest);
        }

        var counts = new Dictionary<long, (int All, int New)>();
        foreach (var row in _rows.Values)
        {
            if (row.Item.WatcherId is { } watcherId)
            {
                var (all, fresh) = counts.GetValueOrDefault(watcherId);
                counts[watcherId] = (all + 1, fresh + (row.Id > _viewed.Get(watcherId) ? 1 : 0));
            }
        }

        foreach (var filter in WatcherFilters)
        {
            var (all, fresh) = counts.GetValueOrDefault(filter.WatcherId!.Value);
            filter.Count = all;
            filter.NewCount = fresh;
        }
    }

    private void OnWatchersChanged(NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Remove)
        {
            foreach (WatcherInfo watcher in e.OldItems!)
            {
                _viewed.Forget(watcher.Id);
            }
        }

        SyncWatchers();
    }

    /// <summary>The watchers section follows the store's watchers: entries are kept per watcher, renamed and reordered.</summary>
    private void SyncWatchers()
    {
        var entries = WatcherFilters.ToDictionary(f => f.WatcherId!.Value);
        var watchers = Store.Watchers.ToList();
        for (var i = 0; i < watchers.Count; i++)
        {
            var watcher = watchers[i];
            var name = WatcherName(watcher);
            if (entries.Remove(watcher.Id, out var entry))
            {
                entry.Rename(name);
                var at = WatcherFilters.IndexOf(entry);
                if (at != i)
                {
                    WatcherFilters.Move(at, i);
                }
            }
            else
            {
                WatcherFilters.Insert(i, SidebarFilterViewModel.ForWatcher(new WatcherFilter(watcher.Id), name, _localization));
            }
        }

        foreach (var gone in entries.Values)
        {
            WatcherFilters.Remove(gone);
            if (ReferenceEquals(gone, _selectedFilter))
            {
                SelectedFilter = Filters[0];
            }
        }

        RecountWatchers();
        OnPropertyChanged(nameof(HasWatchers));
    }

    /// <summary>The watcher's channel name or playlist title; its URL before it is known.</summary>
    public static string WatcherName(WatcherInfo watcher)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        return string.IsNullOrWhiteSpace(watcher.Title) ? watcher.Url : watcher.Title;
    }

    private void UpdateTotalSpeed()
    {
        var total = 0d;
        foreach (var row in _rows.Values)
        {
            total += row.Speed ?? 0;
        }

        if (total != _totalSpeed)
        {
            _totalSpeed = total;
            OnPropertyChanged(nameof(TotalSpeed));
            OnPropertyChanged(nameof(TotalSpeedText));
        }
    }

    private void Deselect(QueueItemViewModel row)
    {
        if (_selected.Remove(row))
        {
            OnSelectionChanged();
        }
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedItems));
        NotifyCommands();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyCommands()
    {
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        MoveToTopCommand.NotifyCanExecuteChanged();
        MoveToBottomCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        RemoveAndDeleteFilesCommand.NotifyCanExecuteChanged();
        OpenFileCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        CopyUrlCommand.NotifyCanExecuteChanged();
        OpenTranscriptCommand.NotifyCanExecuteChanged();
        ShowTranscriptInFolderCommand.NotifyCanExecuteChanged();
        GetTranscriptCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(GetTranscriptHeader));
    }

    private void RaiseViewState()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowNoMatch));
    }

    private void OnLanguageChanged()
    {
        foreach (var row in _rows.Values)
        {
            row.Refresh();
        }

        foreach (var filter in Filters.Concat(WatcherFilters))
        {
            filter.Refresh();
        }

        // Text columns sort in the UI language.
        Sort(SortColumn, SortDescending);
        OnPropertyChanged(nameof(TotalSpeedText));
        OnPropertyChanged(nameof(GetTranscriptHeader));
    }
}
