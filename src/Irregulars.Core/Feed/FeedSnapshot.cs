using Irregulars.Core.Events;
using Irregulars.Core.Mayday;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.Feed;

// The JSON shape companion apps read. Versioned by FeedSnapshot.Schema: add fields freely,
// but bump the schema (and update docs/companion-feed.md) before renaming or removing one.

public sealed record FeedSnapshot(
    int Schema,
    string App,
    string Version,
    DateTimeOffset Time,
    FeedSources Sources,
    FeedSession Session,
    FeedPlayer Player,
    FeedShip? Ship,
    FeedContract? Contract,
    FeedMayday Mayday,
    IReadOnlyList<string> Modules)
{
    public const int CurrentSchema = 1;
}

/// <summary>Where the numbers come from. Telemetry: off / waiting / connected / live / unauthorized.</summary>
public sealed record FeedSources(string Telemetry, DateTimeOffset? LastFrame, bool GameRunning);

public sealed record FeedSession(string? Handle, string? Shard, DateTimeOffset? Start, int Kills, int Deaths, int VehicleKills);

public sealed record FeedPlayer(
    string Location,
    string? LocationFull,
    string? Jurisdiction,
    bool Armistice,
    double[]? Coordinates,
    string Seat,
    string? Activity,
    int CrimeStat,
    long? Balance,
    double? Health,
    double? Oxygen,
    double? Hunger,
    double? Thirst,
    double? BodyTempC,
    string? QuantumTarget);

/// <summary>State: nominal / disabled / destroyed. Percentages are 0..100; null means not known.</summary>
public sealed record FeedShip(
    string Name,
    string? Maker,
    string? ClassName,
    string State,
    double? Hull,
    double? Shields,
    IReadOnlyList<FeedShieldFace> ShieldFaces,
    double? Hydrogen,
    double? QuantumFuel,
    double? Speed,
    double? Altitude,
    double? Heading,
    bool? Landed,
    string? Gear,
    string? MasterMode,
    FeedQuantum? Quantum,
    IReadOnlyList<FeedWarning> Warnings,
    IReadOnlyList<string> PoweredOff);

public sealed record FeedShieldFace(string Face, double Pct);
public sealed record FeedWarning(string Name, string Level);
public sealed record FeedQuantum(string State, double SpoolPct, string? Destination, double? EtaSeconds, double? RemainingKm);
public sealed record FeedContract(string Title, string Giver, string? Objective, int Done, int Total, DateTimeOffset? EndsAt);
public sealed record FeedMayday(bool Enabled, bool AutoPrompt, int CooldownSeconds, DateTimeOffset? LastSent);

/// <summary>One journal-style event (no raw log text).</summary>
public sealed record FeedEvent(DateTimeOffset Time, string Type, string Category, string Summary, IReadOnlyDictionary<string, string> Fields)
{
    public static FeedEvent From(TelemetryEvent e) =>
        new(e.Timestamp, e.Type, e.Category.ToString(), e.Summary, e.Fields);
}

/// <summary>Builds a <see cref="FeedSnapshot"/> from what the PC app already knows. Read-only.</summary>
public sealed class FeedSnapshotBuilder
{
    private readonly GameState _state;
    private readonly GameTelemetryClient _live;
    private readonly SettingsStore _settings;
    private readonly MaydayMonitor? _mayday;

