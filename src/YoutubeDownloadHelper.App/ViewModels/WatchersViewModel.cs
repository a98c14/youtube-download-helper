using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The Watchers window (PLAN.md §7.2, §5.5): every watcher with its status (last checked, last error, needs login),
/// Add / Edit (the editor dialog), Remove, Check now, enable/disable, and Show items (its sidebar entry). The rows follow
/// the store's watchers, on the store's synchronization context.
/// </summary>
public sealed partial class WatchersViewModel : ObservableObject
{
    private readonly EngineSession _session;
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;
    private readonly IUserPrompts _prompts;
    private readonly IWatcherEditor _editor;
    private readonly QueueViewModel _queue;
    private readonly NotifyCollectionChangedEventHandler _onWatchersChanged;
    private readonly EventHandler _onLanguageChanged;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowItemsCommand))]
    private WatcherRowViewModel? _selected;

    [ObservableProperty]
    private string? _message;

    public WatchersViewModel(
        EngineSession session,
        LocalizationService localization,
        DisplayFormatter format,
        IUserPrompts prompts,
        IWatcherEditor editor,
        QueueViewModel queue)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(localization);
        _session = session;
        _localization = localization;
        _format = format;
        _prompts = prompts;
        _editor = editor;
        _queue = queue;
        _onWatchersChanged = (_, _) => Sync();
        _onLanguageChanged = (_, _) => OnLanguageChanged();
        ((INotifyCollectionChanged)session.Store.Watchers).CollectionChanged += _onWatchersChanged;
        localization.LanguageChanged += _onLanguageChanged;
        Sync();
    }

    /// <summary>"Show items" picked a watcher's sidebar entry: the window may close.</summary>
    public event EventHandler? ItemsShown;

    /// <summary>The watchers, oldest first.</summary>
    public ObservableCollection<WatcherRowViewModel> Rows { get; } = [];

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Stops following the store (the window closed).</summary>
    public void Detach()
    {
        ((INotifyCollectionChanged)_session.Store.Watchers).CollectionChanged -= _onWatchersChanged;
        _localization.LanguageChanged -= _onLanguageChanged;
    }

    [RelayCommand]
    private void Add()
    {
        var editor = new WatcherEditorViewModel(_session, _localization, _prompts);
        if (_editor.Edit(editor))
        {
            Message = null;
        }
    }

    private bool HasSelection() => Selected is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Edit()
    {
        if (Selected is { } row && _editor.Edit(new WatcherEditorViewModel(_session, _localization, _prompts, row.Info)))
        {
            Message = null;
        }
    }

    /// <summary>Deletes the watcher once the user confirms; the items it queued stay.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task RemoveAsync()
    {
        if (Selected is not { } row
            || !_prompts.Confirm(_localization[nameof(Strings.Watchers_RemoveTitle)], _localization.Format(nameof(Strings.Watchers_RemoveConfirm), row.Name)))
        {
            return Task.CompletedTask;
        }

        return SendAsync(client => client.DeleteWatcherAsync(row.Id));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CheckNowAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        if (await SendAsync(client => client.CheckWatcherAsync(row.Id)))
        {
            row.IsChecking = true;
        }
    }

    /// <summary>The main window shows the watcher's items (its sidebar entry).</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ShowItems()
    {
        if (Selected is { } row && _queue.SelectWatcher(row.Id))
        {
            ItemsShown?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>A row's Enabled box: enables or disables the watcher; the row shows the engine's answer.</summary>
    internal async Task SetEnabledAsync(WatcherRowViewModel row, bool enabled)
    {
        if (!await SendAsync(client => client.PatchWatcherAsync(row.Id, new WatcherPatch(Enabled: enabled))))
        {
            row.Revert();
        }
    }

    /// <summary>Sends one request; a failure is shown as the message.</summary>
    private async Task<bool> SendAsync(Func<EngineClient, Task> request)
    {
        Message = null;
        if (_session.Store.Client is not { } client)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return false;
        }

        try
        {
            await request(client);
            return true;
        }
        catch (EngineApiException ex)
        {
            Message = _localization.Localize(ex.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
        }

        return false;
    }

    /// <summary>The rows follow the store's watchers: kept per watcher, updated in place.</summary>
    private void Sync()
    {
        var rows = Rows.ToDictionary(r => r.Id);
        var watchers = _session.Store.Watchers.ToList();
        for (var i = 0; i < watchers.Count; i++)
        {
            var watcher = watchers[i];
            if (rows.Remove(watcher.Id, out var row))
            {
                row.Update(watcher);
                var at = Rows.IndexOf(row);
                if (at != i)
                {
                    Rows.Move(at, i);
                }
            }
            else
            {
                Rows.Insert(i, new WatcherRowViewModel(watcher, this, _localization, _format));
            }
        }

        foreach (var gone in rows.Values)
        {
            Rows.Remove(gone);
            if (ReferenceEquals(gone, Selected))
            {
                Selected = null;
            }
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    private void OnLanguageChanged()
    {
        foreach (var row in Rows)
        {
            row.Refresh();
        }
    }
}

/// <summary>A watcher in the Watchers window, with its status as text.</summary>
public sealed partial class WatcherRowViewModel : ObservableObject
{
    private readonly WatchersViewModel _owner;
    private readonly LocalizationService _localization;
    private readonly DisplayFormatter _format;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastCheckedText))]
    private bool _isChecking;

    public WatcherRowViewModel(WatcherInfo info, WatchersViewModel owner, LocalizationService localization, DisplayFormatter format)
    {
        Info = info;
        _owner = owner;
        _localization = localization;
        _format = format;
    }

    public WatcherInfo Info { get; private set; }

    public long Id => Info.Id;

    public string Name => QueueViewModel.WatcherName(Info);

    public string Url => Info.Url;

    /// <summary>The Enabled box: setting it asks the engine; the box shows what the engine answers.</summary>
    public bool Enabled
    {
        get => Info.Enabled;
        set
        {
            if (value != Info.Enabled)
            {
                _ = _owner.SetEnabledAsync(this, value);
            }
        }
    }

    /// <summary>What it polls: the channel parts, or "Playlist".</summary>
    public string SourcesText
    {
        get
        {
            if (Info.Kind == WatcherKind.Playlist)
            {
                return _localization[nameof(Strings.Watchers_Playlist)];
            }

            var parts = new List<string>();
            if (Info.Include.Videos)
            {
                parts.Add(_localization[nameof(Strings.Watcher_Videos)]);
            }

            if (Info.Include.Shorts)
            {
                parts.Add(_localization[nameof(Strings.Watcher_Shorts)]);
            }

            if (Info.Include.PastStreams)
            {
                parts.Add(_localization[nameof(Strings.Watcher_PastStreams)]);
            }

            if (Info.Include.MembersOnly)
            {
                parts.Add(_localization[nameof(Strings.Watcher_MembersOnly)]);
            }

            return string.Join(", ", parts);
        }
    }

    public string PresetText => ItemTexts.Preset(_localization, Info.PresetId);

    public string FolderText => Info.FolderOverride ?? _localization[nameof(Strings.Watchers_DefaultFolder)];

    /// <summary>"Checking…", "Last checked: …", or "Not checked yet".</summary>
    public string LastCheckedText => IsChecking
        ? _localization[nameof(Strings.Watchers_Checking)]
        : Info.LastCheckedAt is { } at
            ? _localization.Format(nameof(Strings.Watchers_LastChecked), _format.DateTime(at))
            : _localization[nameof(Strings.Watchers_NotChecked)];

    /// <summary>"Next check: …", or "Off" while disabled.</summary>
    public string NextCheckText => !Info.Enabled
        ? _localization[nameof(Strings.Watchers_Disabled)]
        : Info.NextCheckAt is { } at
            ? _localization.Format(nameof(Strings.Watchers_NextCheck), _format.DateTime(at))
            : string.Empty;

    /// <summary>Why part of the last poll failed; null when it all worked.</summary>
    public string? ErrorText => Info.LastError is { } error ? _localization.Localize(error) : null;

    public bool NeedsLogin => Info.NeedsLogin;

    public string NeedsLoginText => _localization[nameof(Strings.Watchers_NeedsLogin)];

    /// <summary>The engine's new state of the watcher; a poll that finished ends "Checking…".</summary>
    public void Update(WatcherInfo info)
    {
        if (info == Info)
        {
            return;
        }

        if (info.LastCheckedAt != Info.LastCheckedAt)
        {
            IsChecking = false;
        }

        Info = info;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>The Enabled box goes back to the engine's state (the change failed).</summary>
    public void Revert() => OnPropertyChanged(nameof(Enabled));

    public void Refresh() => OnPropertyChanged(string.Empty);
}
