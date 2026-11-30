using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.Contracts.Auth;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>The login window without WebView2 or Google: it answers <see cref="Result"/> (or waits for <see cref="Pending"/>).</summary>
public sealed class FakeBrowserLogin : IBrowserLogin
{
    private int _signIns;
    private int _profileDeletes;

    public static IReadOnlyList<CookieInfo> SignedInCookies { get; } =
    [
        new(".youtube.com", "/", "LOGIN_INFO", "login-value", Secure: true, HttpOnly: true, Expires: new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero)),
        new(".youtube.com", "/", "SAPISID", "sapisid-value", Secure: true, Expires: new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero)),
        new(".youtube.com", "/", "YSC", "session-value", Secure: true, HttpOnly: true),
    ];

    /// <summary>What a sign-in answers; signed in by default.</summary>
    public BrowserLoginResult Result { get; set; } = new(BrowserLoginOutcome.SignedIn, SignedInCookies);

    /// <summary>When set, a sign-in waits for it (the window is "open").</summary>
    public TaskCompletionSource<BrowserLoginResult>? Pending { get; set; }

    public bool DeleteSucceeds { get; set; } = true;

    /// <summary>How often the window was shown (or brought to the front).</summary>
    public int SignIns => Volatile.Read(ref _signIns);

    public int ProfileDeletes => Volatile.Read(ref _profileDeletes);

    public Task<BrowserLoginResult> SignInAsync()
    {
        Interlocked.Increment(ref _signIns);
        return Pending?.Task ?? Task.FromResult(Result);
    }

    public Task<bool> DeleteProfileAsync()
    {
        Interlocked.Increment(ref _profileDeletes);
        return Task.FromResult(DeleteSucceeds);
    }
}
