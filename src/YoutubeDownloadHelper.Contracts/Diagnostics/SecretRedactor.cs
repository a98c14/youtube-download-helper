using System.Text.RegularExpressions;

namespace YoutubeDownloadHelper.Contracts.Diagnostics;

/// <summary>
/// The text redaction both processes share (PLAN.md §10): known secrets (the API token) wherever they appear,
/// <c>Authorization</c>/<c>Cookie</c>/<c>Set-Cookie</c> header values, <c>Bearer</c>/<c>Basic</c> credentials, and the
/// value column of Netscape cookie lines. The engine's log enricher and the diagnostics export use it.
/// </summary>
public static partial class SecretRedactor
{
    public const string Mask = "[redacted]";

    /// <summary><paramref name="text"/> with every secret replaced by <see cref="Mask"/>.</summary>
    public static string Redact(string text, params IEnumerable<string?> secrets)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(secrets);
        if (text.Length == 0)
        {
            return text;
        }

        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                text = text.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }

        text = HeaderPattern().Replace(text, "$1: " + Mask);
        text = CredentialPattern().Replace(text, "$1 " + Mask);
        text = NetscapeCookiePattern().Replace(text, "$1" + Mask);
        return text;
    }

    /// <summary>
    /// <paramref name="text"/> without the user's profile folder (it holds the Windows user name):
    /// <c>C:\Users\name\Videos</c> becomes <c>%USERPROFILE%\Videos</c>.
    /// </summary>
    public static string Anonymize(string text, string? profileFolder)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrEmpty(profileFolder) || profileFolder.Length < 4)
        {
            return text;
        }

        profileFolder = profileFolder.TrimEnd('\\', '/');
        text = text.Replace(profileFolder, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

        // The same folder as JSON writes it (doubled backslashes).
        return text.Replace(profileFolder.Replace("\\", "\\\\", StringComparison.Ordinal), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    // "Authorization: …", "Cookie: …", "Set-Cookie=…", "'Cookie': …" up to the end of the line.
    [GeneratedRegex(@"\b(Proxy-Authorization|Authorization|Set-Cookie|Cookie)['""]?\s*[:=][^\r\n]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderPattern();

    [GeneratedRegex(@"\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialPattern();

    // domain, include-subdomains, path, secure, expiry, name, value (tab-separated).
    [GeneratedRegex(@"(?m)^((?:#HttpOnly_)?[^\t\r\n]+\t(?:TRUE|FALSE)\t[^\t\r\n]*\t(?:TRUE|FALSE)\t-?\d+\t[^\t\r\n]*\t)[^\t\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetscapeCookiePattern();
}
