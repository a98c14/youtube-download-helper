using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Diagnostics;
using YoutubeDownloadHelper.Core.Auth;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Core.Tools;
using YoutubeDownloadHelper.Engine.Hosting;

namespace YoutubeDownloadHelper.Engine.Endpoints;

public static class DiagnosticsEndpoints
{
    public static IEndpointRouteBuilder MapDiagnosticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ApiRoutes.Diagnostics, GetAsync)
            .WithTags("Diagnostics")
            .WithName("getDiagnostics")
            .Produces(StatusCodes.Status200OK, typeof(Stream), DiagnosticsFiles.ZipContentType)
            .WithSummary("A zip of the engine's logs, the anonymized settings, tool versions and recent item events, with secrets redacted.");
        return endpoints;
    }

    private static async Task<FileContentHttpResult> GetAsync(DiagnosticsWriter writer, CancellationToken cancellationToken) =>
        TypedResults.File(await writer.WriteAsync(cancellationToken), DiagnosticsFiles.ZipContentType, DiagnosticsFiles.EngineZipName);
}

/// <summary>
/// Builds the engine's diagnostics zip (PLAN.md §10). Every text entry goes through <see cref="LogRedactor"/> (the API
/// token, cookie and credential values) and <see cref="SecretRedactor.Anonymize"/> (the user's profile folder). The
/// login's account name, the cookies and the token are never read into it.
/// </summary>
public sealed class DiagnosticsWriter(
    DataPaths paths,
    LogRedactor redactor,
    SettingsStore settings,
    ToolManager tools,
    IAuthStatusProvider auth,
    IDbContextFactory<StateDbContext> contextFactory,
    IOptions<JsonOptions> jsonOptions,
    TimeProvider time)
{
    /// <summary>How many of the newest item events go in.</summary>
    public const int MaxItemEvents = 500;

    /// <summary>How many of the newest per-job logs go in.</summary>
    public const int MaxJobLogs = 20;

    /// <summary>Only the end of a larger log file goes in.</summary>
    public const int MaxLogBytes = 8 * 1024 * 1024;

    private readonly JsonSerializerOptions _json = new(jsonOptions.Value.SerializerOptions) { WriteIndented = true };

    /// <summary>The profile folder that <see cref="SecretRedactor.Anonymize"/> removes.</summary>
    public string? ProfileFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public async Task<byte[]> WriteAsync(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            await AddJsonAsync(zip, "summary.json", new
            {
                engineVersion = EngineVersion.Current,
                apiVersion = ApiRoutes.Version,
                createdAt = time.GetUtcNow(),
                os = RuntimeInformation.OSDescription,
                runtime = RuntimeInformation.FrameworkDescription,
                culture = CultureInfo.CurrentCulture.Name,
                uiCulture = CultureInfo.CurrentUICulture.Name,

                // Only whether there is a login: the account name identifies the user.
                auth = auth.GetStatus().Status,
            }, cancellationToken);
            await AddJsonAsync(zip, "settings.json", ApiMapper.ToInfo(await settings.LoadAsync(cancellationToken)), cancellationToken);
            await AddJsonAsync(zip, "tools.json", await tools.GetDetailsAsync(cancellationToken), cancellationToken);
            await AddJsonAsync(zip, "item-events.json", await ReadItemEventsAsync(cancellationToken), cancellationToken);

            foreach (var log in Newest(paths.LogsDir, "*.log", int.MaxValue))
            {
                await AddLogAsync(zip, "logs/" + Path.GetFileName(log), log, cancellationToken);
            }

            foreach (var log in Newest(paths.JobLogsDir, "*", MaxJobLogs))
            {
                await AddLogAsync(zip, "logs/jobs/" + Path.GetFileName(log), log, cancellationToken);
            }
        }

        return buffer.ToArray();
    }

    private async Task<List<object>> ReadItemEventsAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var events = await db.ItemEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(MaxItemEvents).ToListAsync(cancellationToken);
        return [.. events.Select(e => (object)new
        {
            id = e.Id,
            itemId = e.ItemId,
            at = e.CreatedAt,
            from = e.FromState,
            to = e.ToState,
            reason = e.Reason,
            errorCategory = e.ErrorCategory,
            exitCode = e.ExitCode,
            outputTail = e.OutputTail,
        })];
    }

    private static IEnumerable<string> Newest(string folder, string pattern, int count) =>
        Directory.Exists(folder)
            ? new DirectoryInfo(folder).EnumerateFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc).Take(count).Select(f => f.FullName)
            : [];

    private Task AddJsonAsync(ZipArchive zip, string name, object value, CancellationToken cancellationToken) =>
        AddTextAsync(zip, name, JsonSerializer.Serialize(value, _json), cancellationToken);

    private async Task AddLogAsync(ZipArchive zip, string name, string path, CancellationToken cancellationToken)
    {
        string text;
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

            text = await reader.ReadToEndAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = "Could not read the file: " + ex.Message;
        }

        await AddTextAsync(zip, name, text, cancellationToken);
    }

    private async Task AddTextAsync(ZipArchive zip, string name, string text, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(SecretRedactor.Anonymize(redactor.Redact(text), ProfileFolder).AsMemory(), cancellationToken);
    }
}
