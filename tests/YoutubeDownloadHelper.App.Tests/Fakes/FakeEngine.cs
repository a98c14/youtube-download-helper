using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using YoutubeDownloadHelper.Client;
using YoutubeDownloadHelper.Contracts;
using YoutubeDownloadHelper.Contracts.Auth;
using YoutubeDownloadHelper.Contracts.Discovery;
using YoutubeDownloadHelper.Contracts.Events;
using YoutubeDownloadHelper.Contracts.Info;
using YoutubeDownloadHelper.Contracts.Queue;
using YoutubeDownloadHelper.Contracts.Resolve;
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>
/// A fake engine behind an HTTP handler: <c>GET /info</c>, <c>GET /items</c> and <c>GET /history</c> (from <see cref="Items"/>),
/// <c>GET /items/{id}</c> (<see cref="Details"/>), the item and queue commands (answered <c>204</c> and recorded, see
/// <see cref="Bodies"/>; the tests publish the events), the watcher endpoints (see <see cref="Watchers"/>), <c>GET/PATCH /settings</c>,
/// <c>POST /engine/shutdown</c> and the event stream. It writes its discovery file to a test data
/// folder while it "runs" (with this test process's PID, so the PID check passes) and deletes it when it stops or is
/// killed. Every start gets a new token, as a real engine restart does. Nothing touches the network.
/// </summary>
public sealed class FakeEngine : HttpMessageHandler
{
    public const string BaseUrl = "http://127.0.0.1:47815";

    private readonly ConcurrentDictionary<PushStream, byte> _streams = new();
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly ConcurrentQueue<string> _bodies = new();
    private readonly ConcurrentQueue<string> _resolved = new();
    private readonly Lock _lock = new();
    private long _sequence = 10;
    private volatile string? _token;
    private SettingsInfo _settings;

    public FakeEngine(string dataRoot)
    {
        DataRoot = dataRoot;
        _settings = new SettingsInfo(Path.Combine(dataRoot, "downloads"), "best", 2, 47815, YtDlpChannel.Stable, false, UiLanguages.Turkish, true);
        Directory.CreateDirectory(dataRoot);
    }

    public string DataRoot { get; }

    public string DiscoveryPath => Path.Combine(DataRoot, EngineDiscovery.FileName);

    public bool IsRunning => _token is not null;

    /// <summary>How many times it was started.</summary>
    public int Starts { get; private set; }

    public string YtDlpVersion { get; set; } = "2026.11.01";

    public SettingsInfo Settings
    {
        get
        {
            lock (_lock)
            {
                return _settings;
            }
        }

        set
        {
            lock (_lock)
            {
                _settings = value;
            }
        }
    }

    /// <summary>
    /// <c>GET /tools</c>; null builds it from <see cref="YtDlpVersion"/> and the settings' channel. <c>POST /tools/check</c>
    /// and <c>POST /tools/{tool}/rollback</c> are recorded in <see cref="Bodies"/>; <see cref="CommandError"/> fails them.
    /// </summary>
    public ToolList? Tools { get; set; }

    /// <summary><c>GET /diagnostics</c>: the zip it answers; null is <c>500</c>.</summary>
    public byte[]? Diagnostics { get; set; }

    /// <summary>The current token (null while it is not running).</summary>
    public string? Token => _token;

    /// <summary>The requests so far, as <c>METHOD /path</c>.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    /// <summary>The item and queue commands so far, as <c>METHOD /path?query body</c>.</summary>
    public IReadOnlyList<string> Bodies => [.. _bodies];

    public void ClearBodies() => _bodies.Clear();

    /// <summary>The queue and history the snapshots return (by <see cref="ItemInfo.Position"/>: 0 is history).</summary>
    public IReadOnlyList<ItemInfo> Items { get; set; } = [];

    public IReadOnlyList<QueueBlock> Blocks { get; set; } = [];

    /// <summary>
    /// The watchers (<c>GET /watchers</c>). Creating, changing and deleting one changes this list and publishes its
    /// <c>watcher.updated</c> or <c>watcher.removed</c>, like the engine; a check only answers <c>202</c>.
    /// </summary>
    public IReadOnlyList<WatcherInfo> Watchers { get; set; } = [];

