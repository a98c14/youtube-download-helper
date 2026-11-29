using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YoutubeDownloadHelper.App.Services;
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
    /// the app quits. #54's tray menu calls this too.
    /// </summary>
    public async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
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

        _window = _services.GetRequiredService<MainWindow>();
        _window.CloseRequested += (_, _) => _ = ExitAsync();
        if (_options.Minimized)
        {
            // Until the tray (#54): on the taskbar, not in front.
            _window.ShowActivated = false;
            _window.WindowState = WindowState.Minimized;
        }

        _window.Show();
        _instance.Activated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!_exiting)
            {
                _window?.BringToFront();
            }
        });

        _session = _services.GetRequiredService<EngineSession>();
        _session.Start();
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
