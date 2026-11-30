using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>Velopack's part of an update, in memory: <see cref="Calls"/> records checks, downloads and applies.</summary>
public sealed class FakeAppUpdater : IAppUpdater
{
    public List<string> Calls { get; } = [];

    public bool IsInstalled { get; set; } = true;

    public string? CurrentVersion => IsInstalled ? "1.1.0" : null;

    public AppUpdate? Next { get; set; }

    public Exception? CheckError { get; set; }

    public Exception? DownloadError { get; set; }

    public Exception? ApplyError { get; set; }

    public Task<AppUpdate?> CheckAsync(CancellationToken cancellationToken)
    {
        Calls.Add("check");
        return CheckError is null ? Task.FromResult(Next) : Task.FromException<AppUpdate?>(CheckError);
    }

    public async Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken)
    {
        Calls.Add("download " + update.Version);
        await Task.Yield();
        if (DownloadError is not null)
        {
            throw DownloadError;
        }

        progress(50);
        progress(100);
    }

    public void ApplyOnExit(AppUpdate update)
    {
        Calls.Add("apply " + update.Version);
        if (ApplyError is not null)
        {
            throw ApplyError;
        }
    }
}
