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
        });
        Session = new EngineSession(Supervisor, Store);
        Languages = new LanguageSwitcher(Localization, Preferences, Session);
        ViewModel = new MainWindowViewModel(Session, Localization, Languages, new NoDiagnosticsExporter(), Shell, Paths, SupervisorOptions);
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

    public MainWindowViewModel ViewModel { get; }

    public async Task StartAndWaitAsync()
    {
        Session.Start();
        await Eventually.True(() => ViewModel.Status == EngineConnectionStatus.Connected, "The shell did not connect.");
    }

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

    public IReadOnlyList<string> Opened => _opened;

    public bool OpenFolder(string path)
    {
        _opened.Add(path);
        return true;
    }
}
