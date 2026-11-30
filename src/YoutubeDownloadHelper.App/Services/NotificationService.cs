using YoutubeDownloadHelper.Contracts.Events;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The app's toasts (PLAN.md §7.3): one for each <c>notify</c> event, in the UI language at the time, and what a click
/// does. A click is handled on the UI context when one is given.
/// </summary>
public sealed class NotificationService
{
    private readonly LocalizationService _localization;
    private readonly IToastPresenter _presenter;
    private readonly IShellLauncher _shell;
    private readonly AppEvents _events;
    private readonly SynchronizationContext? _uiContext;

    public NotificationService(
        EngineSession session,
        LocalizationService localization,
        IToastPresenter presenter,
        IShellLauncher shell,
        AppEvents events,
        SynchronizationContext? uiContext = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(presenter);
        _localization = localization;
        _presenter = presenter;
        _shell = shell;
        _events = events;
        _uiContext = uiContext;
        session.Store.Notified += (_, notify) => Notify(notify);
        presenter.Activated += (_, activation) => Dispatch(activation);
    }

    /// <summary>Shows the toast for a <c>notify</c> event; false when the app does not know its code.</summary>
    public bool Notify(NotifyData notify)
    {
        if (ToastMapper.Map(notify, _localization) is not { } toast)
        {
            return false;
        }

        _presenter.Show(toast);
        return true;
    }

    /// <summary>Announces an app update (<see cref="UpdateService"/> calls this).</summary>
    public void NotifyUpdateAvailable(string version) => _presenter.Show(ToastMapper.UpdateAvailable(version, _localization));

    /// <summary>Does what a click on a toast does.</summary>
    public void Activate(ToastActivation activation)
    {
        ArgumentNullException.ThrowIfNull(activation);
        switch (activation.Action)
        {
            case ToastAction.OpenFolder when !string.IsNullOrEmpty(activation.Argument):
                // Falls back to the folder when the file has gone; the window when even that fails.
                if (!_shell.ShowInFolder(activation.Argument))
                {
                    _events.RequestShowWindow();
                }

                break;

            case ToastAction.Login:
                _events.RequestLogin();
                break;

            case ToastAction.Update:
                _events.RequestUpdate();
                break;

            default:
                _events.RequestShowWindow();
                break;
        }
    }

    private void Dispatch(ToastActivation activation)
    {
        if (_uiContext is null)
        {
            Activate(activation);
        }
        else
        {
            _uiContext.Post(_ => Activate(activation), null);
        }
    }
}