    /// <summary><c>GET /items/{id}</c> answers; an item without one is <c>404</c>.</summary>
    public ConcurrentDictionary<long, ItemDetail> Details { get; } = new();

    /// <summary><c>POST /resolve</c> answers by URL; any other URL is <c>422</c> <c>error.unavailable.notFound</c>.</summary>
    public ConcurrentDictionary<string, ResolveResponse> Resolutions { get; } = new(StringComparer.Ordinal);

    /// <summary>The URLs <c>POST /resolve</c> was asked for, in order.</summary>
    public IReadOnlyList<string> Resolved => [.. _resolved];

    /// <summary>When set, the error a command (not a GET) answers with.</summary>
    public (HttpStatusCode Status, string Code)? CommandError { get; set; }

    /// <summary>When set, the error <c>PATCH /settings</c> answers with (its body is still recorded in <see cref="Bodies"/>).</summary>
    public (HttpStatusCode Status, string Code)? SettingsError { get; set; }

    /// <summary>
    /// The login (<c>GET /auth</c>, <c>GET /info</c>). <c>PUT /auth/cookies</c> makes it <see cref="AuthStatus.Valid"/>,
    /// <c>DELETE</c> <see cref="AuthStatus.NotLoggedIn"/>; both publish <c>auth.changed</c> and are recorded in <see cref="Bodies"/>.
    /// </summary>
    public AuthInfo Auth { get; set; } = new(AuthStatus.NotLoggedIn);

    /// <summary>When set, the error <c>PUT</c> and <c>DELETE /auth/cookies</c> answer with.</summary>
    public (HttpStatusCode Status, string Code)? AuthError { get; set; }

    /// <summary>What <c>PUT /auth/cookies</c> reports as skipped lines.</summary>
    public IReadOnlyList<int> SkippedLines { get; set; } = [];

    public EngineClientOptions ClientOptions => new() { Handler = this, RequestTimeout = TimeSpan.FromSeconds(5) };

    /// <summary>Starts it: a new token, and the discovery file.</summary>
    public void Start()
    {
        var token = Convert.ToHexString(Guid.NewGuid().ToByteArray());
        var discovery = new EngineDiscovery(ApiRoutes.Version, BaseUrl, token, Environment.ProcessId, "1.0.0-fake");
        File.WriteAllText(DiscoveryPath, JsonSerializer.Serialize(discovery, EngineJson.Options));
        _token = token;
        Starts++;
    }

    /// <summary>A crash: the streams break, requests fail, and the discovery file is gone.</summary>
    public void Kill()
    {
        _token = null;
        DeleteDiscoveryFile();
        foreach (var stream in _streams.Keys)
        {
            stream.Break();
        }
    }

    /// <summary>Sends an event to every open stream.</summary>
    public void Publish(string type, object data)
    {
        var id = Interlocked.Increment(ref _sequence);
        foreach (var stream in _streams.Keys)
        {
            stream.Write(Frame(id, type, data));
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        _requests.Enqueue($"{request.Method} {path}");
        var token = _token;
        if (token is null)
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, "The fake engine is not running.");
        }

        if (request.Headers.Authorization?.Parameter != token)
        {
            return Error(HttpStatusCode.Unauthorized, "api.unauthorized");
        }

        if (request.Method != HttpMethod.Get && path.StartsWith(ApiRoutes.Base + "/items", StringComparison.Ordinal)
            || path.StartsWith(ApiRoutes.Base + "/queue", StringComparison.Ordinal))
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            _bodies.Enqueue($"{request.Method} {path}{request.RequestUri.Query} {body}".TrimEnd());
            if (CommandError is { } error)
            {
                return Error(error.Status, error.Code);
            }

