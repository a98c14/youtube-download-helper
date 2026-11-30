namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// The Settings window (PLAN.md §7.2), opened from the toolbar. #55 implements it; until then
/// <see cref="NoSettingsWindow"/> leaves the toolbar button disabled.
/// </summary>
public interface ISettingsWindow
{
    bool IsAvailable { get; }

    /// <summary>Shows the window (or brings it to the front).</summary>
    void Show();
}

public sealed class NoSettingsWindow : ISettingsWindow
{
    public bool IsAvailable => false;

    public void Show()
    {
    }
}
