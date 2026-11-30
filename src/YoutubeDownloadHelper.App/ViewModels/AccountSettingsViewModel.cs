using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Client.Store;

namespace YoutubeDownloadHelper.App.ViewModels;

/// <summary>
/// Account (PLAN.md §7.2, §5.7): the login status, Log in, Log out and Import cookies.txt. These act at once (through
/// <see cref="AccountService"/>), not on OK or Apply.
/// </summary>
public sealed partial class AccountSettingsViewModel : SettingsPageViewModel, IDisposable
{
    private readonly SettingsServices _services;
    private readonly AccountService _account;

    public AccountSettingsViewModel(SettingsServices services)
        : base(services.Localization, nameof(Strings.Settings_Account))
    {
        _services = services;
        _account = services.Account;
        _services.Session.Store.PropertyChanged += OnStorePropertyChanged;
        _account.PropertyChanged += OnAccountPropertyChanged;
    }

    /// <summary>The login status, with the account name when it is known.</summary>
    public string StatusText => _account.StatusText(_services.Session.Store.Auth);

    public bool IsBusy => _account.IsBusy;

    /// <summary>How the last login, import or log out went.</summary>
    public string? Message => _account.Message;

    public bool MessageIsError => _account.Failed;

    public bool CanRun => !_account.IsBusy;

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(StatusText));
    }

    public void Dispose()
    {
        _services.Session.Store.PropertyChanged -= OnStorePropertyChanged;
        _account.PropertyChanged -= OnAccountPropertyChanged;
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task LogInAsync() => _account.LogInAsync();

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task LogOutAsync()
    {
        if (_services.Prompts.Confirm(Localization[nameof(Strings.Account_ConfirmLogOutTitle)], Localization[nameof(Strings.Account_ConfirmLogOut)]))
        {
            await _account.LogOutAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ImportAsync()
    {
        if (_services.Prompts.PickFile(Localization[nameof(Strings.Account_ImportFilter)]) is { } path)
        {
            await _account.ImportFileAsync(path);
        }
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EngineStore.Auth) or null or "")
        {
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private void OnAccountPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(MessageIsError));
        OnPropertyChanged(nameof(CanRun));
        LogInCommand.NotifyCanExecuteChanged();
        LogOutCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
    }
}
