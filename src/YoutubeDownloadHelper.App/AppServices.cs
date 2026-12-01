using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.ViewModels;
using YoutubeDownloadHelper.App.Views;
using YoutubeDownloadHelper.Client.Events;
using YoutubeDownloadHelper.Client.Store;

namespace YoutubeDownloadHelper.App;

/// <summary>The app's services. Later chunks add theirs here (and replace the no-op seams).</summary>
public static class AppServices
{
    /// <summary>
    /// The store reconnects quickly: the engine is local, and after the error panel's Try again the engine should be
    /// picked up within a couple of seconds.
    /// </summary>
    public static ReconnectPolicy StoreReconnect { get; } = new(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(2));

    /// <param name="options">The command line.</param>
    /// <param name="paths">The app's folders.</param>
    /// <param name="loggerFactory">The app log (not disposed by the container).</param>
    /// <param name="uiContext">The UI thread's context: the store changes its collections there.</param>
    public static ServiceProvider Build(AppOptions options, AppPaths paths, ILoggerFactory loggerFactory, SynchronizationContext uiContext)
    {
        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddSingleton(paths);
        services.AddSingleton(loggerFactory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<LocalizationService>();
        services.AddSingleton<DisplayFormatter>();
        services.AddSingleton(new AppPreferencesStore(paths.PreferencesFile));

        services.AddSingleton(new EngineSupervisorOptions());
        services.AddSingleton<IEngineProbe>(new DiscoveryFileProbe(paths.EngineJson));
        services.AddSingleton<IEngineLauncher>(new ProcessEngineLauncher(EngineLaunchOptions.From(options, paths)));
        services.AddSingleton<EngineSupervisor>();
        services.AddSingleton(sp => new EngineStore(
            sp.GetRequiredService<EngineSupervisor>(),
            new EngineStoreOptions { SynchronizationContext = uiContext, Reconnect = StoreReconnect, IncludeHistory = true }));
        services.AddSingleton(sp => new EngineSession(
            sp.GetRequiredService<EngineSupervisor>(),
            sp.GetRequiredService<EngineStore>(),
            uiContext,
            sp.GetRequiredService<ILogger<EngineSession>>()));
        services.AddSingleton<LanguageSwitcher>();
        services.AddSingleton<CloseToTraySetting>();
        services.AddSingleton<AppEvents>();
        services.AddSingleton<IToastPresenter, ToolkitToastPresenter>();
        services.AddSingleton(sp => new NotificationService(
            sp.GetRequiredService<EngineSession>(),
            sp.GetRequiredService<LocalizationService>(),
            sp.GetRequiredService<IToastPresenter>(),
            sp.GetRequiredService<IShellLauncher>(),
            sp.GetRequiredService<AppEvents>(),
            uiContext));

        // App updates (PLAN.md §9): UpdateService answers AppEvents' update request; Settings → Updates binds to it.
        services.AddSingleton<IAppUpdater, VelopackAppUpdater>();
        services.AddSingleton(sp => new UpdateService(
            sp.GetRequiredService<IAppUpdater>(),
            sp.GetRequiredService<EngineSession>(),
            sp.GetRequiredService<AppEvents>(),
            sp.GetRequiredService<NotificationService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<UpdateService>>(),
            uiContext));

        // Export diagnostics (PLAN.md §10). AppEvents' login request is answered by AccountService.
        services.AddSingleton<IDiagnosticsExporter>(sp => new DiagnosticsExporter(
            sp.GetRequiredService<EngineSession>(),
            sp.GetRequiredService<AppPaths>(),
            sp.GetRequiredService<IUserPrompts>(),
            sp.GetRequiredService<IShellLauncher>(),
            sp.GetRequiredService<LocalizationService>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<UpdateService>(),
            sp.GetRequiredService<ILogger<DiagnosticsExporter>>()));
        services.AddSingleton<IAddItemsDialog, AddItemsDialog>();
        services.AddSingleton<IAutostart>(sp => new RegistryAutostart(sp.GetRequiredService<AppPaths>()));
        services.AddSingleton(sp => new WebViewProfile(sp.GetRequiredService<AppPaths>().WebViewProfileDir));
        services.AddSingleton<IBrowserLogin, WebView2BrowserLogin>();

        // The background browser cookie refresh (PLAN.md §5.7 point 4): every 24 h and on auth.refreshRequested.
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        services.AddSingleton<IBrowserCookieRefresher>(sp => new HiddenCookieRefresher(dispatcher, sp.GetRequiredService<ILogger<HiddenCookieRefresher>>()));
        services.AddSingleton<IAuthRefreshClient>(sp => new EngineAuthRefreshClient(sp.GetRequiredService<EngineSession>()));
        services.AddSingleton(sp => new CookieRefreshService(
            sp.GetRequiredService<IAuthRefreshClient>(),
            sp.GetRequiredService<IBrowserCookieRefresher>(),
            sp.GetRequiredService<WebViewProfile>(),
            sp.GetRequiredService<AppPreferencesStore>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<CookieRefreshService>>()));
        services.AddSingleton(sp => new AccountService(
            sp.GetRequiredService<EngineSession>(),
            sp.GetRequiredService<IBrowserLogin>(),
            sp.GetRequiredService<LocalizationService>(),
            sp.GetRequiredService<AppEvents>(),
            sp.GetRequiredService<ILogger<AccountService>>()));
        services.AddSingleton<SettingsServices>();

        // The first-run wizard (PLAN.md §7.2), and the WebView2 runtime it installs when missing (PLAN.md §9).
        services.AddSingleton<IWebView2Runtime>(sp => new EvergreenWebView2Runtime(sp.GetRequiredService<ILogger<EvergreenWebView2Runtime>>()));
        services.AddSingleton<FirstRunServices>();
        services.AddSingleton<ISettingsWindow, WpfSettingsWindow>();
        services.AddSingleton<IShellLauncher, ShellLauncher>();
        services.AddSingleton<IUserPrompts, WpfUserPrompts>();
        services.AddSingleton<IPlaylistPicker, WpfPlaylistPicker>();
        services.AddSingleton(sp => new WatcherViewedMarks(sp.GetRequiredService<AppPreferencesStore>()));
        services.AddSingleton<IWatcherEditor, WpfWatcherEditor>();
        services.AddSingleton<IWatchersWindow, WpfWatchersWindow>();

        services.AddSingleton<QueueViewModel>();
        services.AddSingleton<ItemDetailsViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddSingleton<TrayViewModel>();
        services.AddSingleton<TrayIcon>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
