using YoutubeDownloadHelper.Core.Watchers;

namespace YoutubeDownloadHelper.Engine.Hosting;

/// <summary>
/// Runs the <see cref="WatcherPoller"/> with the host (PLAN.md §5.5). <see cref="EngineHost.StartAsync"/> starts the
/// queue actor before the host, so the actor is up when this starts.
/// </summary>
public sealed class WatcherPollerService(WatcherPoller poller) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => poller.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => poller.StopAsync(cancellationToken);
}