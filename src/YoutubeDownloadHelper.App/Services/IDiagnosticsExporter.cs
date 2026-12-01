namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Export diagnostics (PLAN.md §7.2 Advanced, §10): a zip of the logs with secrets redacted. The engine error panel
/// offers it when <see cref="IsAvailable"/>. <see cref="DiagnosticsExporter"/> is the app's;
/// <see cref="NoDiagnosticsExporter"/> hides the buttons (tests).
/// </summary>
public interface IDiagnosticsExporter
{
    bool IsAvailable { get; }

    /// <summary>Asks where to save, then writes the zip.</summary>
    Task ExportAsync(CancellationToken cancellationToken = default);
}

public sealed class NoDiagnosticsExporter : IDiagnosticsExporter
{
    public bool IsAvailable => false;

    public Task ExportAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
