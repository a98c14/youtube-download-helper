using Microsoft.Toolkit.Uwp.Notifications;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// What Velopack's uninstall hook removes (PLAN.md §9): the autostart entry and the toast registration. It runs with
/// no UI and is killed after 30 s, and the uninstall goes on regardless, so each step is best effort. The data folder
/// is outside the install root and is kept, so a reinstall picks it up.
/// </summary>
public static class UninstallCleanup
{
    /// <summary>The real cleanup: the HKCU Run entry and <see cref="ToastNotificationManagerCompat.Uninstall"/>.</summary>
    public static void Run() => Run(new RegistryAutostart(new AppPaths()), ToastNotificationManagerCompat.Uninstall);

    /// <summary>Turns autostart off and removes the toast registration; a failing step does not stop the other.</summary>
    public static void Run(IAutostart autostart, Action removeToastRegistration)
    {
        ArgumentNullException.ThrowIfNull(autostart);
        ArgumentNullException.ThrowIfNull(removeToastRegistration);
        try
        {
            autostart.Set(false);
        }
#pragma warning disable CA1031 // Nothing can be shown during an uninstall, and it must not fail.
        catch (Exception)
        {
        }

        try
        {
            removeToastRegistration();
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }
}
