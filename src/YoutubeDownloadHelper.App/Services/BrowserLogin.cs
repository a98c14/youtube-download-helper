using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>How a sign-in in the login window ended.</summary>
public enum BrowserLoginOutcome
{
    /// <summary>The user signed in; the cookies are in <see cref="BrowserLoginResult.Cookies"/>.</summary>
    SignedIn,

    /// <summary>The user closed the window.</summary>
    Cancelled,

    /// <summary>The WebView2 runtime is not installed (the first-run wizard, #64, installs it).</summary>
    RuntimeMissing,

    /// <summary>WebView2 failed (the profile folder is in use, the browser process crashed, …).</summary>
    Failed,

    /// <summary>The user chose to import a <c>cookies.txt</c> instead (<see cref="BrowserLoginResult.ImportPath"/>).</summary>
    ImportFile,
}

/// <param name="Outcome">How it ended.</param>
/// <param name="Cookies">The <c>youtube.com</c> cookies, when signed in.</param>
/// <param name="Error">What failed, for the log.</param>
/// <param name="ImportPath">The <c>cookies.txt</c> to import, for <see cref="BrowserLoginOutcome.ImportFile"/>.</param>
public sealed record BrowserLoginResult(BrowserLoginOutcome Outcome, IReadOnlyList<CookieInfo> Cookies, string? Error = null, string? ImportPath = null)
{
    public static BrowserLoginResult Cancelled { get; } = new(BrowserLoginOutcome.Cancelled, []);
}

/// <summary>
/// The login window (PLAN.md §5.7): Google sign-in in WebView2 with the app's own profile. Behind an interface so the
/// view models are tested without WebView2 or a Google account.
/// </summary>
public interface IBrowserLogin
{
    /// <summary>
    /// Shows the login window and waits until the user signed in (the window then closes by itself) or closed it.
    /// While a sign-in runs, another call shows the same window and waits for the same result.
    /// </summary>
    Task<BrowserLoginResult> SignInAsync();

    /// <summary>Deletes the WebView2 profile (log out), once no WebView2 uses it; false when it could not be deleted.</summary>
    Task<bool> DeleteProfileAsync();
}

/// <summary>No login window (tests of other windows).</summary>
public sealed class NoBrowserLogin : IBrowserLogin
{
    public Task<BrowserLoginResult> SignInAsync() => Task.FromResult(BrowserLoginResult.Cancelled);

    public Task<bool> DeleteProfileAsync() => Task.FromResult(true);
}

/// <summary>The cookie rules of the login window (PLAN.md §5.7, <c>docs/spikes/webview2-login.md</c>).</summary>
public static class LoginCookies
{
    /// <summary>The Google sign-in page; it continues to YouTube once signed in.</summary>
    public static Uri SignInUrl { get; } = new("https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F");

    /// <summary>The cookies that show the sign-in finished: both on <c>youtube.com</c>.</summary>
    public static IReadOnlyList<string> LoginMarkers { get; } = ["LOGIN_INFO", "SAPISID"];

    /// <summary>Whether the cookie is on <c>youtube.com</c> or one of its subdomains (with or without a leading dot).</summary>
    public static bool IsYouTube(string domain)
    {
        ArgumentNullException.ThrowIfNull(domain);
        var host = domain.TrimStart('.');
        return string.Equals(host, "youtube.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The sign-in finished: <c>LOGIN_INFO</c> and <c>SAPISID</c> are set on <c>youtube.com</c>.</summary>
    public static bool IsSignedIn(IEnumerable<CookieInfo> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        var names = cookies
            .Where(c => IsYouTube(c.Domain) && !string.IsNullOrEmpty(c.Value))
            .Select(c => c.Name)
            .ToHashSet(StringComparer.Ordinal);
        return LoginMarkers.All(names.Contains);
    }

    /// <summary>The <c>youtube.com</c> cookies, one per domain + path + name (the last one wins).</summary>
    public static IReadOnlyList<CookieInfo> YouTubeOnly(IEnumerable<CookieInfo> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        var kept = new Dictionary<(string Domain, string Path, string Name), CookieInfo>();
        foreach (var cookie in cookies.Where(c => IsYouTube(c.Domain)))
        {
            kept[(cookie.Domain.ToUpperInvariant(), cookie.Path, cookie.Name)] = cookie;
        }

        return [.. kept.Values];
    }
}
