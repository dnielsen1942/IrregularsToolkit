namespace Irregulars.Core.Telemetry.Live;

public enum LiveStatus
{
    /// <summary>Turned off in Settings.</summary>
    Off,
    /// <summary>Nothing listening: game not running, or Game Telemetry not switched on.</summary>
    Waiting,
    /// <summary>Connected; frames start once the game has loaded.</summary>
    Connected,
    /// <summary>Frames arriving.</summary>
    Live,
    /// <summary>Passphrase missing or wrong (Options > Comms, FOIP... > Game Telemetry Passphrase).</summary>
    Unauthorized
}

public enum Warning { Nominal, Off, Minor, Major }

/// <summary>Where you are, from ActorState.location. Hierarchy is outermost first.</summary>
public sealed record LiveLocation(
    IReadOnlyList<string> Hierarchy,      // display names: system, planet, moon, local place
    IReadOnlyList<string> HierarchyIds,   // stable record ids
    string? Jurisdiction,
    bool ArmisticeZone)
{
    public string? System => Hierarchy.Count > 0 ? Hierarchy[0] : null;
    public string? Local => Hierarchy.Count > 0 ? Hierarchy[^1] : null;

    /// <summary>"Hurston › Lorville › Teasa Spaceport" (system left off; it's usually obvious).</summary>
    public string Display => Hierarchy.Count switch
    {
        0 => "Unknown",
        1 => Hierarchy[0],
        _ => string.Join(" › ", Hierarchy.Skip(1))
    };

    public string Full => Hierarchy.Count == 0 ? "Unknown" : string.Join(" › ", Hierarchy);
}

/// <summary>
/// One weapon of the seat you're in, from the weapons frame (only sent while you have weapon controls).
/// In a mining seat these are the mining lasers. Modules and gadgets aren't in the telemetry.
/// </summary>
public sealed record LiveWeapon(string Name, bool Powered, bool Ready, bool InPreset);

public sealed record LiveContract(
    string Id,
    string Title,
    string Giver,
    string? CurrentObjective,
    int ObjectivesCompleted,
    int ObjectivesTotal,
    DateTimeOffset? EndsAt);

/// <summary>Your character, from the actor frame.</summary>
public sealed record PlayerVitals(
    string? Handle,
    double? HealthPct,      // 0..100
    double? OxygenPct,      // 0..100
    double? HungerPct,
    double? ThirstPct,
    double? BodyTempC,
    double? HeartRate,
    int Intoxication,       // 0 sober .. 3 overdosed
    string Locomotion,      // OnFoot / Eva / Seated / ""
    string CrewRole,        // Pilot / Gunner / Crew / ""
    string? OperatorMode,   // Flight / Combat / Turret / Missile / Scanning / Mining / Quantum / Refuel / Salvage / Inactive
    string? SeatName,
    long Balance,
    int CrimeStat,
    LiveLocation? Location,
    LiveContract? TrackedContract,
    bool? BreathableAir,
    double? ExternalTempC);

public sealed record QuantumStatus(
    string State,           // Off / Idle / Aligning / Traveling / Cooldown
    double SpoolPct,
    double CalibrationPct,
    string? Destination,
    double? EtaSeconds,
    double? RemainingKm);

/// <summary>The ship you're seated at the controls of, from the vehicle frame.</summary>
public sealed record ShipStatus(
    string Name,
    string ClassName,
    string Manufacturer,
    double? HullPct,        // 0..100, overall health over all items (5.0)
    double? ShieldPct,      // 0..100
    IReadOnlyList<(string Face, double Pct)> ShieldFaces,
    double? HydrogenPct,
    double? QuantumFuelPct,
    double SpeedMs,
    double? Altitude,
    double RadarAltitude,
    double Heading,
    bool IsLanded,
    string? Gear,
    string? MasterMode,     // Nav / Scm / Stealth
    bool Spooled,
    QuantumStatus? Quantum,
    IReadOnlyDictionary<string, Warning> Annunciators,
    IReadOnlyDictionary<string, bool> Power)
{
    public bool HasMajorWarning => Annunciators.Values.Any(w => w == Warning.Major);
}

public sealed record GameInfo(string State, bool MenuOpen, string? ShardId, string? ShardName, double? PingMs);

public sealed record LiveSnapshot(
    LiveStatus Status,
    DateTimeOffset? LastFrame,
    PlayerVitals? Player,
    ShipStatus? Ship,
    GameInfo? Game,
    IReadOnlyList<LiveWeapon>? Weapons = null)
{
    public static readonly LiveSnapshot Empty = new(LiveStatus.Waiting, null, null, null, null);

    public bool IsLive => Status == LiveStatus.Live;
}
