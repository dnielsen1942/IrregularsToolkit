using System.Globalization;
using Irregulars.Core.Events;
using Irregulars.Core.Settings;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.State;

public enum SeatRole
{
    None,
    Pilot,
    Copilot,
    Turret,
    Mining,
    Salvage,
    Tractor,
    Engineering,
    Passenger
}

public sealed class VehicleState
{
    public required string ClassName { get; init; }
    public string BaseClass => Names.StripEntityId(ClassName);
    public string DisplayName => Names.ShipDisplayName(ClassName);
    public string? Manufacturer => Names.ManufacturerOf(ClassName);
    public string? EntityId { get; init; }
    public DateTimeOffset Since { get; init; }

    /// <summary>0 = intact, 1 = soft death (disabled), 2 = destroyed.</summary>
    public int DestroyLevel { get; set; }
}

public sealed record CombatRecord(
    DateTimeOffset Time,
    string Kind,          // "Death" or "Vehicle"
    string Victim,
    string Attacker,
    string Weapon,
    string DamageType,
    string Zone,
    bool PlayerIsVictim,
    bool PlayerIsAttacker);

public enum StateArea { Session, Location, Vehicle, Combat }

/// <summary>
/// The live picture of what the player is doing, rebuilt from telemetry events.
/// Thread-safe for reads of simple properties; subscribe to <see cref="Changed"/> for updates.
/// </summary>
public sealed class GameState
{
    private readonly SettingsStore _settings;
    private readonly LocationNames _locations;
    private readonly object _gate = new();
    private readonly List<CombatRecord> _combat = new();
    private readonly List<(DateTimeOffset Time, string Code)> _locations_history = new();

    public GameState(EventBus bus, SettingsStore settings, LocationNames locations)
    {
        _settings = settings;
        _locations = locations;
        bus.Subscribe(Apply);
    }

    public event Action<StateArea>? Changed;

    public string? Handle { get; private set; }
    public string? Shard { get; private set; }
    public DateTimeOffset? SessionStart { get; private set; }
    /// <summary>When the game was closed; null while a session is running.</summary>
    public DateTimeOffset? SessionEnd { get; private set; }
    public bool GameRunning { get; private set; }

    /// <summary>Quantum destination currently selected in the ship's nav, if any.</summary>
    public string? QuantumTarget { get; private set; }
    public DateTimeOffset? LastQuantumArrival { get; private set; }

    public string? LocationCode { get; private set; }
    public string LocationDisplay => LiveLocation is { Hierarchy.Count: > 0 } l ? l.Display
        : LocationCode is null ? "Unknown" : _locations.Display(LocationCode);

    // ---- From the game's live telemetry (5.0). These win over Game.log while telemetry is live. ----
    public bool LiveActive { get; private set; }
    public LiveLocation? LiveLocation { get; private set; }
    public int CrimeStat { get; private set; }
    public long? Balance { get; private set; }
    public string? ActivityMode { get; private set; }
    public LiveContract? TrackedContract { get; private set; }
    public DateTimeOffset? LocationTime { get; private set; }
    public (double X, double Y, double Z)? Coordinates { get; private set; }
    public DateTimeOffset? CoordinatesTime { get; private set; }

    public VehicleState? Vehicle { get; private set; }
    public SeatRole Seat { get; private set; }

    public int Kills { get; private set; }
    public int Deaths { get; private set; }
    public int VehicleKills { get; private set; }

    public IReadOnlyList<CombatRecord> CombatLog
    {
        get { lock (_gate) return _combat.ToList(); }
    }

    public CombatRecord? LastDeath { get; private set; }

    /// <summary>Recent locations, oldest first, as (time, readable name).</summary>
    public IReadOnlyList<(DateTimeOffset Time, string Name)> LocationHistory
    {
        get { lock (_gate) return _locations_history.Select(h => (h.Time, _locations.Display(h.Code))).ToList(); }
    }

    /// <summary>Manually set the seat role (the log can't tell turret from pilot etc.).</summary>
    public void SetSeat(SeatRole seat, bool remember)
    {
        Seat = seat;
        if (remember && Vehicle is not null)
        {
            _settings.Current.SeatOverrides[Vehicle.BaseClass] = seat.ToString();
            _settings.Update("seat");
        }
        Changed?.Invoke(StateArea.Vehicle);
    }

