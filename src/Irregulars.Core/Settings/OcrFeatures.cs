namespace Irregulars.Core.Settings;

public sealed record OcrFeature(string Purpose, string Title, string Page);

/// <summary>The screen-reading features and how each one gets triggered.</summary>
public static class OcrFeatures
{
    public static readonly IReadOnlyList<OcrFeature> All = new OcrFeature[]
    {
        new("mining.scan", "Mining scan panel", "Mining"),
        new("mining.signal", "Radar signature", "Mining"),
        new("refinery.jobs", "Refinery work order", "Refinery"),
        new("salvage.scan", "Salvage scan", "Salvage"),
        new("trading.terminal", "Commodity terminal prices", "Trading"),
        new("combat.target", "Combat target", "Combat"),
        new("flight.speed", "Speed", "Flight"),
        new("flight.shield", "Shields", "Flight"),
        new("flight.hull", "Hull", "Flight"),
        new("flight.fuel", "Fuel", "Flight"),
        new("flight.quantum", "Quantum", "Flight")
    };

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
