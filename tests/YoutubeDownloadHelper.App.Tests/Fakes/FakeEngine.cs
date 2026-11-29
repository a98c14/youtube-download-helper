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
using YoutubeDownloadHelper.Contracts.Settings;
using YoutubeDownloadHelper.Contracts.Tools;
using YoutubeDownloadHelper.Contracts.Watchers;

namespace YoutubeDownloadHelper.App.Tests.Fakes;

/// <summary>
/// A fake engine behind an HTTP handler: <c>GET /info</c>, <c>GET /items</c>, <c>GET /watchers</c> (none), <c>GET/PATCH /settings</c>,
/// <c>POST /engine/shutdown</c> and the event stream, enough for the shell. It writes its discovery file to a test data
/// folder while it "runs" (with this test process's PID, so the PID check passes) and deletes it when it stops or is
/// killed. Every start gets a new token, as a real engine restart does. Nothing touches the network.
/// </summary>
public sealed class FakeEngine : HttpMessageHandler
{
    public const string BaseUrl = "http://127.0.0.1:47815";

    private readonly ConcurrentDictionary<PushStream, byte> _streams = new();
    private readonly ConcurrentQueue<string> _requests = new();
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

    /// <summary>The requests so far, as <c>METHOD /path</c>.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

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

        return (request.Method.Method, path) switch
        {
            ("GET", ApiRoutes.Info) => Json(Info()),
            ("GET", ApiRoutes.Items) => Json(new ItemList([], Interlocked.Read(ref _sequence), null)),
            ("GET", ApiRoutes.Watchers) => Json(new WatcherList([])),
            ("GET", ApiRoutes.Settings) => Json(Settings),
            ("PATCH", ApiRoutes.Settings) => Json(await PatchAsync(request, cancellationToken)),
            ("POST", ApiRoutes.EngineShutdown) => Shutdown(),
            ("GET", ApiRoutes.Events) => OpenStream(),
            _ => Error(HttpStatusCode.NotFound, "api.notFound"),
        };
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

    private EngineInfo Info() => new(
        ApiRoutes.Version,
        "1.0.0-fake",
        [new ToolInfo(ToolNames.YtDlp, YtDlpVersion, true), new ToolInfo(ToolNames.Ffmpeg, "7.1", true), new ToolInfo(ToolNames.Deno, "2.5.0", true)],
        new AuthInfo(AuthStatus.NotLoggedIn),
        []);

    private async Task<SettingsInfo> PatchAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var patch = await request.Content!.ReadFromJsonAsync<SettingsPatch>(EngineJson.Options, cancellationToken);
        lock (_lock)
        {
            _settings = _settings with
            {
                UiLanguage = patch?.UiLanguage ?? _settings.UiLanguage,
                KeepDownloadingAfterExit = patch?.KeepDownloadingAfterExit ?? _settings.KeepDownloadingAfterExit,
            };
            return _settings;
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
