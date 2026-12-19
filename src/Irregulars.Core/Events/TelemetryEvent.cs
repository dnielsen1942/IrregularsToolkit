namespace Irregulars.Core.Events;

public enum EventCategory
{
    System,
    Session,
    Location,
    Vehicle,
    Combat,
    Mission,
    Economy,
    Mining,
    Salvage,
    Ocr,
    Other
}

/// <summary>
/// One normalized piece of telemetry, regardless of where it came from
/// (Game.log, OCR, clipboard, manual entry). Everything in the app listens for these.
/// </summary>
public sealed record TelemetryEvent(
    string Type,
    EventCategory Category,
    DateTimeOffset Timestamp,
    IReadOnlyDictionary<string, string> Fields,
    string Source)
{
    public string Summary { get; init; } = "";
    public string? Raw { get; init; }

    /// <summary>True when the event came from catching up on an existing log at startup.</summary>
    public bool IsReplay { get; init; }

    public string Get(string key, string fallback = "") =>
        Fields.TryGetValue(key, out var v) && v is not null ? v : fallback;

    public static TelemetryEvent Create(string type, EventCategory category, string source,
        IDictionary<string, string>? fields = null, string summary = "") =>
        new(type, category, DateTimeOffset.Now,
            new Dictionary<string, string>(fields ?? new Dictionary<string, string>()), source)
        { Summary = summary };
}

/// <summary>Well-known event type names. Log rules may emit others too.</summary>
public static class EventTypes
{
    public const string CharacterLogin = "CharacterLogin";
    public const string ServerJoined = "ServerJoined";
    public const string GameQuit = "GameQuit";
    public const string LogReset = "LogReset";
    public const string LocationChanged = "LocationChanged";
    public const string CoordinatesCaptured = "CoordinatesCaptured";
    public const string VehicleEntered = "VehicleEntered";
    public const string VehicleExited = "VehicleExited";
    public const string VehicleDamaged = "VehicleDamaged";
    public const string VehicleActive = "VehicleActive";
    public const string VehicleSpawned = "VehicleSpawned";
    public const string QuantumTargetSelected = "QuantumTargetSelected";
    public const string QuantumArrived = "QuantumArrived";
    public const string ActorDeath = "ActorDeath";
    public const string PlayerDied = "PlayerDied";
    public const string PlayerDowned = "PlayerDowned";
    public const string PlayerRespawned = "PlayerRespawned";
    public const string SeatEntered = "SeatEntered";
    public const string SeatLeft = "SeatLeft";
    public const string TelemetryServiceReady = "TelemetryServiceReady";
    public const string MaydaySent = "MaydaySent";
    public const string RefineryJobStarted = "RefineryJobStarted";
    public const string RefineryJobReady = "RefineryJobReady";
    public const string ContractAccepted = "ContractAccepted";
    public const string ContractCompleted = "ContractCompleted";
    public const string ContractFailed = "ContractFailed";
    public const string ContractAbandoned = "ContractAbandoned";
    public const string ObjectiveAdded = "ObjectiveAdded";
    public const string ObjectiveCompleted = "ObjectiveCompleted";
    /// <summary>The game placed a marker for a contract objective (pick-up/drop-off). Not journaled.</summary>
    public const string ObjectiveMarker = "ObjectiveMarker";
    public const string Notification = "Notification";
    public const string ShopPurchase = "ShopPurchase";
    public const string CommodityTrade = "CommodityTrade";
    public const string OcrRead = "OcrRead";
    public const string SeatChanged = "SeatChanged";
}
