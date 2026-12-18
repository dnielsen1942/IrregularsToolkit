using System.Globalization;
using System.Text.Json;
using Irregulars.Core.External;
using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.Mining;

/// <summary>Stat names as the game data uses them (percent changes, e.g. -30 = 30% lower).</summary>
public static class MiningStat
{
    public const string Resistance = "resistance";
    public const string Instability = "laser_instability";
    public const string ChargeWindow = "optimal_charge_window_size";
    public const string ChargeRate = "optimal_charge_rate";
    public const string AllChargeRates = "all_charge_rates";
    public const string Inert = "inert_materials";
    public const string Overcharge = "overcharge_rate";
    public const string Shatter = "shatter_damage";
    public const string Cluster = "cluster_factor";

    /// <summary>Display order and labels for the stats a loadout summary shows.</summary>
    public static readonly (string Key, string Label)[] Shown =
    {
        (Resistance, "Resistance"), (Instability, "Instability"), (ChargeWindow, "Optimal window"),
        (ChargeRate, "Optimal charge rate"), (AllChargeRates, "All charge rates"), (Inert, "Inert materials"),
        (Overcharge, "Overcharge rate"), (Shatter, "Shatter damage"), (Cluster, "Cluster")
    };
}

public sealed record LaserHead(
    string Name,
    int Size,
    double MinPower,
    double MaxPower,
    int ModuleSlots,
    double OptimalRange,
    double MaxRange,
    double? ExtractionPower,
    IReadOnlyDictionary<string, double> Modifiers,
    double? DescribedMaxPower = null)
{
    public string Short => Name.Replace(" Mining Laser", "");
}

public sealed record MiningModule(
    string Name,
    bool Active,
    int? Uses,
    double? DurationSeconds,
    // Laser power change as a fraction: 0.35 = +35%, -0.15 = -15%.
    double PowerModifier,
    IReadOnlyDictionary<string, double> Modifiers)
{
    public string Short => Name.Replace(" Module", "");
}

public sealed record MiningGadget(string Name, IReadOnlyDictionary<string, double> Modifiers);