            if (request.Method == HttpMethod.Post && path == ApiRoutes.Items)
            {
                // Inputs with "bad" in them are invalid, with "dup" duplicates; the rest is added.
                var add = await request.Content!.ReadFromJsonAsync<AddItemsRequest>(EngineJson.Options, cancellationToken);
                return Json(new AddItemsResponse([.. (add!.Urls ?? []).Concat(add.VideoIds ?? []).Select((u, i) =>
                    u.Contains("bad", StringComparison.Ordinal)
                        ? new AddItemResult(u, AddItemOutcome.Invalid, null, new Contracts.Messages.EngineMessage("item.invalidUrl", new Dictionary<string, string> { ["input"] = u }, "Not a URL."))
                        : u.Contains("dup", StringComparison.Ordinal)
                            ? new AddItemResult(u, AddItemOutcome.Duplicate, 7, new Contracts.Messages.EngineMessage("item.alreadyQueued", new Dictionary<string, string> { ["input"] = u, ["itemId"] = "7" }, "Queued."))
                            : new AddItemResult(u, AddItemOutcome.Added, 1000 + i, null))]));
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (request.Method != HttpMethod.Get && path.StartsWith(ApiRoutes.Watchers, StringComparison.Ordinal))
        {
            return await WatcherCommandAsync(request, path, cancellationToken);
        }

        if (request.Method == HttpMethod.Post && path.StartsWith(ApiRoutes.Tools + "/", StringComparison.Ordinal))
        {
            _bodies.Enqueue($"POST {path}");
            return CommandError is { } toolError
                ? Error(toolError.Status, toolError.Code)
                : new HttpResponseMessage(path == ApiRoutes.ToolsCheck ? HttpStatusCode.Accepted : HttpStatusCode.NoContent);
        }

        if (path == ApiRoutes.AuthCookies)
        {
            return await AuthCookiesAsync(request, path, cancellationToken);
        }

        if (request.Method == HttpMethod.Get && path.StartsWith(ApiRoutes.Items + "/", StringComparison.Ordinal))
        {
            return long.TryParse(path[(ApiRoutes.Items.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && Details.TryGetValue(id, out var detail)
                ? Json(detail)
                : Error(HttpStatusCode.NotFound, "queue.itemNotFound");
        }

        return (request.Method.Method, path) switch
        {
            ("GET", ApiRoutes.Info) => Json(Info()),
            ("POST", ApiRoutes.Resolve) => await ResolveAsync(request, cancellationToken),
            ("GET", ApiRoutes.Items) => Json(new ItemList([.. Items.Where(i => i.Position > 0).OrderBy(i => i.Position)], Interlocked.Read(ref _sequence), null)),
            ("GET", ApiRoutes.History) => Json(new HistoryList([.. Items.Where(i => i.Position == 0).OrderByDescending(i => i.UpdatedAt)], null)),
            ("GET", ApiRoutes.Watchers) => Json(new WatcherList(Watchers)),
            ("GET", ApiRoutes.Auth) => Json(Auth),
            ("GET", ApiRoutes.Settings) => Json(Settings),
            ("GET", ApiRoutes.Tools) => Json(Tools ?? DefaultTools()),
            ("GET", ApiRoutes.Diagnostics) => Diagnostics is { } zip
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }
                : Error(HttpStatusCode.InternalServerError, "api.internalError"),
            ("PATCH", ApiRoutes.Settings) => await PatchAsync(request, cancellationToken),
            ("POST", ApiRoutes.EngineShutdown) => Shutdown(),
            ("GET", ApiRoutes.Events) => OpenStream(),
            _ => Error(HttpStatusCode.NotFound, "api.notFound"),
        };
    }

    private async Task<HttpResponseMessage> ResolveAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadFromJsonAsync<ResolveRequest>(EngineJson.Options, cancellationToken);
        _resolved.Enqueue(body!.Url!);
        return Resolutions.TryGetValue(body.Url!, out var resolved)
            ? Json(resolved)
            : Error(HttpStatusCode.UnprocessableEntity, "error.unavailable.notFound");
    }

    /// <summary>
    /// <c>POST /watchers</c> (a <c>watch?v=</c> URL is refused as a video; the title comes from <see cref="Resolutions"/>
    /// or is "Kanal"), <c>PATCH</c> and <c>DELETE /watchers/{id}</c>, and <c>POST /watchers/{id}/check</c>. Each is
    /// recorded in <see cref="Bodies"/>; <see cref="CommandError"/> fails them.
    /// </summary>
    private async Task<HttpResponseMessage> WatcherCommandAsync(HttpRequestMessage request, string path, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        _bodies.Enqueue($"{request.Method} {path} {body}".TrimEnd());
        if (CommandError is { } error)
        {
            return Error(error.Status, error.Code);
        }

        if (request.Method == HttpMethod.Post && path == ApiRoutes.Watchers)
        {
            var create = JsonSerializer.Deserialize<CreateWatcherRequest>(body, EngineJson.Options)!;
            if (create.Url!.Contains("watch?v=", StringComparison.Ordinal))
            {
                return Error(HttpStatusCode.UnprocessableEntity, WatcherCodes.NotChannelOrPlaylist);
            }

            var title = Resolutions.TryGetValue(create.Url, out var resolved) ? resolved.Channel ?? resolved.Title : "Kanal";
            var created = new WatcherInfo(
                Watchers.Count == 0 ? 1 : Watchers.Max(w => w.Id) + 1, create.Url, "UC1", null, title, WatcherKind.Channel,
                create.Include ?? new WatcherIncludes(), create.PresetId ?? Settings.DefaultPresetId, create.FolderOverride,
                create.IntervalMinutes ?? WatcherLimits.DefaultIntervalMinutes, create.Enabled ?? true, create.Backfill ?? WatcherBackfill.None,
                create.BackfillCount, DateTimeOffset.UtcNow, null, null, false, DateTimeOffset.UtcNow);
            Watchers = [.. Watchers, created];
            Publish(EventTypes.WatcherUpdated, new WatcherUpdatedData(created));
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(created, options: EngineJson.Options) };
        }

        var rest = path[(ApiRoutes.Watchers.Length + 1)..];
        var check = rest.EndsWith("/check", StringComparison.Ordinal);
        if (!long.TryParse(check ? rest[..^"/check".Length] : rest, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || Watchers.FirstOrDefault(w => w.Id == id) is not { } watcher)
        {
            return Error(HttpStatusCode.NotFound, WatcherCodes.NotFound);
        }

        if (check)
        {
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }

        if (request.Method == HttpMethod.Delete)
        {
            Watchers = [.. Watchers.Where(w => w.Id != id)];
            Publish(EventTypes.WatcherRemoved, new WatcherRemovedData(id));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var patch = JsonSerializer.Deserialize<WatcherPatch>(body, EngineJson.Options)!;
        var changed = watcher with
        {
            Include = patch.Include ?? watcher.Include,
            PresetId = patch.PresetId ?? watcher.PresetId,
            FolderOverride = patch.FolderOverride is null ? watcher.FolderOverride : patch.FolderOverride.Length == 0 ? null : patch.FolderOverride,
            IntervalMinutes = patch.IntervalMinutes ?? watcher.IntervalMinutes,
            Enabled = patch.Enabled ?? watcher.Enabled,
        };
        Watchers = [.. Watchers.Select(w => w.Id == id ? changed : w)];
        Publish(EventTypes.WatcherUpdated, new WatcherUpdatedData(changed));
        return Json(changed);
    }

    private async Task<HttpResponseMessage> AuthCookiesAsync(HttpRequestMessage request, string path, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        _bodies.Enqueue($"{request.Method} {path} {body}".TrimEnd());
        if (AuthError is { } error)
        {
            return Error(error.Status, error.Code);
        }

        if (request.Method == HttpMethod.Delete)
        {
            Auth = new AuthInfo(AuthStatus.NotLoggedIn);
            Publish(EventTypes.AuthChanged, new AuthChangedData(Auth));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        var set = JsonSerializer.Deserialize<SetCookiesRequest>(body, EngineJson.Options)!;
        var stored = set.Cookies?.Count
            ?? set.Netscape!.Split('\n').Count(l => l.Trim().Length > 0 && !l.StartsWith('#')) - SkippedLines.Count;
        Auth = new AuthInfo(AuthStatus.Valid);
        Publish(EventTypes.AuthChanged, new AuthChangedData(Auth));
        return Json(new SetCookiesResponse(Auth, stored, SkippedLines));
    }

    private void DeleteDiscoveryFile()
    {
        if (File.Exists(DiscoveryPath))
        {
            File.Delete(DiscoveryPath);
        }
    }

    private static string Frame(long id, string type, object data) =>
        string.Create(CultureInfo.InvariantCulture, $"id: {id}\nevent: {type}\ndata: {JsonSerializer.Serialize(data, EngineJson.Options)}\n\n");

    private static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: EngineJson.Options) };

    private static HttpResponseMessage Error(HttpStatusCode status, string code) =>
        new(status) { Content = JsonContent.Create(new Contracts.Messages.EngineMessage(code, code), options: EngineJson.Options) };

    private ToolList DefaultTools() => new(
        [
            new ToolDetails(ToolNames.YtDlp, YtDlpVersion, true, true, Settings.YtDlpChannel, null, null),
            new ToolDetails(ToolNames.Ffmpeg, "7.1", true, true, null, null, null),
            new ToolDetails(ToolNames.Deno, "2.5.0", true, true, null, null, null),
        ],
        true,
        Settings.YtDlpChannel);

    private EngineInfo Info() => new(
        ApiRoutes.Version,
        "1.0.0-fake",
        [new ToolInfo(ToolNames.YtDlp, YtDlpVersion, true), new ToolInfo(ToolNames.Ffmpeg, "7.1", true), new ToolInfo(ToolNames.Deno, "2.5.0", true)],
        Auth,
        Blocks);

    private async Task<HttpResponseMessage> PatchAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        _bodies.Enqueue($"PATCH {request.RequestUri!.AbsolutePath} {body}");
        if (SettingsError is { } error)
        {
            return Error(error.Status, error.Code);
        }

        var patch = JsonSerializer.Deserialize<SettingsPatch>(body, EngineJson.Options);
        lock (_lock)
        {
            _settings = _settings with
            {
                DownloadFolder = patch?.DownloadFolder ?? _settings.DownloadFolder,
                DefaultPresetId = patch?.DefaultPresetId ?? _settings.DefaultPresetId,
                ApiPort = patch?.ApiPort ?? _settings.ApiPort,
                YtDlpChannel = patch?.YtDlpChannel ?? _settings.YtDlpChannel,
                UiLanguage = patch?.UiLanguage ?? _settings.UiLanguage,
                KeepDownloadingAfterExit = patch?.KeepDownloadingAfterExit ?? _settings.KeepDownloadingAfterExit,
                CloseToTray = patch?.CloseToTray ?? _settings.CloseToTray,
                SaveTranscript = patch?.SaveTranscript ?? _settings.SaveTranscript,
            };
            return Json(_settings);
        }
    }