    /// <summary>
    /// Applies a live telemetry snapshot. Location, ship, seat, handle and shard come from here
    /// whenever the game provides them; Game.log fills in only what telemetry doesn't cover.
    /// </summary>
    public void ApplyLive(LiveSnapshot s)
    {
        var wasLive = LiveActive;
        LiveActive = s.IsLive && s.Player is not null;
        var session = wasLive != LiveActive;
        var location = false;
        var vehicle = false;

        if (!LiveActive)
        {
            if (session) Changed?.Invoke(StateArea.Session);
            return;
        }

        var p = s.Player!;
        if (p.Handle is { } h && h != Handle) { Handle = h; session = true; }
        if (s.Game is { } g && (g.ShardName ?? g.ShardId) is { } shard && shard != Shard) { Shard = shard; session = true; }
        if (!GameRunning) { GameRunning = true; SessionStart ??= DateTimeOffset.Now; SessionEnd = null; session = true; }
        if (p.CrimeStat != CrimeStat) { CrimeStat = p.CrimeStat; session = true; }
        if (p.Balance != Balance) { Balance = p.Balance; session = true; }
        if (!Equals(p.TrackedContract, TrackedContract)) { TrackedContract = p.TrackedContract; session = true; }

        if (p.Location is { Hierarchy.Count: > 0 } loc && loc.Full != LiveLocation?.Full)
        {
            LiveLocation = loc;
            LocationTime = DateTimeOffset.Now;
            lock (_gate)
            {
                _locations_history.Add((DateTimeOffset.Now, loc.Display));
                if (_locations_history.Count > 50) _locations_history.RemoveAt(0);
            }
            location = true;
        }
        else if (p.Location is not null && loc_JurisdictionChanged(p.Location)) location = true;

        var qt = s.Ship?.Quantum is { State: "Aligning" or "Traveling", Destination: { } d } ? d : null;
        if (qt != QuantumTarget) { QuantumTarget = qt; location = true; }

        if (p.OperatorMode != ActivityMode) { ActivityMode = p.OperatorMode; vehicle = true; }

        if (s.Ship is { } ship)
        {
            var cls = ship.ClassName.Length > 0 ? ship.ClassName : ship.Name;
            if (Vehicle is null || Vehicle.ClassName != cls)
            {
                Vehicle = new VehicleState { ClassName = cls, Since = DateTimeOffset.Now };
                vehicle = true;
            }
            if (ship.HullPct is { } hull)
            {
                var level = hull <= 0 ? 2 : Vehicle.DestroyLevel >= 1 && hull < 100 ? Vehicle.DestroyLevel : 0;
                if (level != Vehicle.DestroyLevel) { Vehicle.DestroyLevel = level; vehicle = true; }
            }
        }
        else if (p.Locomotion != "Seated" && Vehicle is not null)
        {
            Vehicle = null;
            vehicle = true;
        }

        var seat = SeatFromLive(p, s.Ship is not null);
        if (seat is { } st && st != Seat) { Seat = st; vehicle = true; }

        if (session) Changed?.Invoke(StateArea.Session);
        if (location) Changed?.Invoke(StateArea.Location);
        if (vehicle) Changed?.Invoke(StateArea.Vehicle);
    }

    private bool loc_JurisdictionChanged(LiveLocation l)
    {
        if (LiveLocation is null || (LiveLocation.Jurisdiction == l.Jurisdiction && LiveLocation.ArmisticeZone == l.ArmisticeZone)) return false;
        LiveLocation = l;
        return true;
    }

    private SeatRole? SeatFromLive(PlayerVitals p, bool atControls)
    {
        if (p.Locomotion != "Seated") return SeatRole.None;
        return p.OperatorMode switch
        {
            "Mining" => SeatRole.Mining,
            "Salvage" => SeatRole.Salvage,
            "Turret" => SeatRole.Turret,
            _ => p.CrewRole switch
            {
                "Pilot" => SeatRole.Pilot,
                "Gunner" => SeatRole.Turret,
                // Crew/passenger seats: keep a seat the player picked by hand for this ship.
                _ => Vehicle is not null && _settings.Current.SeatOverrides.TryGetValue(Vehicle.BaseClass, out var o) &&
                     Enum.TryParse<SeatRole>(o, out var r) ? r : atControls ? SeatRole.Copilot : SeatRole.Passenger
            }
        };
    }

