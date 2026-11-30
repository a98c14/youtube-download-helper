using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts.Settings;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The Settings window (PLAN.md §7.2): a list of pages. The engine's settings (<c>GET/PATCH /settings</c>) are read when
/// the window opens; OK and Apply validate every page, send what changed in one <c>PATCH</c>, then apply what only the
/// app keeps (start with Windows, the close-to-tray copy, the UI language). To add a page, derive from
/// <see cref="SettingsPageViewModel"/>, add a <c>DataTemplate</c> for it in <c>SettingsWindow.xaml</c>, and list it in
/// <see cref="Create"/>.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly EngineSession _session;
    private readonly LocalizationService _localization;

    [ObservableProperty]
    private SettingsPageViewModel _selectedPage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(OkCommand))]
    private bool _isLoaded;

    [ObservableProperty]
    private string? _message;

    public SettingsViewModel(EngineSession session, LocalizationService localization, IReadOnlyList<SettingsPageViewModel> pages)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(pages);
        _session = session;
        _localization = localization;
        Pages = pages;
        _selectedPage = pages[0];
        _localization.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>OK saved everything: the window closes.</summary>
    public event EventHandler? Completed;

    public IReadOnlyList<SettingsPageViewModel> Pages { get; }

    /// <summary>The window's pages, in order.</summary>
    public static SettingsViewModel Create(SettingsServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var general = new GeneralSettingsViewModel(services);
        return new SettingsViewModel(services.Session, services.Localization,
        [
            general,
            new DownloadsSettingsViewModel(services, general),

            new AccountSettingsViewModel(services),

            // #63 fills Updates.
            new PlaceholderSettingsViewModel(services.Localization, nameof(Strings.Settings_Updates)),
            new AdvancedSettingsViewModel(services),
        ]);
    }

    /// <summary>Reads the engine's settings into every page; without an engine the pages stay read-only.</summary>
    public async Task LoadAsync()
    {
        Message = null;
        if (_session.Store.Client is not { } client)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return;
        }

        try
        {
            var settings = await client.GetSettingsAsync();
            Load(settings, client);
            IsLoaded = true;
        }
        catch (Exception ex) when (ex is EngineApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            Message = Problem(ex);
        }
    }

    public void Dispose()
    {
        _localization.LanguageChanged -= OnLanguageChanged;
        foreach (var page in Pages.OfType<IDisposable>())
        {
            page.Dispose();
        }
    }

    [RelayCommand(CanExecute = nameof(IsLoaded))]
    private Task ApplyAsync() => SaveAsync();

    [RelayCommand(CanExecute = nameof(IsLoaded))]
    private async Task OkAsync()
    {
        if (await SaveAsync())
        {
            Completed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Validates, sends the changes, then applies the app's own settings; false (with a message) when it failed.</summary>
    private async Task<bool> SaveAsync()
    {
        Message = null;
        foreach (var page in Pages)
        {
            if (page.Validate() is { } error)
            {
                SelectedPage = page;
                Message = error;
                return false;
            }
        }

        if (_session.Store.Client is not { } client)
        {
            Message = _localization[nameof(Strings.Notice_EngineUnreachable)];
            return false;
        }

        try
        {
            var patch = Pages.Aggregate(new SettingsPatch(), (current, page) => page.AddChanges(current));
            var saved = patch == new SettingsPatch() ? await client.GetSettingsAsync() : await client.PatchSettingsAsync(patch);
            string? problem = null;
            foreach (var page in Pages)
            {
                problem ??= await page.ApplyAsync(saved);
            }

            Load(saved, client);
            Message = problem;
            return problem is null;
        }
        catch (Exception ex) when (ex is EngineApiException or HttpRequestException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            Message = Problem(ex);
            return false;
        }
    }

    private void Load(SettingsInfo settings, EngineClient client)
    {
        foreach (var page in Pages)
        {
            page.Load(settings, client);
        }
    }

    private string Problem(Exception ex) => ex is EngineApiException api
        ? _localization.Localize(api.Error)
        : _localization[nameof(Strings.Notice_EngineUnreachable)];

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var page in Pages)
        {
            page.RefreshTexts();
        }
    }
}

/// <summary>What the Settings pages use (one bundle, so adding a page does not change the window's constructor).</summary>
public sealed record SettingsServices(
    EngineSession Session,
    LocalizationService Localization,
    LanguageSwitcher Languages,
    CloseToTraySetting CloseToTray,
    IAutostart Autostart,
    IUserPrompts Prompts,
    IShellLauncher Shell,
    IDiagnosticsExporter Diagnostics,
    AppPaths Paths,
    TimeProvider Time,
    AccountService Account);

/// <summary>One page of the Settings window.</summary>
public abstract partial class SettingsPageViewModel(LocalizationService localization, string titleKey) : ObservableObject
{
    protected LocalizationService Localization { get; } = localization;

    /// <summary>The page's resource key (<c>Settings_General</c>, …); also identifies it.</summary>
    public string Key { get; } = titleKey;

    public string Title => Localization[Key];

    /// <summary>Shows the engine's settings (when the window opens and after each save).</summary>
    public virtual void Load(SettingsInfo settings, EngineClient client)
    {
    }

    /// <summary>The first invalid value, as a message for the user; null when the page is valid.</summary>
    public virtual string? Validate() => null;

    /// <summary>Adds the engine settings this page changed to <paramref name="patch"/>.</summary>
    public virtual SettingsPatch AddChanges(SettingsPatch patch) => patch;

    /// <summary>Applies what the app keeps itself, once the engine saved; a message when that failed.</summary>
    public virtual Task<string?> ApplyAsync(SettingsInfo saved) => Task.FromResult<string?>(null);

    /// <summary>The UI language changed: texts the view model makes itself are made again.</summary>
    public virtual void RefreshTexts() => OnPropertyChanged(nameof(Title));
}

/// <summary>A page a later issue fills (Updates: #63).</summary>
public sealed class PlaceholderSettingsViewModel(LocalizationService localization, string titleKey)
    : SettingsPageViewModel(localization, titleKey);