    private HttpResponseMessage Shutdown()
    {
        var id = Interlocked.Increment(ref _sequence);
        foreach (var stream in _streams.Keys)
        {
            stream.Write(Frame(id, EventTypes.EngineStopping, new EngineStoppingData()));
            stream.End();
        }

        _token = null;
        DeleteDiscoveryFile();
        return new HttpResponseMessage(HttpStatusCode.Accepted);
    }

    private HttpResponseMessage OpenStream()
    {
        var stream = new PushStream(s => _streams.TryRemove(s, out _));
        _streams.TryAdd(stream, 0);
        var sequence = Interlocked.Read(ref _sequence);
        stream.Write(Frame(sequence, EventTypes.Resync, new ResyncData(sequence)));
        var content = new StreamContent(stream);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>A response body the fake writes to; it can end cleanly or break like a dropped connection.</summary>
    private sealed class PushStream(Action<PushStream> closed) : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private byte[] _current = [];
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Write(string text) => _chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public void End() => _chunks.Writer.TryComplete();

        public void Break() => _chunks.Writer.TryComplete(new IOException("The fake engine dropped the connection."));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_offset >= _current.Length)
            {
                try
                {
                    if (!await _chunks.Reader.WaitToReadAsync(cancellationToken))
                    {
                        return 0;
                    }
                }
                catch (ChannelClosedException ex) when (ex.InnerException is IOException io)
                {
                    throw io;
                }

                _chunks.Reader.TryRead(out var next);
                _current = next ?? [];
                _offset = 0;
            }

            var count = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                End();
                closed(this);
            }

            base.Dispose(disposing);
        }
    }
}