    public FeedSnapshotBuilder(GameState state, GameTelemetryClient live, SettingsStore settings, MaydayMonitor? mayday = null)
    {
        _state = state;
        _live = live;
        _settings = settings;
        _mayday = mayday;
        Version = typeof(FeedSnapshotBuilder).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    public string Version { get; init; }

    /// <summary>Every feature module id the app has; set by the app at startup.</summary>
    public IReadOnlyList<string> ModuleIds { get; set; } = Array.Empty<string>();

    public FeedSnapshot Build() => Build(_state, _live.Current, _settings.Current, _mayday, ModuleIds, Version, DateTimeOffset.Now);

    internal static FeedSnapshot Build(GameState state, LiveSnapshot live, AppSettings settings, MaydayMonitor? mayday,
        IReadOnlyList<string> moduleIds, string version, DateTimeOffset now)
    {
        var p = live.IsLive ? live.Player : null;
        var loc = state.LiveLocation;

        var player = new FeedPlayer(
            Location: state.LocationDisplay,
            LocationFull: loc?.Full,
            Jurisdiction: loc?.Jurisdiction,
            Armistice: loc?.ArmisticeZone ?? false,
            Coordinates: state.Coordinates is { } c ? new[] { c.X, c.Y, c.Z } : null,
            Seat: state.Vehicle is null ? "OnFoot" : state.Seat.ToString(),
            Activity: state.ActivityMode,
            CrimeStat: state.CrimeStat,
            Balance: state.Balance,
            Health: Round(p?.HealthPct),
            Oxygen: Round(p?.OxygenPct),
            Hunger: Round(p?.HungerPct),
            Thirst: Round(p?.ThirstPct),
            BodyTempC: Round(p?.BodyTempC),
            QuantumTarget: state.QuantumTarget);

        return new FeedSnapshot(
            FeedSnapshot.CurrentSchema,
            "Irregulars Toolkit",
            version,
            now,
            new FeedSources(live.Status.ToString().ToLowerInvariant(), live.LastFrame, state.GameRunning),
            new FeedSession(state.Handle, state.Shard, state.SessionStart, state.Kills, state.Deaths, state.VehicleKills),
            player,
            Ship(state, live.IsLive ? live.Ship : null),
            state.TrackedContract is { } k
                ? new FeedContract(k.Title, k.Giver, k.CurrentObjective, k.ObjectivesCompleted, k.ObjectivesTotal, k.EndsAt)
                : null,
            new FeedMayday(settings.IsModuleEnabled("mayday"), settings.Mayday.AutoPrompt,
                (int)Math.Ceiling((mayday?.CooldownLeft ?? TimeSpan.Zero).TotalSeconds), mayday?.LastSent),
            moduleIds.Where(settings.IsModuleEnabled).ToList());
    }

    private static FeedShip? Ship(GameState state, ShipStatus? s)
    {
        var v = state.Vehicle;
        if (s is null && v is null) return null;

        var destroyLevel = v?.DestroyLevel ?? 0;
        var stateText = destroyLevel switch { 0 => "nominal", 1 => "disabled", _ => "destroyed" };
        if (s is null)
            return new FeedShip(v!.DisplayName, v.Manufacturer, v.BaseClass, stateText, null, null,
                Array.Empty<FeedShieldFace>(), null, null, null, null, null, null, null, null, null,
                Array.Empty<FeedWarning>(), Array.Empty<string>());

        return new FeedShip(
            v?.DisplayName ?? s.Name,
            string.IsNullOrEmpty(s.Manufacturer) ? v?.Manufacturer : s.Manufacturer,
            s.ClassName,
            s.HullPct is <= 0 ? "destroyed" : stateText,
            Round(s.HullPct),
            Round(s.ShieldPct),
            s.ShieldFaces.Select(f => new FeedShieldFace(f.Face, Math.Round(f.Pct, 1))).ToList(),
            Round(s.HydrogenPct),
            Round(s.QuantumFuelPct),
            Math.Round(s.SpeedMs, 1),
            Round(s.Altitude),
            Math.Round(s.Heading, 1),
            s.IsLanded,
            s.Gear,
            s.MasterMode,
            s.Quantum is { } q ? new FeedQuantum(q.State, Math.Round(q.SpoolPct, 1), q.Destination, Round(q.EtaSeconds), Round(q.RemainingKm)) : null,
            s.Annunciators.Where(a => a.Value is Warning.Minor or Warning.Major)
                .Select(a => new FeedWarning(a.Key, a.Value.ToString().ToLowerInvariant())).ToList(),
            s.Power.Where(x => !x.Value).Select(x => x.Key).ToList());
    }

    private static double? Round(double? v) => v is { } x ? Math.Round(x, 1) : null;
}
