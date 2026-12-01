using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>Records the toasts instead of showing them; <see cref="Click"/> plays a click on one.</summary>
public sealed class FakeToastPresenter : IToastPresenter
{
    private readonly List<AppToast> _shown = [];

    public event EventHandler<ToastActivation>? Activated;

    public IReadOnlyList<AppToast> Shown
    {
        get
        {
            lock (_shown)
            {
                return [.. _shown];
            }
        }
    }

    public void Show(AppToast toast)
    {
        lock (_shown)
        {
            _shown.Add(toast);
        }
    }

    public void Click(AppToast toast) => Activated?.Invoke(this, new ToastActivation(toast.Action, toast.Argument));
}

/// <summary>Counts the app-wide requests.</summary>
public sealed class AppEventLog
{
    public AppEventLog(AppEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        events.ShowWindowRequested += (_, _) => ShowWindow++;
        events.LoginRequested += (_, _) => Login++;
        events.UpdateRequested += (_, _) => Update++;
        events.ExitRequested += (_, _) => Exit++;
    }

    public int ShowWindow { get; private set; }

    public int Login { get; private set; }

    public int Update { get; private set; }

    public int Exit { get; private set; }
}
