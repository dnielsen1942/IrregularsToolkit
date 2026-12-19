using System.Text.RegularExpressions;
using System.Xml.Linq;
using Grpc.Core;
using Grpc.Net.Client;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;
using Sc.Game.Telemetry.V1;
using AnnState = Sc.Game.Telemetry.V1.VehicleAnnunciator.Types.AnnunciatorState;
using EvType = Sc.Game.Telemetry.V1.GameEvent.Types.GameEventType;
using ScGameState = Sc.Game.Telemetry.V1.GameState;

namespace Irregulars.Core.Telemetry.Live;

/// <summary>
/// Reads Star Citizen's official local telemetry stream (SDK 5.0.4, read-only).
/// Connects to 127.0.0.1 only, reconnects by itself when the game starts or restarts,
/// and never calls TriggerGameAction: the app displays data, it does not press game inputs.
/// </summary>
public sealed class GameTelemetryClient : IDisposable
{
    public const int DefaultPort = 2942;

    private readonly EventBus _bus;
    private readonly SettingsStore _settings;
    private readonly IDisposable _sub;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private CancellationTokenSource? _attempt;
    private Task? _loop;
    private int _announcedPort;
    private string? _gameFolder;

    // The tracked contract's details are only sent once per revision: keep the last ones.
    private uint _contractRevision;
    private LiveContract? _contract;
    private DateTimeOffset _lastPublish;

    public GameTelemetryClient(EventBus bus, SettingsStore settings)
    {
        _bus = bus;
        _settings = settings;
        _sub = bus.Subscribe(EventTypes.TelemetryServiceReady, OnServiceAnnounced);
        settings.Changed += area => { if (area == "telemetry") Reconnect(); };
    }

    public LiveSnapshot Current { get; private set; } = LiveSnapshot.Empty;

    /// <summary>Raised up to ~10 times a second on a background thread.</summary>
    public event Action<LiveSnapshot>? Updated;

    public int Port => _settings.Current.LiveTelemetry.Port > 0 ? _settings.Current.LiveTelemetry.Port
        : _announcedPort > 0 ? _announcedPort : DefaultPort;

    public long FramesReceived { get; private set; }

    /// <summary>Where the passphrase came from: "settings", "user.cfg", "profile" or null.</summary>
    public string? PassphraseSource { get; private set; }

    /// <summary>Game channel folder (e.g. ...\StarCitizen\LIVE), used to find user.cfg.</summary>
    public void SetGameFolder(string? folder) => _gameFolder = folder;

    public void Start() => _loop ??= Environment.GetEnvironmentVariable("IRREGULARS_PREVIEW") is "1" or "mining"
        ? Task.Run(() => PreviewAsync(_cts.Token, Environment.GetEnvironmentVariable("IRREGULARS_PREVIEW") == "mining"))
        : Task.Run(() => RunAsync(_cts.Token));

    /// <summary>
    /// Preview mode (environment variable IRREGULARS_PREVIEW=1 only): plays a moving sample ship so
    /// the instruments can be checked without the game ("mining" plays a Prospector in its mining seat).
    /// Never used otherwise.
    /// </summary>
    private async Task PreviewAsync(CancellationToken ct, bool mining = false)
    {
        var t0 = DateTimeOffset.Now;
        while (!ct.IsCancellationRequested)
        {
            var t = (DateTimeOffset.Now - t0).TotalSeconds;
            Current = mining ? PreviewMining() : PreviewSample(t);
            Updated?.Invoke(Current);
            try { await Task.Delay(200, ct); } catch (OperationCanceledException) { return; }
        }
    }

