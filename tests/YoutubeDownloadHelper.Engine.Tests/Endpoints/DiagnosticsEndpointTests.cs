using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Diagnostics;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Core.Persistence;
using YoutubeDownloadHelper.Tests.Shared;

namespace YoutubeDownloadHelper.Engine.Tests.Endpoints;

public sealed class DiagnosticsEndpointTests
{
    private const string CookieValue = "AFmmF2swRQIhAKcookieValue";
    private const string SapisidValue = "sapisid-SECRET-1234";
    private const string BasicSecret = "dXNlcjpwYXNzd29yZA";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_zip_has_settings_tools_events_and_logs_with_every_secret_redacted()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        using var client = engine.CreateClient();
        var token = engine.Token.Value;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = Path.Combine(profile, "Videos", "İndirgeç");
        using (var patch = await client.PatchAsJsonAsync(ApiRoutes.Settings, new SettingsPatch(DownloadFolder: folder), TestJson.Options, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        // Secrets the redaction must catch wherever they are: an older log file written without the enricher, a job
        // log with a cookies file dump, and an item event's output tail.
        var secrets = string.Join('\n',
            $"Authorization: Bearer {token}",
            $"raw token {token}",
            $"Cookie: SID={CookieValue}; HSID=abc",
            $"Proxy-Authorization: Basic {BasicSecret}==",
            $".youtube.com\tTRUE\t/\tTRUE\t1893456000\tSAPISID\t{SapisidValue}",
            $"Saved to {folder}\\a.mp4");
        Directory.CreateDirectory(engine.Paths.JobLogsDir);
        await File.WriteAllTextAsync(Path.Combine(engine.Paths.LogsDir, "engine-20260101.log"), "old log\n" + secrets, Ct);
        await File.WriteAllTextAsync(Path.Combine(engine.Paths.JobLogsDir, "item-7-1.log"), "job log\n" + secrets, Ct);
        var factory = engine.App.Services.GetRequiredService<IDbContextFactory<StateDbContext>>();
        await using (var db = await factory.CreateDbContextAsync(Ct))
        {
            var item = new ItemEntity { Url = "https://www.youtube.com/watch?v=abc", PresetId = "best" };
            db.Items.Add(item);
            await db.SaveChangesAsync(Ct);
            db.ItemEvents.Add(new ItemEventEntity
            {
                ItemId = item.Id,
                FromState = ItemState.Downloading,
                ToState = ItemState.Failed,
                Reason = "test.failure",
                OutputTail = secrets,
            });
            await db.SaveChangesAsync(Ct);
        }

        using var response = await client.GetAsync(ApiRoutes.Diagnostics, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DiagnosticsFiles.ZipContentType, response.Content.Headers.ContentType?.MediaType);
        var entries = await ReadZipAsync(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Contains("summary.json", entries.Keys);
        Assert.Contains("tools.json", entries.Keys);
        Assert.Contains("logs/engine-20260101.log", entries.Keys);
        Assert.Contains("logs/jobs/item-7-1.log", entries.Keys);
        Assert.Contains("test.failure", entries["item-events.json"], StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", entries["settings.json"], StringComparison.Ordinal);
        Assert.Contains("job log", entries["logs/jobs/item-7-1.log"], StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, entries["logs/engine-20260101.log"], StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, entries["item-events.json"], StringComparison.Ordinal);
        foreach (var (name, content) in entries)
        {
            foreach (var secret in (string[])[token, CookieValue, SapisidValue, BasicSecret, profile])
            {
                Assert.False(content.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{name} contains '{secret}'.");
            }
        }
    }

    [Fact]
    public async Task Diagnostics_need_the_token()
    {
        await using var engine = await TestEngine.StartAsync(fakeTools: true);
        using var client = engine.CreateAnonymousClient();

        using var response = await client.GetAsync(ApiRoutes.Diagnostics, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static async Task<Dictionary<string, string>> ReadZipAsync(byte[] bytes)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            entries[entry.FullName] = await reader.ReadToEndAsync(Ct);
        }

        return entries;
    }
}
