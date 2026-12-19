namespace Irregulars.Core.Settings;

public sealed class AppSettings
{
    /// <summary>Explicit Game.log path. Null = auto-detect.</summary>
    public string? GameLogPath { get; set; }

    /// <summary>Which game channel to auto-detect (LIVE, PTU, EPTU, TECH-PREVIEW).</summary>
    public string GameChannel { get; set; } = "LIVE";

    /// <summary>Read the existing Game.log at startup to rebuild the current session.</summary>
    public bool ReplayLogOnStart { get; set; } = true;

    /// <summary>Module id -> enabled. Missing = enabled.</summary>
    public Dictionary<string, bool> Modules { get; set; } = new();

    public ThemeSettings Theme { get; set; } = new();

    public List<OcrRegion> OcrRegions { get; set; } = new();

    /// <summary>Optional UEX API bearer token (only needed for authenticated endpoints).</summary>
    public string? UexToken { get; set; }

    /// <summary>Switch to the matching tab when the seat/context changes (e.g. mining seat -> Mining).</summary>
    public bool AutoSwitchContext { get; set; }

    public bool WatchClipboardForLocation { get; set; } = true;

    /// <summary>Ship picked by hand in Hauling/Trading when none is detected.</summary>
    public string? SelectedShip { get; set; }

    /// <summary>Remembered seat role per ship class (e.g. "MISC_Prospector" -> "Mining").</summary>
    public Dictionary<string, string> SeatOverrides { get; set; } = new();

    public bool FetchRsiProfile { get; set; } = true;

    public LiveTelemetrySettings LiveTelemetry { get; set; } = new();

    public MaydaySettings Mayday { get; set; } = new();
    public LiveFeedSettings Feed { get; set; } = new();
    public MiningSettings Mining { get; set; } = new();
    public ExternalDataSettings ExternalData { get; set; } = new();

    /// <summary>Keybind per OCR feature (purpose → gesture, e.g. "mining.scan" → "Ctrl+Alt+M").</summary>
    public Dictionary<string, string> OcrFeatureKeys { get; set; } = new();

    /// <summary>Flight page: show the checklists panel.</summary>
    public bool FlightShowChecklist { get; set; } = true;

    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public string? LastModule { get; set; }

    public bool IsModuleEnabled(string id) => !Modules.TryGetValue(id, out var on) || on;
}

public sealed class ThemeSettings
{
    public string Preset { get; set; } = "Graphite";

    /// <summary>Palette key -> hex colour, applied on top of the preset.</summary>
    public Dictionary<string, string> Overrides { get; set; } = new();

    public string UiFont { get; set; } = "Bahnschrift";
    public string MonoFont { get; set; } = "Cascadia Mono, Consolas";
    public double FontSize { get; set; } = 13;
    public double CornerRadius { get; set; } = 2;
}

public sealed class OcrRegion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "New region";

    /// <summary>What reads this region, e.g. "mining.scan", "salvage.scan", "trading.terminal", "flight.speed".</summary>
    public string Purpose { get; set; } = "mining.scan";

    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>Upscale factor before OCR. HUD text is small; 2-3x helps a lot.</summary>
    public double Scale { get; set; } = 2.5;

    /// <summary>Invert colours (light-on-dark HUD text reads better as dark-on-light).</summary>
    public bool Invert { get; set; } = true;

    /// <summary>0 = off, otherwise 1-255 binarization threshold applied after greyscale.</summary>
    public int Threshold { get; set; }

    /// <summary>0 = only on hotkey/button, otherwise auto-read every N ms.</summary>
    public int IntervalMs { get; set; }

    /// <summary>Global hotkey, e.g. "Ctrl+Alt+M". Empty = none.</summary>
    public string Hotkey { get; set; } = "";

    public bool Enabled { get; set; } = true;
}

/// <summary>The game's own local telemetry service (gRPC on 127.0.0.1).</summary>
public sealed class LiveTelemetrySettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>0 = use the port Game.log announces (default 2942).</summary>
    public int Port { get; set; }

    /// <summary>5.0 "Game Telemetry Passphrase" from the game's options, if you set one.</summary>
    public string Passphrase { get; set; } = "";
}
public sealed class MaydaySettings
{
    /// <summary>Watch the rules and offer a MAYDAY prompt when one trips. Sending always needs your OK.</summary>
    public bool AutoPrompt { get; set; } = true;