/// <summary>A mining ship's laser hardpoints, for the loadout planner.</summary>
public sealed class MiningShip
{
    public string Name { get; set; } = "";
    public int Lasers { get; set; } = 1;
    public int LaserSize { get; set; } = 1;
    public string? DefaultHead { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Correction for one item when the wiki data is missing or wrong.</summary>
public sealed class EquipmentOverride
{
    public double? MinPower { get; set; }
    public double? MaxPower { get; set; }
    public int? ModuleSlots { get; set; }
    public double? PowerModifier { get; set; }
    public Dictionary<string, double>? Modifiers { get; set; }
}

/// <summary>data/mining_equipment.json: settings for the loadout planner and break calculator.</summary>
public sealed class MiningEquipmentFile
{
    /// <summary>Required power = mass × this ÷ (1 − effective resistance). Community-fitted value 0.2.</summary>
    public double MassCoefficient { get; set; } = 0.2;

    /// <summary>"gameData" (laser power from the game files) or "description" (the in-game item text).</summary>
    public string PowerSource { get; set; } = "gameData";

    public List<MiningShip> Ships { get; set; } = new();
    public List<string> Exclude { get; set; } = new();
    public Dictionary<string, EquipmentOverride> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Mining laser heads, modules and gadgets. Stats come live from the Star Citizen Wiki API (built from
/// the game files, refreshed daily, cached for offline use), with corrections from mining_equipment.json.
/// </summary>
public sealed class MiningEquipmentCatalog
{
    public const string File = "mining_equipment.json";
    private const string LasersUrl = "https://api.star-citizen.wiki/api/v2/items?filter[type]=WeaponMining&page[size]=200";
    private const string ModifiersUrl = "https://api.star-citizen.wiki/api/v2/items?filter[category]=mining-modifiers&page[size]=200";

    private readonly HttpCache? _cache;
    private readonly DataFiles? _data;
    private string? _lasersJson;
    private string? _modifiersJson;

    public MiningEquipmentCatalog(HttpCache cache, DataFiles data)
    {
        _cache = cache;
        _data = data;
        Settings = data.Load<MiningEquipmentFile>(File);
        data.Changed += f =>
        {
            if (!f.Equals(File, StringComparison.OrdinalIgnoreCase)) return;
            Settings = data.Load<MiningEquipmentFile>(File);
            Rebuild();
        };
    }

    /// <summary>For tests: build from JSON already in hand.</summary>
    internal MiningEquipmentCatalog(MiningEquipmentFile settings, string lasersJson, string modifiersJson)
    {
        Settings = settings;
        _lasersJson = lasersJson;
        _modifiersJson = modifiersJson;
        Rebuild();
    }

    public MiningEquipmentFile Settings { get; private set; }
    public IReadOnlyList<LaserHead> Heads { get; private set; } = Array.Empty<LaserHead>();
    public IReadOnlyList<MiningModule> Modules { get; private set; } = Array.Empty<MiningModule>();
    public IReadOnlyList<MiningGadget> Gadgets { get; private set; } = Array.Empty<MiningGadget>();
    public string? GameVersion { get; private set; }
    public DateTimeOffset? FetchedAt { get; private set; }
    public bool Stale { get; private set; }
    public string? Error { get; private set; }
    public bool Loaded => Heads.Count > 0;
    public event Action? Updated;

    public LaserHead? Head(string? name) => Heads.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public MiningModule? Module(string? name) => Modules.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public MiningGadget? Gadget(string? name) => Gadgets.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public async Task LoadAsync(bool force = false)
    {
        if (_cache is null) return;
        try
        {
            var age = force ? TimeSpan.Zero : TimeSpan.FromDays(1);
            var lasers = await _cache.GetAsync(LasersUrl, age).ConfigureAwait(false);
            var mods = await _cache.GetAsync(ModifiersUrl, age).ConfigureAwait(false);
            _lasersJson = lasers.Json;
            _modifiersJson = mods.Json;
            FetchedAt = lasers.FetchedAt;
            Stale = lasers.Stale || mods.Stale;
            Error = null;
        }
        catch (Exception ex)
        {
            Error = "Couldn't load mining equipment from the Star Citizen Wiki: " + ex.Message;
            Log.Warn(Error);
        }
        Rebuild();
    }

    private void Rebuild()
    {
        try
        {
            if (_lasersJson is not null) Heads = ParseHeads(_lasersJson);
            if (_modifiersJson is not null) (Modules, Gadgets) = ParseModifiers(_modifiersJson);
        }
        catch (Exception ex)
        {
            Error = "Mining equipment data didn't parse (the wiki format may have changed): " + ex.Message;
            Log.Warn(Error);
        }
        Updated?.Invoke();
    }

    // ---------- parsing (wiki API v2 item lists) ----------

    private List<LaserHead> ParseHeads(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var byName = new Dictionary<string, (LaserHead Head, int Score)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items(doc))
        {
            var name = Str(item, "name");
            if (!Usable(name) || !item.TryGetProperty("mining_laser", out var ml) || ml.ValueKind != JsonValueKind.Object) continue;
            var size = Int(item, "size") ?? 0;
            if (size < 1) continue; // size 0 are hand-held multi-tool heads, not ship lasers

            GameVersion ??= Str(item, "version");
            var mods = ModifierMap(ml);
            var described = DescribedPower(item);
            var gameMin = ml.TryGetProperty("laser_power", out var lp) ? Num(lp, "min") : null;
            var gameMax = ml.TryGetProperty("laser_power", out lp) ? Num(lp, "max") : null;
            var useDescription = Settings.PowerSource.Equals("description", StringComparison.OrdinalIgnoreCase) && described.Max is not null;
            var head = new LaserHead(
                name!,
                size,
                (useDescription ? described.Min : gameMin) ?? described.Min ?? 0,
                (useDescription ? described.Max : gameMax) ?? described.Max ?? 0,
                Int(ml, "module_slots") ?? 0,
                Num(ml, "optimal_range") ?? 0,
                Num(ml, "maximum_range") ?? 0,
                Num(ml, "extraction_throughput"),
                mods,
                described.Max);
            head = ApplyOverride(head);
            if (head.MaxPower <= 0) continue;

            // The wiki can list a head more than once (e.g. a ship-fixed variant); keep the most complete.
            var score = mods.Count * 10 + (described.Max is not null ? 5 : 0) + head.ModuleSlots;
            if (!byName.TryGetValue(head.Name, out var have) || score > have.Score) byName[head.Name] = (head, score);
        }
        return byName.Values.Select(v => v.Head).OrderBy(h => h.Size).ThenBy(h => h.Name).ToList();
    }

    private (List<MiningModule>, List<MiningGadget>) ParseModifiers(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var modules = new Dictionary<string, MiningModule>(StringComparer.OrdinalIgnoreCase);
        var gadgets = new Dictionary<string, MiningGadget>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items(doc))
        {
            var name = Str(item, "name");
            if (!Usable(name) || !item.TryGetProperty("mining_modifier", out var mm) || mm.ValueKind != JsonValueKind.Object) continue;
            var map = ModifierMap(mm);
            var kind = Str(item, "type") ?? "";
            var power = Num(mm, "power_modifier") ?? 0;
            if (kind.Equals("Gadget", StringComparison.OrdinalIgnoreCase))
            {
                if (map.Count > 0) gadgets[name!] = new MiningGadget(name!, map);
                continue;
            }
            if (map.Count == 0 && power == 0) continue; // placeholders like "Mining Modules", "ROC Module"
            var active = (Str(mm, "type") ?? "").Contains("Active", StringComparison.OrdinalIgnoreCase);
            var module = new MiningModule(name!, active, Int(mm, "charges"), Num(mm, "duration"), power, map);
            if (Settings.Overrides.TryGetValue(module.Name, out var o))
                module = module with
                {
                    PowerModifier = o.PowerModifier ?? module.PowerModifier,
                    Modifiers = Merge(module.Modifiers, o.Modifiers)
                };
            modules[module.Name] = module;
        }
        foreach (var g in gadgets.Keys.ToList())
            if (Settings.Overrides.TryGetValue(g, out var o))
                gadgets[g] = gadgets[g] with { Modifiers = Merge(gadgets[g].Modifiers, o.Modifiers) };
        return (modules.Values.OrderBy(m => m.Active).ThenBy(m => m.Name).ToList(),
                gadgets.Values.OrderBy(g => g.Name).ToList());
    }

    private LaserHead ApplyOverride(LaserHead h)
    {
        if (!Settings.Overrides.TryGetValue(h.Name, out var o)) return h;
        return h with
        {
            MinPower = o.MinPower ?? h.MinPower,
            MaxPower = o.MaxPower ?? h.MaxPower,
            ModuleSlots = o.ModuleSlots ?? h.ModuleSlots,
            Modifiers = Merge(h.Modifiers, o.Modifiers)
        };
    }

    private bool Usable(string? name) =>
        !string.IsNullOrWhiteSpace(name) && !name.Contains('_') && char.IsUpper(name[0]) &&
        !Settings.Exclude.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<JsonElement> Items(JsonDocument doc) =>
        doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray()
            : Enumerable.Empty<JsonElement>();

    private static IReadOnlyDictionary<string, double> ModifierMap(JsonElement parent)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (parent.TryGetProperty("modifier_map", out var m) && m.ValueKind == JsonValueKind.Object)
            foreach (var p in m.EnumerateObject())
                if (ToDouble(p.Value) is { } v && v != 0) map[p.Name] = v;
        return map;
    }

    private static (double? Min, double? Max) DescribedPower(JsonElement item)
    {
        if (!item.TryGetProperty("description_data", out var dd) || dd.ValueKind != JsonValueKind.Array) return (null, null);
        foreach (var e in dd.EnumerateArray())
        {
            if (!string.Equals(Str(e, "name"), "Mining Laser Power", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = (Str(e, "value") ?? "").Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null)
                .Where(v => v is not null).ToList();
            return parts.Count switch { 0 => (null, null), 1 => (null, parts[0]), _ => (parts[0], parts[^1]) };
        }
        return (null, null);
    }

    private static IReadOnlyDictionary<string, double> Merge(IReadOnlyDictionary<string, double> a, Dictionary<string, double>? b)
    {
        if (b is null || b.Count == 0) return a;
        var m = new Dictionary<string, double>(a, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in b) m[k] = v;
        return m;
    }

    private static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string p) => e.TryGetProperty(p, out var v) ? ToDouble(v) : null;

    private static int? Int(JsonElement e, string p) => Num(e, p) is { } d ? (int)Math.Round(d) : null;

    /// <summary>Numbers sometimes arrive as strings ("1850", "60 seconds").</summary>
    private static double? ToDouble(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.GetDouble(),
        JsonValueKind.String => double.TryParse(new string((v.GetString() ?? "").TakeWhile(c => char.IsDigit(c) || c is '.' or '-').ToArray()),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
        _ => null
    };
}