    internal static LiveSnapshot PreviewSample(double t)
    {
        var wave = (Math.Sin(t / 4) + 1) / 2;
        var ship = new ShipStatus("ANVL_Hornet_F7C_Mk2_PREVIEW", "ANVL_Hornet_F7C_Mk2", "Anvil", 78 - 20 * wave, 60,
            new List<(string, double)> { ("Front", 92 - 70 * wave), ("Back", 100), ("Left", 64), ("Right", 18 + 30 * wave) },
            41, 77, 140 + 80 * wave, 1350 + 40 * Math.Sin(t), 220 + 60 * wave, (t * 6) % 360, false, "Retracted", "Scm", true,
            null,
            new Dictionary<string, Warning> { ["Shields"] = wave > 0.6 ? Warning.Major : Warning.Minor, ["Hit"] = wave > 0.5 ? Warning.Minor : Warning.Nominal, ["Proximity"] = Warning.Nominal, ["Power"] = Warning.Nominal },
            new Dictionary<string, bool> { ["Power plant"] = true, ["Engines"] = true, ["Weapons"] = true, ["Coolers"] = true, ["Life support"] = true, ["Gravity"] = true, ["Sensors"] = true, ["Shield gens"] = true, ["Emitters"] = false });
        var player = new PlayerVitals("Preview-Pilot", 86, 97, 72, 64, 36.8, 92, 0, "Seated", "Pilot", "Combat", "Pilot seat",
            1_250_000, 1, new LiveLocation(new[] { "Stanton", "Crusader", "Daymar" }, new[] { "Stanton", "Stanton2", "Stanton2b" }, "Crusader Security", false),
            null, true, -40);
        return new LiveSnapshot(LiveStatus.Live, DateTimeOffset.Now, player, ship, new GameInfo("InGame", false, "preview", "Preview shard", 42));
    }

    internal static LiveSnapshot PreviewMining()
    {
        var ship = new ShipStatus("MISC_Prospector_PREVIEW", "MISC_Prospector", "MISC", 100, 100,
            new List<(string, double)> { ("Front", 100), ("Back", 100), ("Left", 100), ("Right", 100) },
            88, 95, 2, 640, 31, 120, false, "Deployed", "Scm", true, null,
            new Dictionary<string, Warning>(), new Dictionary<string, bool> { ["Power plant"] = true, ["Weapons"] = true });
        var player = new PlayerVitals("Preview-Pilot", 100, 100, 80, 80, 36.8, 75, 0, "Seated", "Pilot", "Mining", "Pilot seat",
            1_250_000, 0, new LiveLocation(new[] { "Stanton", "Crusader", "Daymar" }, new[] { "Stanton", "Stanton2", "Stanton2b" }, "Crusader Security", false),
            null, true, -40);
        return new LiveSnapshot(LiveStatus.Live, DateTimeOffset.Now, player, ship, new GameInfo("InGame", false, "preview", "Preview shard", 42),
            new List<LiveWeapon> { new("Helix I Mining Laser", true, true, true) });
    }

    /// <summary>Drop the current attempt and try again now.</summary>
    public void Reconnect()
    {
        lock (_gate) _attempt?.Cancel();
    }

    private void OnServiceAnnounced(TelemetryEvent e)
    {
        if (int.TryParse(e.Get("port"), out var port) && port > 0) _announcedPort = port;
        if (!e.IsReplay) Reconnect(); // game just started: don't wait out the backoff
    }

