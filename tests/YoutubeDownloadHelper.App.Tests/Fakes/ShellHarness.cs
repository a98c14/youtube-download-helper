using System.IO;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.Client.Events;
using YoutubeDownloadHelper.Client.Store;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>
/// The app's shell services as the app wires them, on a <see cref="FakeEngine"/> in a throwaway data folder (with
/// Turkish dotted and dotless I in its path): the real discovery check, supervisor, store, session, language switcher
/// and main view model. Launching the "engine" starts the fake one, unless a test says otherwise. Short timings, real
/// time.
/// </summary>
public sealed class ShellHarness : IAsyncDisposable
{
    public ShellHarness(string? dataRoot = null)
    {
        DataRoot = dataRoot ?? Path.Combine(Path.GetTempPath(), "YoutubeDownloadHelper.App.Tests", $"İndirgeç ılık {Guid.NewGuid():N}");
        Engine = new FakeEngine(DataRoot);
        Paths = new AppPaths(DataRoot);
        Preferences = new AppPreferencesStore(Paths.PreferencesFile);
        Launcher = new FakeLauncher(TimeProvider.System) { OnLaunch = _ => Engine.Start() };
        Supervisor = new EngineSupervisor(new DiscoveryFileProbe(Paths.EngineJson, Engine.ClientOptions), Launcher, SupervisorOptions);
        Store = new EngineStore(Supervisor, new EngineStoreOptions
        {
            Client = Engine.ClientOptions,
            Reconnect = new ReconnectPolicy(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(100)),
            IncludeHistory = true,
        });
        Session = new EngineSession(Supervisor, Store, waitForExit: WaitForExitAsync);
        Languages = new LanguageSwitcher(Localization, Preferences, Session);
        Format = new DisplayFormatter(Localization, TimeZoneInfo.Utc);
        Queue = new QueueViewModel(Session, Localization, Format, Shell, Prompts, new WatcherViewedMarks(Preferences));
        Details = new ItemDetailsViewModel(Session, Queue, Localization, Format);
        ViewModel = new MainWindowViewModel(
            Session, Localization, Languages, new NoDiagnosticsExporter(), Shell, Paths, Queue, Details, AddDialog, new NoSettingsWindow(), SupervisorOptions);
    }

    public static EngineSupervisorOptions SupervisorOptions { get; } = new()
    {
        StartTimeout = TimeSpan.FromSeconds(2),
        RetryDelay = TimeSpan.FromMilliseconds(50),
        PollInterval = TimeSpan.FromMilliseconds(20),

        // Every connection counts as stable, so each loss starts again from the first attempt.
        StableConnection = TimeSpan.Zero,
    };

    public string DataRoot { get; }

    /// <summary>The PIDs an update waited on to exit (the fake engine has this process's PID).</summary>
    public IReadOnlyList<int> WaitedForExit => [.. _waitedForExit];

    public FakeEngine Engine { get; }

    public AppPaths Paths { get; }

    public AppPreferencesStore Preferences { get; }

    public LocalizationService Localization { get; } = new();

    public FakeLauncher Launcher { get; }

    public EngineSupervisor Supervisor { get; }

    public EngineStore Store { get; }

    public EngineSession Session { get; }

    public LanguageSwitcher Languages { get; }

    public RecordingShell Shell { get; } = new();

    public RecordingPrompts Prompts { get; } = new();

    public RecordingAddDialog AddDialog { get; } = new();

    public DisplayFormatter Format { get; }

    public QueueViewModel Queue { get; }

    public ItemDetailsViewModel Details { get; }

    public MainWindowViewModel ViewModel { get; }

    /// <summary>Reads view-model state while the store does not change it (it changes on its own thread in tests).</summary>
    public T Read<T>(Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (Store.SyncRoot)
        {
            return read();
        }
    }

    /// <summary>Waits until the condition holds, checked while the store does not change.</summary>
    public Task Until(Func<bool> condition, string? because = null) => Eventually.True(() => Read(condition), because);

