using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;

namespace YoutubeDownloadHelper.App;

public partial class App : Application
{
    private readonly AppOptions _options;
    private readonly AppPaths _paths;
    private readonly SingleInstance _instance;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private ServiceProvider? _services;
    private MainWindow? _window;
    private EngineSession? _session;
    private TrayIcon? _tray;
    private FirstRunWindow? _firstRun;
    private bool _firstRunPending;
    private bool _exiting;

    public App(AppOptions options, AppPaths paths, SingleInstance instance, ILoggerFactory loggerFactory)
    {
        _options = options;
        _paths = paths;
        _instance = instance;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<App>();
    }

    /// <summary>
    /// The app's Exit (PLAN.md §7.4): the engine is asked to shut down unless "keep downloading after Exit" is on, then
    /// the app quits. The tray menu's Exit, and the close button when close-to-tray is off.
    /// </summary>
    public async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        if (_tray is not null)
        {
            _tray.Visible = false;
        }

        try
        {
            if (_session is not null)
            {
                await _session.ExitAsync();
            }

            if (_services is not null)
            {
                await _services.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            AppLog.ExitFailed(_logger, ex);
        }

        _firstRun?.Close();
        if (_window is not null)
        {
            _window.AllowClose = true;
            _window.Close();
        }

        Shutdown();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => AppLog.Unobserved(_logger, args.Exception);

        _services = AppServices.Build(_options, _paths, _loggerFactory, SynchronizationContext.Current
            ?? throw new InvalidOperationException("WPF has not set up its synchronization context."));

        // Before any window: every Loc binding uses this service, and the switcher applies the last language.
        LocExtension.Source = _services.GetRequiredService<LocalizationService>();
        _services.GetRequiredService<LanguageSwitcher>();

        var events = _services.GetRequiredService<AppEvents>();
        events.ShowWindowRequested += (_, _) => ShowWindow();
        events.ExitRequested += (_, _) => _ = ExitAsync();

        // Before the session starts: a click on a toast that launched the app arrives once this subscribes.
        _services.GetRequiredService<NotificationService>();
        var closeToTray = _services.GetRequiredService<CloseToTraySetting>();

        _window = _services.GetRequiredService<MainWindow>();
        _window.CloseRequested += (_, _) =>
        {
            if (closeToTray.Value)
            {
                _window.Hide();
            }
            else
            {
                _ = ExitAsync();
            }
        };

        _tray = _services.GetRequiredService<TrayIcon>();
        _tray.Visible = true;

        // --minimized (autostart) and a launch by a toast click start in the tray. The first-run wizard (PLAN.md §7.2)
        // shows instead of the main window, the first time a window is shown: such a launch keeps it for later.
        _firstRunPending = FirstRunViewModel.IsNeeded(_services.GetRequiredService<AppPreferencesStore>());
        if (!_options.Minimized && !_options.ToastActivated)
        {
            ShowWindow();
        }

        _instance.Activated += (_, _) => Dispatcher.BeginInvoke(ShowWindow);

        _session = _services.GetRequiredService<EngineSession>();
        _session.Start();

        // Checks now and every 6 h (PLAN.md §9); answers the update toast's click.
        _services.GetRequiredService<UpdateService>().Start();

        // The 24 h browser cookie refresh and answering auth.refreshRequested (PLAN.md §5.7, §7.4).
        _services.GetRequiredService<CookieRefreshService>().Start();
    }

    private void ShowWindow()
    {
        if (_exiting)
        {
            return;
        }

        if (_firstRun is not null)
        {
            _firstRun.Activate();
        }
        else if (_firstRunPending && _services is not null)
        {
            ShowFirstRun(_services);
        }
        else
        {
            _window?.BringToFront();
        }
    }

    /// <summary>The first-run wizard; the main window shows once it is closed.</summary>
    private void ShowFirstRun(ServiceProvider services)
    {
        _firstRunPending = false;
        _firstRun = new FirstRunWindow(new FirstRunViewModel(services.GetRequiredService<FirstRunServices>()));
        _firstRun.Closed += (_, _) =>
        {
            _firstRun = null;
            ShowWindow();
        };
        _firstRun.Show();
        _firstRun.Activate();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Unhandled(_logger, e.Exception);

        // Keep the app alive: the engine runs on its own, and a broken view should not end the session.
        e.Handled = true;
    }
}

internal static partial class AppLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Exit did not complete cleanly")]
    public static partial void ExitFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception on the UI thread")]
    public static partial void Unhandled(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unobserved task exception")]
    public static partial void Unobserved(ILogger logger, Exception exception);
}
