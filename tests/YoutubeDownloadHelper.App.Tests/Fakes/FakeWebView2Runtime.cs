using YoutubeDownloadHelper.App.Services;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>The WebView2 runtime without the network or an installer: an install answers <see cref="InstallResult"/>.</summary>
public sealed class FakeWebView2Runtime : IWebView2Runtime
{
    private int _installs;

    public bool Installed { get; set; } = true;

    /// <summary>What an install answers; <see cref="WebView2InstallOutcome.Installed"/> also marks the runtime installed.</summary>
    public WebView2InstallOutcome InstallResult { get; set; } = WebView2InstallOutcome.Installed;

    public int Installs => Volatile.Read(ref _installs);

    public bool IsInstalled => Installed;

    public Task<WebView2InstallOutcome> InstallAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _installs);
        if (InstallResult == WebView2InstallOutcome.Installed)
        {
            Installed = true;
        }

        return Task.FromResult(InstallResult);
    }
}
