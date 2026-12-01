using System.IO;
using System.Reflection;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.App.Tests;

public sealed class AssemblyIdentityTests
{
    private static readonly Assembly App = typeof(App).Assembly;

    [Fact]
    public void App_product_is_the_display_name() =>
        Assert.Equal(AppIdentity.DisplayName, App.GetCustomAttribute<AssemblyProductAttribute>()?.Product);

    [Fact]
    public void App_executable_name_matches_AppIdentity()
    {
        Assert.Equal(AppIdentity.AppExecutableName, App.GetName().Name + ".exe");
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, AppIdentity.AppExecutableName)));
    }

    /// <summary>The built exe carries the app icon (Resources/AppIcon.ico, PLAN.md §9) with every size.</summary>
    [Fact]
    public void App_executable_carries_the_app_icon() =>
        Assert.Equal(
            AppIconSizes,
            PeIcon.GroupSizes(Path.Combine(AppContext.BaseDirectory, AppIdentity.AppExecutableName)).Order());

    internal static readonly int[] AppIconSizes = [16, 20, 24, 32, 40, 48, 64, 256];
}
