namespace Irregulars.Core.Settings;

/// <summary>A screen-reading feature: what it's for, where it shows up, and what to draw the box around.</summary>
/// <param name="AutoMs">Default auto-read interval for a new region (0 = read on a button or key only).</param>
public sealed record OcrFeature(string Purpose, string Title, string Page, string Hint = "the text to read", int AutoMs = 0);

/// <summary>The screen-reading features and how each one gets triggered.</summary>
public static class OcrFeatures
{
    public static readonly IReadOnlyList<OcrFeature> All = new OcrFeature[]
    {
        new("mining.scan", "Mining scan panel", "Mining", "the rock scan panel: mass, resistance, instability and the composition list"),
        new("mining.signal", "Radar signature", "Mining", "the signature number shown when you ping (RS value)"),
        new("refinery.jobs", "Refinery work order", "Refinery", "the refinery terminal's work order: ores, method, time and cost"),
        new("salvage.scan", "Salvage scan", "Salvage", "the salvage scan panel of your target"),
        new("trading.terminal", "Commodity terminal prices", "Trading", "the commodity list on the trade terminal (names and prices)"),
        new("combat.target", "Combat target", "Combat", "the target info box (name, distance, shields)"),
        new("flight.speed", "Speed", "Flight", "the speed number on your HUD (m/s)", 1000),
        new("flight.shield", "Shields", "Flight", "the shield percentage on your HUD", 1000),
        new("flight.hull", "Hull", "Flight", "the hull percentage on your HUD", 1000),
        new("flight.fuel", "Fuel", "Flight", "the hydrogen fuel percentage on your HUD", 2000),
        new("flight.quantum", "Quantum", "Flight", "the quantum fuel percentage on your HUD", 2000)
    };

    public static OcrFeature? Find(string purpose) => All.FirstOrDefault(f => f.Purpose == purpose);

    /// <summary>True when an enabled region with a real screen area exists for this purpose.</summary>
    public static bool IsSetUp(string purpose, IEnumerable<OcrRegion> regions) =>
        regions.Any(r => r.Enabled && r.Purpose == purpose && r.Width > 0 && r.Height > 0);
    public static IReadOnlyList<string> Purposes { get; } = All.Select(f => f.Purpose).ToList();

    /// <summary>
    /// How this feature is already triggered without a feature keybind, or null if it isn't: an enabled
    /// region of that purpose with its own hotkey, or one that reads automatically on a timer.
    /// </summary>
    public static string? ExistingTrigger(string purpose, IEnumerable<OcrRegion> regions)
    {
        var mine = regions.Where(r => r.Enabled && r.Purpose == purpose).ToList();
        var withKey = mine.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Hotkey));
        if (withKey is not null) return $"Region \"{withKey.Name}\" has its own hotkey {withKey.Hotkey}";
        var timed = mine.FirstOrDefault(r => r.IntervalMs > 0);
        if (timed is not null) return $"Region \"{timed.Name}\" reads automatically every {timed.IntervalMs:N0} ms";
        return null;
    }

    /// <summary>Normalises "alt + ctrl + m" to "Ctrl+Alt+M" so duplicates can be spotted.</summary>
    public static string NormalizeGesture(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return "";
        var parts = gesture.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var mods = new List<string>();
        string? key = null;
        foreach (var p in parts)
            switch (p.ToLowerInvariant())
            {
                case "ctrl" or "control": mods.Add("Ctrl"); break;
                case "alt": mods.Add("Alt"); break;
                case "shift": mods.Add("Shift"); break;
                case "win": mods.Add("Win"); break;
                default: key = p.Length == 1 ? p.ToUpperInvariant() : char.ToUpperInvariant(p[0]) + p[1..]; break;
            }
        var order = new[] { "Ctrl", "Alt", "Shift", "Win" };
        return string.Join("+", order.Where(mods.Contains).Append(key ?? "").Where(s => s.Length > 0));
    }
}
