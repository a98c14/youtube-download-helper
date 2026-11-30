using Velopack;
using Velopack.Sources;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>A newer app release.</summary>
/// <param name="Version">Its version, as shown to the user.</param>
public sealed record AppUpdate(string Version)
{
    /// <summary>What <see cref="VelopackAppUpdater"/> found (null for a test's update).</summary>
    internal UpdateInfo? Info { get; init; }
}

/// <summary>
/// Finds, downloads and applies app updates (PLAN.md §9). <see cref="UpdateService"/> drives it; the real one is
/// <see cref="VelopackAppUpdater"/>, and tests use a fake (no network).
/// </summary>
public interface IAppUpdater
{
    /// <summary>False when the app does not run from a Velopack install (a development build): no updates.</summary>
    bool IsInstalled { get; }

    /// <summary>The installed version; null when not installed.</summary>
    string? CurrentVersion { get; }

    /// <summary>The newest release when it is newer than this one, else null.</summary>
    Task<AppUpdate?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Downloads the update's package; <paramref name="progress"/> gets 0–100 on any thread.</summary>
    Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken);

    /// <summary>
    /// Starts Velopack's updater, which waits for this process to exit, applies the downloaded update and starts the
    /// new app. The caller exits the app next (after stopping the engine).
    /// </summary>
    void ApplyOnExit(AppUpdate update);
}

/// <summary>Updates from the GitHub releases of the repository (published, non-prerelease releases only).</summary>
public sealed class VelopackAppUpdater : IAppUpdater
{
    /// <summary>The update feed: the repository's GitHub releases (PLAN.md §9).</summary>
    public const string RepositoryUrl = "https://github.com/a98c14/youtube-download-helper";

    private readonly Lazy<UpdateManager?> _manager = new(Create);

    public bool IsInstalled => _manager.Value?.IsInstalled == true;

    public string? CurrentVersion => IsInstalled ? _manager.Value!.CurrentVersion?.ToString() : null;

    public async Task<AppUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        var manager = Installed();
        cancellationToken.ThrowIfCancellationRequested();
        var info = await manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return info is null ? null : new AppUpdate(info.TargetFullRelease.Version.ToString()) { Info = info };
    }

    public Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        return Installed().DownloadUpdatesAsync(InfoOf(update), progress, cancellationToken);
    }

    public void ApplyOnExit(AppUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        Installed().WaitExitThenApplyUpdates(InfoOf(update).TargetFullRelease, silent: false, restart: true);
    }

    private static UpdateManager? Create()
    {
        try
        {
            return new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not a Velopack install (e.g. run from the build output): no updates.
            return null;
        }
    }

    private static UpdateInfo InfoOf(AppUpdate update) =>
        update.Info ?? throw new ArgumentException("The update was not found by this updater.", nameof(update));

    private UpdateManager Installed() =>
        _manager.Value is { IsInstalled: true } manager ? manager : throw new InvalidOperationException("The app is not installed.");
}
