using YoutubeDownloadHelper.Contracts.Diagnostics;

namespace YoutubeDownloadHelper.Engine.Hosting;

/// <summary>
/// Removes secrets from log text (PLAN.md §10): the API token wherever it appears, <c>Authorization</c> and cookie
/// header values, bearer/basic credentials, and the value column of Netscape cookie-file lines
/// (<see cref="SecretRedactor"/>).
/// </summary>
public sealed class LogRedactor(ApiToken token)
{
    public const string Mask = SecretRedactor.Mask;

    /// <summary>Property names whose values are always masked, whatever they contain.</summary>
    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Proxy-Authorization",
        "Cookie",
        "Cookies",
        "Set-Cookie",
        "Token",
        "ApiToken",
        "Password",
    };

    public static bool IsSensitiveName(string name) =>
        SensitiveNames.Contains(name) || SensitiveNames.Contains(name.Replace("_", "-", StringComparison.Ordinal));

    public string Redact(string text) => SecretRedactor.Redact(text, token.Value);
}
