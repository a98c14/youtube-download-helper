using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using YoutubeDownloadHelper.App.Resources;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Diagnostics;

namespace YoutubeDownloadHelper.App.Services;

/// <summary>
/// Export diagnostics (PLAN.md §7.2 Advanced, §7.4 error panel, §10): one zip with the engine's
/// <c>GET /diagnostics</c> under <c>engine/</c> and the app's logs and a summary under <c>app/</c>. Every text entry is
/// redacted (<see cref="SecretRedactor"/>, with the API token) and anonymized. Without an engine the zip has the
/// app's part and the reason.
/// </summary>
public sealed partial class DiagnosticsExporter(
    EngineSession session,
    AppPaths paths,
    IUserPrompts prompts,
    IShellLauncher shell,
    LocalizationService localization,
    TimeProvider time,
    UpdateService? updates = null,
    ILogger<DiagnosticsExporter>? logger = null) : IDiagnosticsExporter
{
    /// <summary>How many of the newest app logs go in.</summary>
    public const int MaxAppLogs = 14;

    /// <summary>Only the end of a larger log file goes in.</summary>
    public const int MaxLogBytes = 8 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public bool IsAvailable => true;

    /// <summary>The profile folder that <see cref="SecretRedactor.Anonymize"/> removes.</summary>
    public string? ProfileFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public async Task ExportAsync(CancellationToken cancellationToken = default)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"{AppIdentity.InternalName}-diagnostics-{time.GetLocalNow():yyyyMMdd-HHmmss}.zip");
        if (prompts.PickSaveFile(name, localization[nameof(Strings.Diagnostics_Filter)]) is not { } path)
        {
            return;
        }

        try
        {
            await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await WriteAsync(file, cancellationToken);
            }

            LogExported(_logger, path);
            shell.ShowInFolder(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogExportFailed(_logger, ex);
            prompts.ShowError(localization[nameof(Strings.Settings_ExportDiagnostics)], localization.Format(nameof(Strings.Diagnostics_Failed), ex.Message));
        }
    }

    /// <summary>Writes the zip to <paramref name="output"/>.</summary>
    public async Task WriteAsync(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var client = session.Store.Client;
        var token = client?.Engine.Token;
        string? engineProblem = null;
        byte[]? engineZip = null;
        if (client is null)
        {
            engineProblem = "No engine connection.";
        }
        else
        {
            try
            {
                engineZip = await client.GetDiagnosticsAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is EngineApiException or HttpRequestException or ObjectDisposedException
                || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                engineProblem = ex.Message;
            }
        }

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        if (engineZip is not null)
        {
            try
            {
                using var engine = new ZipArchive(new MemoryStream(engineZip), ZipArchiveMode.Read);
                foreach (var entry in engine.Entries)
                {
                    using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                    await AddTextAsync(zip, DiagnosticsFiles.EngineFolder + entry.FullName, await reader.ReadToEndAsync(cancellationToken), token, cancellationToken);
                }
            }
            catch (InvalidDataException ex)
            {
                engineProblem = "The engine's zip could not be read: " + ex.Message;
            }
        }

        await AddTextAsync(zip, DiagnosticsFiles.AppFolder + "summary.json", JsonSerializer.Serialize(new
        {
            appVersion = updates?.CurrentVersion,
            updateState = updates?.State.ToString(),
            availableVersion = updates?.AvailableVersion,
            createdAt = time.GetUtcNow(),
            os = RuntimeInformation.OSDescription,
            runtime = RuntimeInformation.FrameworkDescription,
            culture = CultureInfo.CurrentCulture.Name,
            uiLanguage = localization.Language,
            engineVersion = client?.Engine.EngineVersion,
            engineIncluded = engineProblem is null,
            engineProblem,
        }, Json), token, cancellationToken);

        foreach (var log in Newest(paths.LogsDir, AppPaths.LogFilePrefix + "*.log", MaxAppLogs))
        {
            await AddTextAsync(zip, DiagnosticsFiles.AppFolder + "logs/" + Path.GetFileName(log), await ReadLogAsync(log, cancellationToken), token, cancellationToken);
        }
    }

    private static IEnumerable<string> Newest(string folder, string pattern, int count) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc).Take(count).Select(f => f.FullName)
            : [];

    private static async Task<string> ReadLogAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            // Serilog keeps the current file open: it is read shared, and only its end when it is large.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var skipped = stream.Length > MaxLogBytes;
            if (skipped)
            {
                stream.Seek(-MaxLogBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (skipped)
            {
                await reader.ReadLineAsync(cancellationToken);
            }

            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Could not read the file: " + ex.Message;
        }
    }

    private async Task AddTextAsync(ZipArchive zip, string name, string text, string? token, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(SecretRedactor.Anonymize(SecretRedactor.Redact(text, token), ProfileFolder).AsMemory(), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Diagnostics exported to {Path}.")]
    private static partial void LogExported(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Exporting the diagnostics failed.")]
    private static partial void LogExportFailed(ILogger logger, Exception exception);
}