    /// <summary>The fake engine "exits" when it stops (after <c>POST /engine/shutdown</c>).</summary>
    private Task<bool> WaitForExitAsync(int pid, TimeSpan timeout, CancellationToken cancellationToken)
    {
        _waitedForExit.Enqueue(pid);
        return Task.FromResult(!Engine.IsRunning);
    }

    public async Task StartAndWaitAsync()
    {
        Session.Start();
        await Eventually.True(() => ViewModel.Status == EngineConnectionStatus.Connected, "The shell did not connect.");
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<int> _waitedForExit = new();

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        Engine.Kill();
        try
        {
            Directory.Delete(DataRoot, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder; not worth failing a test over.
        }
    }
}

public sealed class RecordingShell : IShellLauncher
{
    private readonly List<string> _opened = [];

    /// <summary>What was opened: a folder's path, <c>file:</c> and <c>select:</c> paths.</summary>
    public IReadOnlyList<string> Opened => _opened;

    /// <summary>What opening a file or showing it answers.</summary>
    public bool Succeeds { get; set; } = true;

    public bool OpenFolder(string path)
    {
        _opened.Add(path);
        return true;
    }

    public bool OpenFile(string path)
    {
        _opened.Add("file:" + path);
        return Succeeds;
    }

    public bool ShowInFolder(string path)
    {
        _opened.Add("select:" + path);
        return Succeeds;
    }
}

public sealed class RecordingPrompts : IUserPrompts
{
    private readonly List<string> _asked = [];

    public IReadOnlyList<string> Asked => _asked;

    public bool Answer { get; set; } = true;

    /// <summary>The clipboard's text: what was copied, or what a test put there.</summary>
    public string? Clipboard { get; set; }

    /// <summary>What <see cref="PickFolder"/> answers; null is cancel.</summary>
    public string? FolderAnswer { get; set; }

    public bool Confirm(string title, string message)
    {
        _asked.Add(title + ": " + message);
        return Answer;
    }

    /// <summary>False plays a clipboard another app holds.</summary>
    public bool CopySucceeds { get; set; } = true;

    public bool CopyText(string text)
    {
        if (!CopySucceeds)
        {
            return false;
        }

        Clipboard = text;
        return true;
    }

    public string? ReadText() => Clipboard;

    public string? PickFolder(string? initialFolder)
    {
        _asked.Add("folder: " + initialFolder);
        return FolderAnswer;
    }

    /// <summary>What <see cref="PickFile"/> answers; null is cancel.</summary>
    public string? FileAnswer { get; set; }

    public string? PickFile(string filter)
    {
        _asked.Add("file: " + filter);
        return FileAnswer;
    }

    /// <summary>What <see cref="PickSaveFile"/> answers; null is cancel.</summary>
    public string? SaveAnswer { get; set; }

    public string? PickSaveFile(string fileName, string filter)
    {
        _asked.Add("save: " + fileName);
        return SaveAnswer;
    }

    public void ShowError(string title, string message) => _asked.Add("error: " + title + ": " + message);
}

/// <summary>A picker "window": <see cref="OnPick"/> plays the user (checks, opens tabs) and answers confirm or cancel.</summary>
public sealed class FakePlaylistPicker : IPlaylistPicker
{
    private readonly List<PlaylistPickerViewModel> _shown = [];

    public IReadOnlyList<PlaylistPickerViewModel> Shown => _shown;

    /// <summary>By default the user confirms what is checked.</summary>
    public Func<PlaylistPickerViewModel, bool> OnPick { get; set; } = _ => true;

    public bool Pick(PlaylistPickerViewModel picker)
    {
        _shown.Add(picker);
        return OnPick(picker);
    }
}

public sealed class RecordingAddDialog : IAddItemsDialog
{
    public int Shown { get; private set; }

    public void Show() => Shown++;
}
