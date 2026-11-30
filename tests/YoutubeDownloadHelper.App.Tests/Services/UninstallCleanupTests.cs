using Microsoft.Win32;
using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Tests.Services;

/// <summary>Velopack's uninstall hook removes the autostart entry and the toast registration (PLAN.md §9).</summary>
public sealed class UninstallCleanupTests : IDisposable
{
    private readonly string _keyPath = @"Software\YoutubeDownloadHelper.Tests-" + Guid.NewGuid().ToString("N");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);

    [Fact]
    public void It_removes_the_run_entry_and_the_toast_registration()
    {
        var autostart = new RegistryAutostart(new AppPaths(@"C:\Veri", @"C:\Kurulum\current"), _keyPath);
        Assert.True(autostart.Set(true));
        var toastsRemoved = false;

        UninstallCleanup.Run(autostart, () => toastsRemoved = true);

        Assert.False(autostart.IsEnabled);
        Assert.True(toastsRemoved);
    }

    [Fact]
    public void A_failing_step_does_not_stop_the_other_or_the_uninstall()
    {
        var toastsRemoved = false;
        UninstallCleanup.Run(new ThrowingAutostart(), () => toastsRemoved = true);
        Assert.True(toastsRemoved);

        var autostart = new RegistryAutostart(new AppPaths(@"C:\Veri", @"C:\Kurulum\current"), _keyPath);
        Assert.True(autostart.Set(true));
        UninstallCleanup.Run(autostart, () => throw new InvalidOperationException("toast"));
        Assert.False(autostart.IsEnabled);
    }

    private sealed class ThrowingAutostart : IAutostart
    {
        public bool IsEnabled => true;

        public bool Set(bool enabled) => throw new InvalidOperationException("registry");
    }
}