    public void Apply(TelemetryEvent e)
    {
        switch (e.Type)
        {
            case EventTypes.CharacterLogin:
                Handle = e.Get("handle", Handle ?? "");
                if (!GameRunning || SessionStart is null) SessionStart = e.Timestamp;
                SessionEnd = null;
                GameRunning = true;
                Changed?.Invoke(StateArea.Session);
                break;

            case EventTypes.ServerJoined:
                Shard = e.Get("shard", Shard ?? "");
                GameRunning = true;
                Changed?.Invoke(StateArea.Session);
                break;

            case EventTypes.LogReset:
                ResetSession();
                break;

            case EventTypes.GameQuit:
                GameRunning = false;
                SessionEnd = e.Timestamp;
                Vehicle = null;
                Seat = SeatRole.None;
                QuantumTarget = null;
                Changed?.Invoke(StateArea.Session);
                Changed?.Invoke(StateArea.Vehicle);
                break;

            case EventTypes.LocationChanged when LiveActive && LiveLocation is not null:
                break;

            case EventTypes.LocationChanged:
                var loc = e.Get("location");
                // Telemetry is down (that case is above), so a newer log location beats the last live one.
                // Live location takes over again when telemetry reconnects.
                var dropLive = loc.Length > 0 && LiveLocation is not null;
                if (dropLive)
                {
                    LiveLocation = null;
                    LocationTime = e.Timestamp;
                }
                if (loc.Length > 0 && !string.Equals(loc, LocationCode, StringComparison.OrdinalIgnoreCase))
                {
                    LocationCode = loc;
                    LocationTime = e.Timestamp;
                    lock (_gate)
                    {
                        _locations_history.Add((e.Timestamp, loc));
                        if (_locations_history.Count > 50) _locations_history.RemoveAt(0);
                    }
                    Changed?.Invoke(StateArea.Location);
                }
                else if (dropLive) Changed?.Invoke(StateArea.Location);
                break;

            case EventTypes.CoordinatesCaptured:
                if (double.TryParse(e.Get("x"), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                    double.TryParse(e.Get("y"), NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                    double.TryParse(e.Get("z"), NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                {
                    Coordinates = (x, y, z);
                    CoordinatesTime = e.Timestamp;
                    Changed?.Invoke(StateArea.Location);
                }
                break;

            case EventTypes.VehicleEntered or EventTypes.VehicleActive or EventTypes.VehicleExited when LiveActive:
                break;

            case EventTypes.VehicleEntered:
                EnterVehicle(e);
                break;

            case EventTypes.VehicleActive:
                // Navigation lines name the ship we're flying; only act when it's a new one.
                if (Vehicle is null || Vehicle.EntityId != e.Get("vehicleId"))
                    EnterVehicle(e);
                break;

            case EventTypes.QuantumTargetSelected or EventTypes.QuantumArrived when LiveActive:
                break;

            case EventTypes.QuantumTargetSelected:
                QuantumTarget = Names.Clean(e.Get("target"));
                Changed?.Invoke(StateArea.Location);
                break;

            case EventTypes.QuantumArrived:
                LastQuantumArrival = e.Timestamp;
                QuantumTarget = null;
                Changed?.Invoke(StateArea.Location);
                break;

            case EventTypes.PlayerDied:
                OnPlayerDied(e);
                break;

            case EventTypes.VehicleExited:
                var leaving = Names.StripEntityId(e.Get("vehicle"));
                if (Vehicle is not null && (leaving.Length == 0 || leaving == Vehicle.BaseClass))
                {
                    Vehicle = null;
                    Seat = SeatRole.None;
                    Changed?.Invoke(StateArea.Vehicle);
                }
                break;

            case EventTypes.VehicleDamaged:
                OnVehicleDamaged(e);
                break;

            case EventTypes.ActorDeath:
                OnActorDeath(e);
                break;
        }
    }

    private void ResetSession()
    {
        Shard = null;
        Vehicle = null;
        Seat = SeatRole.None;
        SessionStart = null;
        SessionEnd = null;
        QuantumTarget = null;
        Kills = Deaths = VehicleKills = 0;
        LastDeath = null;
        lock (_gate) _combat.Clear();
        Changed?.Invoke(StateArea.Session);
        Changed?.Invoke(StateArea.Vehicle);
        Changed?.Invoke(StateArea.Combat);
    }

    private void EnterVehicle(TelemetryEvent e)
    {
        var cls = e.Get("vehicle");
        if (cls.Length == 0) return;
        var v = new VehicleState { ClassName = cls, EntityId = e.Get("vehicleId"), Since = e.Timestamp };
        Vehicle = v;
        Seat = _settings.Current.SeatOverrides.TryGetValue(v.BaseClass, out var s) &&
               Enum.TryParse<SeatRole>(s, out var role)
            ? role
            : SeatRole.Pilot; // a control token means we hold the controls
        Changed?.Invoke(StateArea.Vehicle);
    }

    /// <summary>
    /// Whether a ship named in an event is the one you're in. When both entity IDs are known they
    /// decide (another ship of the same model isn't yours); otherwise the model name is compared.
    /// </summary>
    public bool IsActiveVehicle(string? vehicleClass, string? vehicleId)
    {
        if (Vehicle is not { } v || string.IsNullOrEmpty(vehicleClass)) return false;
        if (!string.IsNullOrEmpty(v.EntityId) && !string.IsNullOrEmpty(vehicleId)) return v.EntityId == vehicleId;
        return Names.StripEntityId(vehicleClass) == v.BaseClass;
    }

    private void OnVehicleDamaged(TelemetryEvent e)
    {
        var cls = e.Get("vehicle");
        int.TryParse(e.Get("to"), out var level);
        var mine = IsActiveVehicle(cls, e.Get("vehicleId"));
        if (mine)
        {
            Vehicle!.DestroyLevel = level;
            Changed?.Invoke(StateArea.Vehicle);
        }

        var attacker = e.Get("cause");
        var playerAttacked = Handle is not null && attacker.Equals(Handle, StringComparison.OrdinalIgnoreCase);
        if (playerAttacked && level >= 2) VehicleKills++;

        AddCombat(new CombatRecord(e.Timestamp, "Vehicle", Names.ShipDisplayName(cls), attacker,
            "", e.Get("damageType"), e.Get("zone"), mine, playerAttacked));
    }

    private void OnActorDeath(TelemetryEvent e)
    {
        var victim = e.Get("victim");
        var killer = e.Get("killer");
        var isVictim = Handle is not null && victim.Equals(Handle, StringComparison.OrdinalIgnoreCase);
        var isKiller = Handle is not null && killer.Equals(Handle, StringComparison.OrdinalIgnoreCase);

        var rec = new CombatRecord(e.Timestamp, "Death", victim, killer, e.Get("weapon"),
            e.Get("damageType"), e.Get("zone"), isVictim, isKiller);

        if (isVictim)
        {
            Deaths++;
            LastDeath = rec;
        }
        else if (isKiller) Kills++;

        AddCombat(rec);
    }

    private DateTimeOffset _lastDeathBurst;

    private void OnPlayerDied(TelemetryEvent e)
    {
        // A single death writes dozens of item-recovery lines in the same second or two.
        if ((e.Timestamp - _lastDeathBurst).Duration() < TimeSpan.FromSeconds(30))
        {
            _lastDeathBurst = e.Timestamp;
            return;
        }
        _lastDeathBurst = e.Timestamp;

        var rec = new CombatRecord(e.Timestamp, "Death", Handle ?? "You", "Unknown", "", "", LocationCode ?? "", true, false);
        Deaths++;
        LastDeath = rec;
        Vehicle = null;
        Seat = SeatRole.None;
        Changed?.Invoke(StateArea.Vehicle);
        AddCombat(rec);
    }

    private void AddCombat(CombatRecord rec)
    {
        lock (_gate)
        {
            _combat.Add(rec);
            if (_combat.Count > 500) _combat.RemoveRange(0, _combat.Count - 500);
        }
        Changed?.Invoke(StateArea.Combat);
    }
}
