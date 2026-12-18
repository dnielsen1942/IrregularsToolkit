using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Irregulars.Core.Events;
using Irregulars.Core.Feed;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.Tests;

public class LiveFeedTests
{
    [Fact]
    public void Access_codes_are_readable_and_compare_loosely()
    {
        var code = FeedAccess.NewCode();
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", code);
        Assert.NotEqual(code, FeedAccess.NewCode());
        Assert.True(FeedAccess.Matches(code.ToLowerInvariant().Replace("-", " "), code));
        Assert.False(FeedAccess.Matches(code[..^1], code));
        Assert.False(FeedAccess.Matches("", ""));
        Assert.False(FeedAccess.Matches(null, code));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("192.168.1.40", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("::ffff:192.168.1.40", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Only_home_network_addresses_are_allowed(string ip, bool ok) =>
        Assert.Equal(ok, FeedAccess.IsLocalNetwork(IPAddress.Parse(ip)));

    private sealed class Rig : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "irr-feed-" + Guid.NewGuid().ToString("N"));
        public readonly EventBus Bus = new();
        public readonly SettingsStore Settings;
        public readonly GameState State;
        public readonly GameTelemetryClient Live;
        public readonly FeedSnapshotBuilder Builder;
        private readonly DataFiles _data;

        public Rig()
        {
            var paths = new AppPaths(Root, Path.Combine(AppContext.BaseDirectory, "data"));
            Settings = new SettingsStore(paths);
            _data = new DataFiles(paths);
            State = new GameState(Bus, Settings, new LocationNames(_data));
            Live = new GameTelemetryClient(Bus, Settings);
            Builder = new FeedSnapshotBuilder(State, Live, Settings) { ModuleIds = new[] { "personal", "flight", "mayday" } };
        }

        public void Dispose()
        {
            _data.Dispose();
            try { Directory.Delete(Root, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public void Snapshot_carries_schema_modules_and_ship_from_telemetry()
    {
        using var rig = new Rig();
        rig.Settings.Current.Modules["flight"] = false;
        var ship = new ShipStatus("ANVL_Hornet_F7C_Mk2_123", "ANVL_Hornet_F7C_Mk2", "Anvil", 22, 40,
            new List<(string, double)> { ("Front", 0), ("Back", 12) }, 50, 70, 120, 3000, 0, 90, false, "Retracted", "Scm", true,
            null, new Dictionary<string, Warning> { ["Fuel"] = Warning.Minor, ["Shields"] = Warning.Nominal },
            new Dictionary<string, bool> { ["Weapons"] = false, ["Shields"] = true });
        var live = new LiveSnapshot(LiveStatus.Live, DateTimeOffset.Now, null, ship, null);

        var s = FeedSnapshotBuilder.Build(rig.State, live, rig.Settings.Current, null, rig.Builder.ModuleIds, "1.2.3", DateTimeOffset.Now);

        Assert.Equal(1, s.Schema);
        Assert.Equal(new[] { "personal", "mayday" }, s.Modules);
        Assert.Equal("live", s.Sources.Telemetry);
        Assert.Equal(22, s.Ship!.Hull);
        Assert.Equal("Front", s.Ship.ShieldFaces[0].Face);
        Assert.Equal(new[] { "Weapons" }, s.Ship.PoweredOff);
        Assert.Single(s.Ship.Warnings);

        var json = JsonSerializer.Serialize(s, LiveFeedServer.Json);
        Assert.Contains("\"hull\":22", json);
        Assert.Contains("\"seat\":\"OnFoot\"", json);
        Assert.DoesNotContain("\"contract\"", json); // nulls left out
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task Server_is_off_by_default_and_serves_only_with_the_code()
    {
        using var rig = new Rig();
        await using var server = new LiveFeedServer(rig.Settings, rig.Builder, rig.Bus) { BindAddress = IPAddress.Loopback };
        Assert.False(rig.Settings.Current.Feed.Enabled);
        await server.ApplyAsync();
        Assert.Equal(FeedState.Off, server.State);

        var port = FreePort();
        rig.Settings.Current.Feed.Enabled = true;
        rig.Settings.Current.Feed.Port = port;
        await server.ApplyAsync();
        Assert.Equal(FeedState.Running, server.State);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/v1/hello")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/v1/snapshot")).StatusCode);

        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/snapshot");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rig.Settings.Current.Feed.AccessCode);
        var ok = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using (var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()))
            Assert.Equal(1, doc.RootElement.GetProperty("schema").GetInt32());

        // Live stream: first message is a snapshot, then bus events follow.
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/api/v1/stream?access_token={rig.Settings.Current.Feed.AccessCode}"), default);
        Assert.Equal("snapshot", await NextKind(ws));
        Assert.Single(server.Clients);

        rig.Bus.Publish(TelemetryEvent.Create(EventTypes.QuantumArrived, EventCategory.Location, "test", summary: "Arrived"));
        Assert.Equal("event", await NextKind(ws, skip: "snapshot"));

        // A web page from another site can't open the stream, even with the code.
        using var evil = new ClientWebSocket();
        evil.Options.SetRequestHeader("Origin", "http://evil.example");
        await Assert.ThrowsAnyAsync<WebSocketException>(() =>
            evil.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/api/v1/stream?access_token={rig.Settings.Current.Feed.AccessCode}"), default));

        // Turning it off closes everything.
        rig.Settings.Current.Feed.Enabled = false;
        await server.ApplyAsync();
        Assert.Equal(FeedState.Off, server.State);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync("/api/v1/hello"));
    }

    [Fact]
    public async Task Busy_port_reports_an_error_instead_of_crashing()
    {
        using var rig = new Rig();
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            rig.Settings.Current.Feed.Enabled = true;
            rig.Settings.Current.Feed.Port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            await using var server = new LiveFeedServer(rig.Settings, rig.Builder, rig.Bus) { BindAddress = IPAddress.Loopback };
            await server.ApplyAsync();
            Assert.Equal(FeedState.Error, server.State);
            Assert.Contains("in use", server.Error);
        }
        finally
        {
            blocker.Stop();
        }
    }

    private static async Task<string> NextKind(ClientWebSocket ws, string? skip = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var sb = new StringBuilder();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer, cts.Token);
                sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
            } while (!r.EndOfMessage);
            using var doc = JsonDocument.Parse(sb.ToString());
            var kind = doc.RootElement.GetProperty("kind").GetString()!;
            if (kind != skip) return kind;
        }
    }
}