    /// <summary>Discord webhook for the org's MAYDAY channel (Server Settings > Integrations > Webhooks).</summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>everyone / role / none, same choices as the SCORG bot.</summary>
    public string PingMode { get; set; } = "everyone";
    public string PingRoleId { get; set; } = "";

    /// <summary>Also copy a ready /mayday command for the SCORG bot so you can fire a SCORG beacon too.</summary>
    public bool CopyScorgCommand { get; set; } = true;

    /// <summary>Minutes between sent MAYDAYs (SCORG uses 10).</summary>
    public int CooldownMinutes { get; set; } = 10;

    /// <summary>After you dismiss a prompt, don't prompt again for this long.</summary>
    public int SnoozeMinutes { get; set; } = 3;

    public bool PromptSound { get; set; } = true;

    public List<MaydayRule> Rules { get; set; } = MaydayRule.Defaults();
}

public enum MaydayMetric
{
    PlayerHealth,     // % (telemetry)
    PlayerDowned,     // event (telemetry)
    Oxygen,           // % (telemetry)
    ShipHull,         // % (telemetry, 5.0)
    ShieldsAverage,   // % (telemetry, 5.0)
    ShieldFaceLowest, // % (telemetry, 5.0)
    HydrogenFuel,     // % (telemetry), only while not landed
    QuantumFuel,      // % (telemetry)
    ShipDisabled,     // event (Game.log soft death of your ship)
    CrimeStat         // level (telemetry, 5.0)
}

public sealed class MaydayRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool Enabled { get; set; } = true;
    public MaydayMetric Metric { get; set; }

    /// <summary>Trips when the value is at or below this (at or above for CrimeStat). Ignored for events.</summary>
    public double Threshold { get; set; }

    /// <summary>The condition has to hold this long, to skip momentary dips.</summary>
    public double SustainSeconds { get; set; } = 2;

    /// <summary>SCORG beacon type: combat, stranded, medical, cargo, general.</summary>
    public string BeaconType { get; set; } = "general";

    public static bool IsEvent(MaydayMetric m) => m is MaydayMetric.PlayerDowned or MaydayMetric.ShipDisabled;
    public static bool IsAbove(MaydayMetric m) => m is MaydayMetric.CrimeStat;

    public static List<MaydayRule> Defaults() => new()
    {
        new() { Metric = MaydayMetric.PlayerDowned, BeaconType = "medical" },
        new() { Metric = MaydayMetric.PlayerHealth, Threshold = 25, BeaconType = "medical" },
        new() { Metric = MaydayMetric.ShipHull, Threshold = 30, BeaconType = "combat" },
        new() { Metric = MaydayMetric.ShipDisabled, BeaconType = "combat" },
        new() { Metric = MaydayMetric.ShieldFaceLowest, Threshold = 5, BeaconType = "combat", Enabled = false },
        new() { Metric = MaydayMetric.HydrogenFuel, Threshold = 8, SustainSeconds = 5, BeaconType = "stranded" },
        new() { Metric = MaydayMetric.QuantumFuel, Threshold = 3, SustainSeconds = 5, BeaconType = "stranded", Enabled = false },
        new() { Metric = MaydayMetric.Oxygen, Threshold = 20, BeaconType = "medical" }
    };
}
/// <summary>Companion feed for a browser or tablet on the home network. Off by default.</summary>
public sealed class LiveFeedSettings
{
    public bool Enabled { get; set; }
    public int Port { get; set; } = 29450;
    /// <summary>Access code devices must present. Generated on first run; can be regenerated.</summary>
    public string AccessCode { get; set; } = "";
}
/// <summary>Mining loadouts for the planner and break calculator.</summary>
public sealed class ExternalDataSettings
{
    /// <summary>Fetch fresh prices, ships and equipment every time the app starts (saved copies are used offline).</summary>
    public bool RefreshOnLaunch { get; set; } = true;
}

public sealed class MiningSettings
{
    public List<Irregulars.Core.Mining.MiningLoadout> Loadouts { get; set; } = new();
    public string? ActiveLoadoutId { get; set; }
}