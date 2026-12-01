using System.Reflection;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.Engine.Tests;

public sealed class AssemblyIdentityTests
{
    private static readonly Assembly Engine = typeof(Program).Assembly;

    [Fact]
    public void Engine_product_is_the_display_name() =>
        Assert.Equal(AppIdentity.DisplayName, Engine.GetCustomAttribute<AssemblyProductAttribute>()?.Product);

    [Fact]
    public void Engine_executable_name_matches_AppIdentity()
    {
        Assert.Equal(AppIdentity.EngineExecutableName, Engine.GetName().Name + ".exe");
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, AppIdentity.EngineExecutableName)));
    }

    /// <summary>The engine shares the app icon (PLAN.md §9), so Task Manager and the firewall prompt show it.</summary>
    [Fact]
    public void Engine_executable_carries_the_app_icon() =>
        Assert.Equal(
            [16, 20, 24, 32, 40, 48, 64, 256],
            PeIcon.GroupSizes(Path.Combine(AppContext.BaseDirectory, AppIdentity.EngineExecutableName)).Order());
}