    private async Task RunAsync(CancellationToken stop)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!stop.IsCancellationRequested)
        {
            if (!_settings.Current.LiveTelemetry.Enabled)
            {
                SetStatus(LiveStatus.Off);
                await Sleep(TimeSpan.FromSeconds(2), stop);
                continue;
            }

            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop);
            lock (_gate) _attempt = attempt;
            try
            {
                await StreamOnceAsync(attempt.Token);
                delay = TimeSpan.FromSeconds(2);
            }
            catch (RpcException ex) when (ex.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
            {
                if (Current.Status != LiveStatus.Unauthorized)
                    Log.Warn("Live telemetry: passphrase missing or wrong. Copy it from the game's Options > Comms, FOIP, VR & Head Tracking > Game Telemetry Passphrase into Settings.");
                SetStatus(LiveStatus.Unauthorized);
                delay = TimeSpan.FromSeconds(10);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.ResourceExhausted)
            {
                delay = TimeSpan.FromSeconds(3); // too many bad passphrases; the game blocks briefly
            }
            catch (Exception) when (attempt.IsCancellationRequested && !stop.IsCancellationRequested)
            {
                delay = TimeSpan.Zero; // asked to reconnect
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                if (Current.Status is LiveStatus.Live or LiveStatus.Connected)
                    Log.Info($"Live telemetry disconnected ({ex.GetType().Name})");
                SetStatus(LiveStatus.Waiting);
                delay = TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds * 1.5, 2, 15));
            }
            finally
            {
                lock (_gate) _attempt = null;
            }
            await Sleep(delay, stop);
        }
    }

    private async Task StreamOnceAsync(CancellationToken ct)
    {
        using var channel = GrpcChannel.ForAddress($"http://127.0.0.1:{Port}", new GrpcChannelOptions
        {
            HttpHandler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(3),
                KeepAlivePingDelay = TimeSpan.FromSeconds(20),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(10)
            }
        });
        var client = new GameTelemetryService.GameTelemetryServiceClient(channel);

        var headers = new Metadata();
        var pass = ResolvePassphrase();
        if (pass is not null) headers.Add("authorization", "Bearer " + pass); // "Bearer " is case-sensitive

        using var call = client.TelemetryStream(new TelemetryStreamRequest(), headers, cancellationToken: ct);
        await call.ResponseHeadersAsync;
        Log.Info($"Live telemetry connected on 127.0.0.1:{Port}" + (PassphraseSource is null ? "" : $" (passphrase from {PassphraseSource})"));
        SetStatus(LiveStatus.Connected);

        await foreach (var frame in call.ResponseStream.ReadAllAsync(ct))
            OnFrame(frame);
    }

    /// <summary>Settings first, then the game's user.cfg, then the generated one saved in the game profile.</summary>
    private string? ResolvePassphrase()
    {
        var p = _settings.Current.LiveTelemetry.Passphrase?.Trim();
        if (!string.IsNullOrEmpty(p)) { PassphraseSource = "settings"; return p; }

        if (_gameFolder is { } dir)
        {
            try
            {
                foreach (var name in new[] { "user.cfg", "USER.cfg" })
                {
                    var cfg = Path.Combine(dir, name);
                    if (!File.Exists(cfg)) continue;
                    var m = Regex.Match(File.ReadAllText(cfg), @"^\s*server\.game\.telemetry\.passphrase\s*=?\s*(\S+)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                    if (m.Success) { PassphraseSource = "user.cfg"; return m.Groups[1].Value; }
                }

                // Generated passphrases are saved with the game profile settings.
                var profiles = Path.Combine(dir, "user", "client", "0", "Profiles");
                if (Directory.Exists(profiles))
                    foreach (var attr in Directory.EnumerateFiles(profiles, "attributes.xml", SearchOption.AllDirectories))
                    {
                        var hit = XDocument.Load(attr).Descendants("Attr")
                            .FirstOrDefault(a => ((string?)a.Attribute("name"))?.Contains("telemetry", StringComparison.OrdinalIgnoreCase) == true &&
                                                 ((string?)a.Attribute("name"))?.Contains("passphrase", StringComparison.OrdinalIgnoreCase) == true);
                        var v = (string?)hit?.Attribute("value");
                        if (!string.IsNullOrWhiteSpace(v)) { PassphraseSource = "profile"; return v.Trim(); }
                    }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not read the telemetry passphrase from game files: {ex.Message}");
            }
        }
        PassphraseSource = null;
        return null;
    }

    private void OnFrame(TelemetryStreamResponse f)
    {
        FramesReceived++;

        // Contract details arrive once per revision; cache them.
        if (f.Actor?.State?.TrackedContract is { } tc)
        {
            if (tc.Details is { } d && (tc.Revision != _contractRevision || _contract is null))
            {
                _contractRevision = tc.Revision;
                _contract = new LiveContract(d.ContractId, d.Title, d.GiverName,
                    d.CurrentObjective is { } o && o.Text.Length > 0 ? o.Text : null,
                    (int)d.ObjectivesCompleted, (int)d.ObjectivesTotal,
                    d.HasEndsAtUnixMs ? DateTimeOffset.FromUnixTimeMilliseconds(d.EndsAtUnixMs) : null);
            }
        }
        else if (f.Actor is not null)
        {
            _contract = null;
            _contractRevision = 0;
        }

        if (f.Events is { } ev)
            foreach (var e in ev.Events)
                PublishGameEvent(e.Type);

        var now = DateTimeOffset.Now;
        if (now - _lastPublish < TimeSpan.FromMilliseconds(100) && Current.IsLive) return;
        _lastPublish = now;
        Current = new LiveSnapshot(LiveStatus.Live, now,
            f.Actor is null ? null : MapActor(f.Actor, _contract),
            f.Vehicle?.State is { } v ? MapShip(v) : null,
            f.Game is null ? null : MapGame(f.Game),
            f.Weapons is { } w ? w.Weapons.Where(x => x.Name.Length > 0)
                .Select(x => new LiveWeapon(x.Name, x.IsPowered, x.ReadyToFire, x.ContainedInPreset)).ToList() : null);
        Updated?.Invoke(Current);
    }

    private void PublishGameEvent(EvType type)
    {
        var (name, summary) = type switch
        {
            EvType.ActorDowned => (EventTypes.PlayerDowned, "You are downed"),
            EvType.ActorDead => (EventTypes.PlayerDied, "You died"),
            EvType.ActorRespawn => (EventTypes.PlayerRespawned, "Respawned"),
            EvType.ActorEnterSeat => (EventTypes.SeatEntered, "Took a seat"),
            EvType.ActorLeaveSeat => (EventTypes.SeatLeft, "Left a seat"),
            _ => ((string?)null, "")
        };
        if (name is null) return;
        var cat = name is EventTypes.SeatEntered or EventTypes.SeatLeft ? EventCategory.Vehicle : EventCategory.Combat;
        _bus.Publish(TelemetryEvent.Create(name, cat, "Telemetry", summary: summary));
    }

    internal static PlayerVitals MapActor(ActorFrame a, LiveContract? contract)
    {
        var vit = a.Vitals;
        var st = a.State;
        LiveLocation? loc = null;
        if (st?.Location is { } l)
            loc = new LiveLocation(
                l.Hierarchy.Select(h => h.DisplayName.Length > 0 ? h.DisplayName : h.Id).ToList(),
                l.Hierarchy.Select(h => h.Id).ToList(),
                l.Jurisdiction is { } j ? (j.DisplayName.Length > 0 ? j.DisplayName : j.Id) : null,
                l.ArmisticeZone);

        return new PlayerVitals(
            string.IsNullOrEmpty(st?.PlayerName) ? null : st.PlayerName,
            Pct(vit?.Health, 100), Pct(vit?.Oxygen, 1), Pct(vit?.Hunger, 100), Pct(vit?.Thirst, 100),
            vit?.BodyTemperature?.Current,
            vit is null || vit.HeartRate == 0 ? null : vit.HeartRate,
            vit?.IntoxicationLevel ?? 0,
            st?.Locomotion switch
            {
                ActorLocomotionState.OnFoot => "OnFoot",
                ActorLocomotionState.Eva => "Eva",
                ActorLocomotionState.Seated => "Seated",
                _ => ""
            },
            st?.CrewRole switch
            {
                ActorCrewRole.Pilot => "Pilot",
                ActorCrewRole.Gunner => "Gunner",
                ActorCrewRole.Crew => "Crew",
                _ => ""
            },
            st is { HasOperatorMode: true } ? st.OperatorMode switch
            {
                ActorOperatorMode.Inactive => "Inactive",
                ActorOperatorMode.Flight => "Flight",
                ActorOperatorMode.Combat => "Combat",
                ActorOperatorMode.Turret => "Turret",
                ActorOperatorMode.Missile => "Missile",
                ActorOperatorMode.Scanning => "Scanning",
                ActorOperatorMode.Mining => "Mining",
                ActorOperatorMode.QuantumNavigation => "Quantum",
                ActorOperatorMode.Refuel => "Refuel",
                ActorOperatorMode.Salvage => "Salvage",
                _ => null
            } : null,
            string.IsNullOrEmpty(st?.SeatName) ? null : st.SeatName,
            st?.UecBalance ?? 0,
            (int)(st?.CrimeStat ?? 0),
            loc,
            st?.TrackedContract is null ? null : contract,
            a.Environment?.BreathableAtmosphere,
            a.Environment?.ExternalTemperature);
    }

    private static readonly string[] FaceNames4 = { "Front", "Back", "Left", "Right" };

    internal static ShipStatus MapShip(VehicleState v)
    {
        double? hull = v.HasHealth ? Math.Clamp(v.Health * 100, 0, 100) : null;

        var faces = new List<(string, double)>();
        if (v.Shields is { } sh)
            for (var i = 0; i < sh.Faces.Count; i++)
            {
                var name = sh.Faces.Count switch
                {
                    1 => "Bubble",
                    2 => i == 0 ? "Front" : "Back",
                    _ => i < FaceNames4.Length ? FaceNames4[i] : $"Face {i + 1}"
                };
                faces.Add((name, Math.Clamp(sh.Faces[i] * 100d, 0, 100)));
            }

        var ins = v.Flight?.Instruments;
        var ann = new Dictionary<string, Warning>();
        if (v.Annunciators is { } n)
        {
            void Add(string k, AnnState s) { if (s != AnnState.Unspecified) ann[k] = Map(s); }
            Add("Power", n.Pwr); Add("Weapons", n.Wpn); Add("Thrusters", n.Thr); Add("Shields", n.Shld);
            Add("Cooling", n.Cool); Add("Quantum", n.Qdrv); Add("Radar", n.Radr); Add("Proximity", n.Prox);
            Add("Hit", n.Hit); Add("Missile", n.Misl);
        }

        var power = new Dictionary<string, bool>();
        if (v.Power is { } p)
        {
            power["Power plant"] = p.Powerplants; power["Engines"] = p.Engines; power["Weapons"] = p.Weapons;
            power["Coolers"] = p.Coolers; power["Life support"] = p.LifeSupport; power["Gravity"] = p.GravityGenerators;
            power["Sensors"] = p.Sensors; power["Shield gens"] = p.ShieldGenerators; power["Emitters"] = p.ShieldEmitters;
        }

        QuantumStatus? qt = null;
        if (v.QuantumTravel is { } q)
            qt = new QuantumStatus(
                q.State switch
                {
                    QuantumTravelState.Off => "Off",
                    QuantumTravelState.Idle => "Idle",
                    QuantumTravelState.Aligning => "Aligning",
                    QuantumTravelState.Traveling => "Traveling",
                    QuantumTravelState.Cooldown => "Cooldown",
                    _ => "Unknown"
                },
                Math.Clamp(q.SpoolRatio * 100d, 0, 100),
                Math.Clamp(q.CalibrationRatio * 100d, 0, 100),
                q.Destination is { } d ? (d.DisplayName.Length > 0 ? d.DisplayName : d.Id) : null,
                q.HasEtaSeconds ? q.EtaSeconds : null,
                q.HasRemainingDistanceM ? q.RemainingDistanceM / 1000 : null);

        return new ShipStatus(
            v.Name, v.ClassName, v.Manufacturer,
            hull,
            v.Shields is null ? null : Math.Clamp(v.Shields.Level * 100d, 0, 100),
            faces,
            ins is null ? null : Math.Clamp(ins.HydrogenFuel * 100d, 0, 100),
            ins is { HasQuantumFuel: true } ? Math.Clamp(ins.QuantumFuel * 100d, 0, 100) : null,
            ins?.Speed ?? 0,
            ins is { HasAltitude: true } ? ins.Altitude : null,
            ins?.RadarAltitude ?? 0,
            ins?.Heading ?? 0,
            v.Flight?.State?.IsLanded ?? false,
            v.Flight?.State is { HasGear: true } fs ? fs.Gear.ToString() : null,
            v.MasterMode?.Mode switch
            {
                VehicleMasterMode.Navigation => "Nav",
                VehicleMasterMode.Scm => "Scm",
                VehicleMasterMode.Stealth => "Stealth",
                _ => null
            },
            v.MasterMode?.Spooled ?? false,
            qt, ann, power);
    }

    private static GameInfo MapGame(GameFrame g) => new(
        g.State switch
        {
            ScGameState.FrontEnd => "Menu",
            ScGameState.Loading => "Loading",
            ScGameState.InGame => "InGame",
            _ => "Unknown"
        },
        g.MenuOpen,
        g.Debug is { HasShardId: true } d1 ? d1.ShardId : null,
        g.Debug is { HasShardName: true } d2 ? d2.ShardName : null,
        g.Debug?.Network?.PingMs);

    private static Warning Map(AnnState s) => s switch
    {
        AnnState.Off => Warning.Off,
        AnnState.MinorFlashing or AnnState.MinorOn => Warning.Minor,
        AnnState.MajorFlashing or AnnState.MajorOn => Warning.Major,
        _ => Warning.Nominal
    };

    private static double? Pct(Gauge? g, double scale) =>
        g is null ? null : Math.Clamp(g.Current / (g.Max > 0 ? g.Max : scale) * 100, 0, 100);

    private void SetStatus(LiveStatus s)
    {
        if (Current.Status == s && Current.Player is null && Current.Ship is null) return;
        Current = LiveSnapshot.Empty with { Status = s };
        Updated?.Invoke(Current);
    }

    private static async Task Sleep(TimeSpan t, CancellationToken ct)
    {
        try { await Task.Delay(t, ct); } catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _sub.Dispose();
        _cts.Cancel();
        try { _loop?.Wait(1500); } catch { }
        _cts.Dispose();
    }
}
