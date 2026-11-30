using System.IO;
using System.IO.Compression;
using System.Text;
using YoutubeDownloadHelper.App.Services;
using YoutubeDownloadHelper.App.Tests.Fakes;
using YoutubeDownloadHelper.Contracts.Diagnostics;

namespace YoutubeDownloadHelper.App.Tests.Services;

/// <summary>Export diagnostics (PLAN.md §10): the engine's zip and the app's logs in one zip, with every secret redacted.</summary>
public sealed class DiagnosticsExporterTests : IAsyncDisposable
{
    private const string CookieValue = "AFmmF2swRQIhAKcookieValue";
    private const string SapisidValue = "sapisid-SECRET-1234";
    private const string Profile = @"C:\Users\selim.yılmaz";

    private readonly ShellHarness _shell = new();
    private readonly DiagnosticsExporter _exporter;

    public DiagnosticsExporterTests()
    {
        _exporter = new DiagnosticsExporter(
            _shell.Session, _shell.Paths, _shell.Prompts, _shell.Shell, _shell.Localization, TimeProvider.System,
            new UpdateService(new FakeAppUpdater(), _shell.Session, new AppEvents()))
        {
            ProfileFolder = Profile,
        };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _shell.DisposeAsync();

    private string Secrets(string token) => string.Join('\n',
        $"Authorization: Bearer {token}",
        $"raw token {token}",
        $"Cookie: SID={CookieValue}; HSID=abc",
        $".youtube.com\tTRUE\t/\tTRUE\t1893456000\tSAPISID\t{SapisidValue}",
        $@"Saved to {Profile}\Videos\a.mp4");

    [Fact]
    public async Task The_zip_has_the_engines_part_and_the_apps_logs_with_every_secret_redacted()
    {
        await _shell.StartAndWaitAsync();
        var token = _shell.Engine.Token!;
        _shell.Engine.Diagnostics = Zip(("summary.json", "{}"), ("logs/engine-20261130.log", "engine log\n" + Secrets(token)));
        Directory.CreateDirectory(_shell.Paths.LogsDir);
        await File.WriteAllTextAsync(Path.Combine(_shell.Paths.LogsDir, "app-20261130.log"), "app log\n" + Secrets(token), Ct);
        await File.WriteAllTextAsync(Path.Combine(_shell.Paths.LogsDir, "engine-20261130.log"), "not the app's", Ct);

        var entries = await ExportAsync();

        Assert.Equal(
            ["app/logs/app-20261130.log", "app/summary.json", "engine/logs/engine-20261130.log", "engine/summary.json"],
            entries.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("engine log", entries["engine/logs/engine-20261130.log"], StringComparison.Ordinal);
        Assert.Contains("app log", entries["app/logs/app-20261130.log"], StringComparison.Ordinal);
        Assert.Contains(@"%USERPROFILE%\Videos\a.mp4", entries["app/logs/app-20261130.log"], StringComparison.Ordinal);
        Assert.Contains("\"engineIncluded\": true", entries["app/summary.json"], StringComparison.Ordinal);
        Assert.Contains("\"appVersion\": \"1.1.0\"", entries["app/summary.json"], StringComparison.Ordinal);
        foreach (var (name, content) in entries)
        {
            foreach (var secret in (string[])[token, CookieValue, SapisidValue, Profile])
            {
                Assert.False(content.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{name} contains '{secret}'.");
            }
        }

        Assert.Contains(SecretRedactor.Mask, entries["app/logs/app-20261130.log"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_engine_the_zip_has_the_apps_part_and_the_reason()
    {
        Directory.CreateDirectory(_shell.Paths.LogsDir);
        await File.WriteAllTextAsync(Path.Combine(_shell.Paths.LogsDir, "app-20261130.log"), "app log", Ct);

        var entries = await ExportAsync();

        Assert.Equal(["app/logs/app-20261130.log", "app/summary.json"], entries.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("\"engineIncluded\": false", entries["app/summary.json"], StringComparison.Ordinal);
        Assert.Contains("No engine connection.", entries["app/summary.json"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_engine_endpoint_still_exports_the_apps_part()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Diagnostics = null;

        var entries = await ExportAsync();

        Assert.Equal(["app/summary.json"], entries.Keys);
        Assert.Contains("\"engineIncluded\": false", entries["app/summary.json"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_saves_where_the_user_picks_and_shows_the_file()
    {
        await _shell.StartAndWaitAsync();
        _shell.Engine.Diagnostics = Zip(("summary.json", "{}"));
        var path = Path.Combine(_shell.DataRoot, "tanılama.zip");
        _shell.Prompts.SaveAnswer = path;

        Assert.True(_exporter.IsAvailable);
        await _exporter.ExportAsync(Ct);

        Assert.StartsWith("save: YoutubeDownloadHelper-diagnostics-", _shell.Prompts.Asked[^1], StringComparison.Ordinal);
        Assert.Equal(["select:" + path], _shell.Shell.Opened);
        using var zip = ZipFile.OpenRead(path);
        Assert.Contains(zip.Entries, e => e.FullName == "engine/summary.json");
    }

    [Fact]
    public async Task Cancel_saves_nothing_and_a_write_failure_is_shown()
    {
        await _exporter.ExportAsync(Ct);
        Assert.Empty(_shell.Shell.Opened);

        _shell.Prompts.SaveAnswer = Path.Combine(_shell.DataRoot, "missing folder", "x.zip");
        await _exporter.ExportAsync(Ct);

        Assert.Empty(_shell.Shell.Opened);
        Assert.StartsWith("error: Tanılama verilerini dışa aktar: Tanılama verileri dışa aktarılamadı: ", _shell.Prompts.Asked[^1], StringComparison.Ordinal);
    }

    private async Task<Dictionary<string, string>> ExportAsync()
    {
        using var output = new MemoryStream();
        await _exporter.WriteAsync(output, Ct);
        output.Position = 0;
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            entries[entry.FullName] = await reader.ReadToEndAsync(Ct);
        }

        return entries;
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                writer.Write(text);
            }
        }

        return buffer.ToArray();
    }
}
