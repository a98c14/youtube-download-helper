namespace YoutubeDownloadHelper.Contracts.Diagnostics;

/// <summary>The diagnostics export's file names (PLAN.md §10).</summary>
public static class DiagnosticsFiles
{
    public const string ZipContentType = "application/zip";

    /// <summary>The engine's part (<c>GET /diagnostics</c>); the app puts its entries under <see cref="EngineFolder"/>.</summary>
    public const string EngineZipName = "engine-diagnostics.zip";

    public const string EngineFolder = "engine/";

    public const string AppFolder = "app/";
}
