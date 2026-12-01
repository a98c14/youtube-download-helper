using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// The first-run wizard (PLAN.md §7.2): language → welcome → download folder → tools → YouTube login → start with
/// Windows → done. Each page applies its choice when the user moves on with Next; Skip moves on without it. Finishing
/// the wizard, or closing it, stores that it ran (<see cref="AppPreferences.FirstRunCompleted"/>), so it is not shown
/// again; everything it sets is also in Settings.
/// </summary>
public sealed partial class FirstRunViewModel : ObservableObject, IDisposable
{
    private readonly FirstRunServices _services;
    private bool _completed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(StepText), nameof(IsLastPage), nameof(CanSkip))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(NextCommand), nameof(SkipCommand))]
    private int _index;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(NextCommand), nameof(SkipCommand))]
    private bool _isBusy;

    public FirstRunViewModel(FirstRunServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Pages =
        [
            new LanguagePageViewModel(services),
            new WelcomePageViewModel(services),
            new FolderPageViewModel(services),
            new ToolsPageViewModel(services),
            new LoginPageViewModel(services),
            new AutostartPageViewModel(services),
            new DonePageViewModel(services),
        ];
        _services.Localization.LanguageChanged += OnLanguageChanged;
        Pages[0].Enter();
    }

    /// <summary>The wizard is done (Finish): the window closes.</summary>
    public event EventHandler? Completed;

    public IReadOnlyList<FirstRunPageViewModel> Pages { get; }

    public FirstRunPageViewModel CurrentPage => Pages[Index];

    public string StepText => _services.Localization.Format(nameof(Strings.FirstRun_Step), Index + 1, Pages.Count);

    public bool IsLastPage => Index == Pages.Count - 1;

    public bool CanSkip => CurrentPage.CanSkip;

    /// <summary>Whether the wizard should be shown: it has not run yet.</summary>
    public static bool IsNeeded(AppPreferencesStore preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return !preferences.Load().FirstRunCompleted;
    }

    /// <summary>
    /// Stores that the wizard ran (Finish, or the window was closed); false when <c>app.json</c> could not be written.
    /// </summary>
    public bool MarkCompleted()
    {
        if (_completed)
        {
            return true;
        }

        _completed = _services.Preferences.Update(p => p with { FirstRunCompleted = true });
        return _completed;
    }

    public void Dispose()
    {
        _services.Localization.LanguageChanged -= OnLanguageChanged;
        foreach (var page in Pages.OfType<IDisposable>())
        {
            page.Dispose();
        }
    }

    private bool CanGoBack() => Index > 0 && !IsBusy;

    private bool CanGoNext() => !IsBusy;

    private bool CanSkipPage() => CurrentPage.CanSkip && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back() => MoveTo(Index - 1);

    /// <summary>Applies the page's choice and moves on; on the last page, finishes the wizard.</summary>
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        IsBusy = true;
        bool leave;
        try
        {
            leave = await CurrentPage.LeaveAsync();
        }
        finally
        {
            IsBusy = false;
        }

        if (!leave)
        {
            return;
        }

        if (IsLastPage)
        {
            MarkCompleted();
            Completed?.Invoke(this, EventArgs.Empty);
            return;
        }

        MoveTo(Index + 1);
    }

    /// <summary>Moves on without applying the page's choice (optional pages only).</summary>
    [RelayCommand(CanExecute = nameof(CanSkipPage))]
    private void Skip() => MoveTo(Index + 1);

    private void MoveTo(int index)
    {
        Index = Math.Min(index, Pages.Count - 1);
        CurrentPage.Enter();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var page in Pages)
        {
            page.RefreshTexts();
        }

        OnPropertyChanged(nameof(StepText));
    }
}

/// <summary>What the wizard's pages use.</summary>
public sealed record FirstRunServices(
    EngineSession Session,
    LocalizationService Localization,
    LanguageSwitcher Languages,
    IAutostart Autostart,
    IUserPrompts Prompts,
    AccountService Account,
    IWebView2Runtime WebView2,
    AppPreferencesStore Preferences);

/// <summary>One page of the first-run wizard.</summary>
public abstract partial class FirstRunPageViewModel(LocalizationService localization, string titleKey) : ObservableObject
{
    protected LocalizationService Localization { get; } = localization;

    /// <summary>The page's resource key (<c>FirstRun_Welcome</c>, …); also identifies it.</summary>
    public string Key { get; } = titleKey;

    public string Title => Localization[Key];

    /// <summary>The one line under the title in the wizard's header (<c>&lt;Key&gt;Subtitle</c>).</summary>
    public string Subtitle => Localization[Key + "Subtitle"];

    /// <summary>Whether the page is optional: Skip moves on without applying it.</summary>
    public virtual bool CanSkip => false;

    /// <summary>What went wrong on the page, or a note; null for none.</summary>
    [ObservableProperty]
    private string? _message;

    [ObservableProperty]
    private bool _messageIsError;

    /// <summary>The page is shown (again).</summary>
    public virtual void Enter()
    {
    }

    /// <summary>Applies the page's choice (Next); false, with a <see cref="Message"/>, to stay on the page.</summary>
    public virtual Task<bool> LeaveAsync() => Task.FromResult(true);

    /// <summary>The UI language changed: texts the view model makes itself are made again.</summary>
    public virtual void RefreshTexts()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
    }

    protected void Report(string? message, bool isError)
    {
        MessageIsError = isError;
        Message = message;
    }
}
