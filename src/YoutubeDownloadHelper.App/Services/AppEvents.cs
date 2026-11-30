namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Requests from anywhere in the app (a toast click, the tray menu) that another part answers.
/// <see cref="AccountService"/> handles <see cref="LoginRequested"/>. Seam for a later chunk: the app update flow (#62)
/// handles <see cref="UpdateRequested"/>; until then nothing does.
/// </summary>
public sealed class AppEvents
{
    /// <summary>Show the main window in front (the app handles it).</summary>
    public event EventHandler? ShowWindowRequested;

    /// <summary>The user wants to log in to YouTube (e.g. clicked the "login expired" toast).</summary>
    public event EventHandler? LoginRequested;

    /// <summary>The user wants to install the app update a toast announced.</summary>
    public event EventHandler? UpdateRequested;

    /// <summary>The app's Exit (PLAN.md §7.4; the app handles it).</summary>
    public event EventHandler? ExitRequested;

    public void RequestShowWindow() => ShowWindowRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Also shows the main window, so the login has something to open over.</summary>
    public void RequestLogin()
    {
        RequestShowWindow();
        LoginRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RequestUpdate()
    {
        RequestShowWindow();
        UpdateRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);
}
