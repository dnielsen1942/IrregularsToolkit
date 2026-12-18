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
