using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace YoutubeDownloadHelper.Core.Watchers;

public static class WatchersServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="WatcherManager"/>, the <see cref="WatcherSchedule"/>, the <see cref="WatcherPoller"/> and,
    /// unless already registered, the <see cref="WatcherOptions"/>. Needs logging, <c>AddPersistence()</c>,
    /// <c>AddQueue()</c>, <c>AddTools()</c>, <c>AddAuth()</c> and <c>AddResolve()</c>. The host calls
    /// <see cref="WatcherPoller.StartAsync"/> after the queue actor has started, and <see cref="WatcherPoller.StopAsync"/>
    /// when it stops.
    /// </summary>
    public static IServiceCollection AddWatchers(this IServiceCollection services, WatcherOptions? options = null)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(options ?? new WatcherOptions());
        services.TryAddSingleton<WatcherSchedule>();
        services.TryAddSingleton<WatcherManager>();
        services.TryAddSingleton<WatcherPoller>();
        return services;
    }
}
