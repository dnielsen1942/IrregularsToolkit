using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Irregulars.Core.Feed;

public sealed record FeedClient(string Id, string Address, DateTimeOffset Since);

public enum FeedState { Off, Starting, Running, Error }

/// <summary>
/// Read-only live data feed for companion apps (a future browser view or Android tablet app) on the
/// home network. The PC app stays the only thing reading telemetry, Game.log and OCR; this just
/// republishes what it already knows. Off unless turned on in Settings. Nothing here can change
/// state, send a MAYDAY or touch the game.
///
///   GET /                 reserved for the future browser view (placeholder page for now)
///   GET /api/v1/hello     app name, version, schema (no code needed; for pairing)
///   GET /api/v1/snapshot  current snapshot                     (code needed)
///   GET /api/v1/events    recent events, ?limit=1..200         (code needed)
///   GET /api/v1/stream    WebSocket: snapshot + event messages (code needed)
///
/// The access code goes in "Authorization: Bearer CODE" or, for browsers' WebSocket API which
/// can't set headers, "?access_token=CODE". See docs/companion-feed.md.
/// </summary>
public sealed class LiveFeedServer : IAsyncDisposable, IDisposable
{
    public const int DefaultPort = 29450;
    private const int MaxStreams = 8;
    private const int EventBuffer = 200;
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Resend = TimeSpan.FromSeconds(10);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly SettingsStore _settings;
    private readonly FeedSnapshotBuilder _builder;
    private readonly EventBus _bus;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, FeedStream> _streams = new();
    private readonly ConcurrentQueue<FeedEvent> _recent = new();
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Window)> _failures = new();

    private WebApplication? _app;
    private CancellationTokenSource? _cts;
    private IDisposable? _busSub;
    private string? _lastCompare;
    private string _lastSnapshotMessage = "";
    private DateTimeOffset _lastSent;

    public LiveFeedServer(SettingsStore settings, FeedSnapshotBuilder builder, EventBus bus)
    {
        _settings = settings;
        _builder = builder;
        _bus = bus;
        if (string.IsNullOrWhiteSpace(settings.Current.Feed.AccessCode))
        {
            settings.Current.Feed.AccessCode = FeedAccess.NewCode();
            settings.Update("feed.code");
        }
        settings.Changed += area => { if (area == "feed") _ = ApplyAsync(); };
    }

    /// <summary>All IPv4 adapters. Tests use loopback so they never trigger a firewall prompt.</summary>
    internal IPAddress BindAddress { get; init; } = IPAddress.Any;

    public FeedState State { get; private set; } = FeedState.Off;
    public string? Error { get; private set; }
    public int Port { get; private set; }
    public IReadOnlyList<FeedClient> Clients => _streams.Values.Select(s => s.Client).OrderBy(c => c.Since).ToList();
    public event Action? StatusChanged;

    /// <summary>Starts, restarts or stops the server to match Settings.</summary>
    public async Task ApplyAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            var f = _settings.Current.Feed;
            if (f.Enabled) await StartCoreAsync(f.Port is >= 1024 and <= 65535 ? f.Port : DefaultPort).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>New access code; every connected device is dropped and must use the new one.</summary>
    public void RegenerateCode()
    {
        _settings.Current.Feed.AccessCode = FeedAccess.NewCode();
        _settings.Update("feed.code");
        foreach (var s in _streams.Values) s.Cancel.Cancel();
        Changed();
    }

    private async Task StartCoreAsync(int port)
    {
        Port = port;
        State = FeedState.Starting;
        Error = null;
        Changed();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "IrregularsToolkit.Feed"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            // IPv4 only, explicitly: home devices use the IPv4 address shown in Settings, and a dual-mode
            // IPv6 socket can 'succeed' on Windows while another program actually owns the IPv4 port.
            k.Listen(BindAddress, port);
            k.AddServerHeader = false;
            k.Limits.MaxConcurrentConnections = 32;
            k.Limits.MaxRequestBodySize = 4 * 1024;
        });

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Use(Guard);
        app.MapGet("/", () => Results.Content(PlaceholderPage, "text/html; charset=utf-8"));
        app.MapGet("/api/v1/hello", () => Results.Json(new
        {
            app = "Irregulars Toolkit",
            version = _builder.Version,
            schema = FeedSnapshot.CurrentSchema,
            auth = "bearer",
            endpoints = new[] { "/api/v1/snapshot", "/api/v1/events", "/api/v1/stream" }
        }, Json));
        app.MapGet("/api/v1/snapshot", (HttpContext ctx) => Authorized(ctx) ? Results.Json(_builder.Build(), Json) : Denied(ctx));
        app.MapGet("/api/v1/events", (HttpContext ctx, int? limit) =>
            Authorized(ctx) ? Results.Json(RecentEvents(Math.Clamp(limit ?? 50, 1, EventBuffer)), Json) : Denied(ctx));
        app.Map("/api/v1/stream", StreamAsync);

        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            State = FeedState.Error;
            Error = ex is IOException || ex.InnerException is System.Net.Sockets.SocketException
                ? $"Port {port} is already in use by another program. Pick another port."
                : ex.Message;
            Log.Warn($"Live feed failed to start: {ex.Message}");
            Changed();
            return;
        }

        _app = app;
        _cts = new CancellationTokenSource();
        _busSub = _bus.Subscribe(OnEvent, e => !e.IsReplay && e.Type != EventTypes.OcrRead);
        _ = Task.Run(() => PumpAsync(_cts.Token));
        State = FeedState.Running;
        Log.Info($"Live feed listening on port {port}");
        Changed();
    }

    private async Task StopCoreAsync()
    {
        if (_app is null && State == FeedState.Off) return;
        _busSub?.Dispose();
        _busSub = null;
        _cts?.Cancel();
        foreach (var s in _streams.Values) s.Cancel.Cancel();
        if (_app is { } app)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await app.StopAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Warn($"Live feed stop: {ex.Message}"); }
            await app.DisposeAsync().ConfigureAwait(false);
            Log.Info("Live feed stopped");
        }
        _cts?.Dispose();
        _app = null;
        _cts = null;
        _lastCompare = null;
        _streams.Clear();
        State = FeedState.Off;
        Error = null;
        Changed();
    }

    // ---- request guard: home network only, cross-site WebSocket refused, brute-force throttled ----

    private async Task Guard(HttpContext ctx, Func<Task> next)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (!FeedAccess.IsLocalNetwork(ip))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (_failures.TryGetValue(Key(ip), out var f) && f.Count >= 10 && DateTimeOffset.Now - f.Window < TimeSpan.FromMinutes(1))
        {
            ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }
        // A web page on another site can open a WebSocket here from a browser on the LAN; browsers
        // always send Origin for that, so refuse any Origin that isn't this server itself.
        if (ctx.Request.Headers.Origin is { Count: > 0 } origin &&
            !(Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var o) &&
              string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        await next().ConfigureAwait(false);
    }

    private bool Authorized(HttpContext ctx)
    {
        string? presented = null;
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) presented = auth[7..];
        else if (ctx.Request.Query.TryGetValue("access_token", out var q)) presented = q.ToString();

        var ok = FeedAccess.Matches(presented, _settings.Current.Feed.AccessCode);
        var key = Key(ctx.Connection.RemoteIpAddress);
        if (ok) _failures.TryRemove(key, out _);
        else _failures.AddOrUpdate(key, _ => (1, DateTimeOffset.Now),
            (_, f) => DateTimeOffset.Now - f.Window > TimeSpan.FromMinutes(1) ? (1, DateTimeOffset.Now) : (f.Count + 1, f.Window));
        return ok;
    }

    private static IResult Denied(HttpContext ctx) =>
        Results.Json(new { error = "Access code missing or wrong. It's in the PC app under Settings › Companion feed." }, Json,
            statusCode: StatusCodes.Status401Unauthorized);

    private static string Key(IPAddress? ip) => ip?.ToString() ?? "?";

    // ---- streaming ----

    private sealed class FeedStream(FeedClient client)
    {
        public FeedClient Client { get; } = client;
        public Channel<string> Queue { get; } = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });
        public CancellationTokenSource Cancel { get; } = new();
    }

    private async Task StreamAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsync("WebSocket only. Use /api/v1/snapshot for a single read.").ConfigureAwait(false);
            return;
        }
        if (!Authorized(ctx))
        {
            await Denied(ctx).ExecuteAsync(ctx).ConfigureAwait(false);
            return;
        }
        if (_streams.Count >= MaxStreams)
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        using var socket = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var stream = new FeedStream(new FeedClient(Guid.NewGuid().ToString("N")[..8],
            ctx.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "?", DateTimeOffset.Now));
        _streams[stream.Client.Id] = stream;
        Changed();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, stream.Cancel.Token, _cts?.Token ?? default);
        var token = linked.Token;
        try
        {
            stream.Queue.Writer.TryWrite(Envelope("snapshot", _builder.Build()));
            foreach (var e in RecentEvents(20)) stream.Queue.Writer.TryWrite(Envelope("event", e));

            var receive = DrainAsync(socket, token); // notices when the device closes the socket
            await foreach (var msg in stream.Queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (socket.State != WebSocketState.Open || receive.IsCompleted) break;
                await socket.SendAsync(Encoding.UTF8.GetBytes(msg), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            _streams.TryRemove(stream.Client.Id, out _);
            if (socket.State == WebSocketState.Open)
                try
                {
                    using var t = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", t.Token).ConfigureAwait(false);
                }
                catch { /* already gone */ }
            Changed();
        }
    }

    /// <summary>Reads (and ignores) whatever the device sends until it closes.</summary>
    private static async Task DrainAsync(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var r = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) return;
            }
        }
        catch { /* closed */ }
    }

    /// <summary>Four times a second: rebuild the snapshot and push it if anything changed.</summary>
    private async Task PumpAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (_streams.IsEmpty) continue;
                try
                {
                    var snap = _builder.Build();
                    var compare = JsonSerializer.Serialize(snap with { Time = default }, Json);
                    if (compare == _lastCompare && DateTimeOffset.Now - _lastSent < Resend) continue;
                    _lastCompare = compare;
                    _lastSent = DateTimeOffset.Now;
                    _lastSnapshotMessage = Envelope("snapshot", snap);
                    foreach (var s in _streams.Values) s.Queue.Writer.TryWrite(_lastSnapshotMessage);
                }
                catch (Exception ex)
                {
                    // State is updated on other threads; a torn read just waits for the next tick.
                    Log.Warn($"Live feed snapshot: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void OnEvent(TelemetryEvent e)
    {
        var fe = FeedEvent.From(e);
        _recent.Enqueue(fe);
        while (_recent.Count > EventBuffer) _recent.TryDequeue(out _);
        if (_streams.IsEmpty) return;
        var msg = Envelope("event", fe);
        foreach (var s in _streams.Values) s.Queue.Writer.TryWrite(msg);
    }

    private IReadOnlyList<FeedEvent> RecentEvents(int limit)
    {
        var all = _recent.ToArray();
        return all.Skip(Math.Max(0, all.Length - limit)).ToList();
    }

    internal static string Envelope<T>(string kind, T data) =>
        JsonSerializer.Serialize(new { kind, data }, Json);

    private void Changed()
    {
        try { StatusChanged?.Invoke(); }
        catch (Exception ex) { Log.Warn($"Live feed status handler: {ex.Message}"); }
    }

    public void Dispose() => DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(4));

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await StopCoreAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private const string PlaceholderPage = """
        <!doctype html>
        <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Irregulars Toolkit</title>
        <style>body{background:#1e1f21;color:#c9c9c4;font:15px/1.5 Bahnschrift,Segoe UI,sans-serif;margin:0;display:grid;place-items:center;min-height:100vh}
        main{max-width:30em;padding:2em;border:1px solid #3a3b3e}h1{font-size:15px;letter-spacing:.12em;color:#c8a86a;margin:0 0 .6em}</style></head>
        <body><main><h1>IRREGULARS TOOLKIT</h1>
        <p>The live feed is running on this PC.</p>
        <p>The browser view isn't built yet. When it is, it will open here.</p></main></body></html>
        """;
}
