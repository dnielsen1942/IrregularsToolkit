using System.Text.Json.Nodes;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.External;

public sealed class ShipSpec
{
    public required UexVehicle Vehicle { get; init; }

    /// <summary>Readable spec lines (from the Star Citizen Wiki API) like ("Shield HP", "12,000").</summary>
    public List<KeyValuePair<string, string>> Specs { get; init; } = new();

    public bool HasCargo => (Vehicle.Scu ?? 0) > 0;
    public bool IsMining => Vehicle.IsMining == 1;
    public bool IsSalvage => Vehicle.IsSalvage == 1;
    public bool IsCombat => Vehicle.IsMilitary == 1;
}

/// <summary>
/// Ship reference data: UEX for the ship list (cargo, roles), plus the community
/// Star Citizen Wiki API for performance/defence numbers when available.
/// </summary>
public sealed class ShipCatalog
{
    private const string WikiUrl = "https://api.star-citizen.wiki/api/v2/vehicles/";

    private readonly UexClient _uex;
    private readonly HttpCache _cache;
    private List<UexVehicle> _vehicles = new();
    private readonly Dictionary<int, ShipSpec> _specs = new();

    public ShipCatalog(UexClient uex, HttpCache cache)
    {
        _uex = uex;
        _cache = cache;
    }

    public IReadOnlyList<UexVehicle> Vehicles => _vehicles;
    public bool Loaded => _vehicles.Count > 0;
    public event Action? Updated;
    public DateTimeOffset? FetchedAt => _uex.Fetched("vehicles")?.At;
    public bool Stale => _uex.Fetched("vehicles")?.Stale ?? false;
    public string? Error { get; private set; }

    /// <summary>When wiki specs were last marked for re-fetching (each ship is fetched again when next shown).</summary>
    public DateTimeOffset? SpecsRefreshedAt { get; private set; }

    public async Task LoadAsync(bool force = false)
    {
        try
        {
            var list = (await _uex.GetVehiclesAsync(force))
                .Where(v => v.IsConcept != 1)
                .OrderBy(v => v.Label)
                .ToList();
            if (list.Count > 0 || _vehicles.Count == 0) _vehicles = list;
            Error = list.Count == 0 ? "UEX returned no ships." : null;
            Updated?.Invoke();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Error("Loading vehicles failed", ex);
        }
    }

    /// <summary>Forget the specs already read, so each ship's are fetched fresh from the wiki next time.</summary>
    public void RefreshSpecs()
    {
        lock (_specs) _specs.Clear();
        SpecsRefreshedAt = DateTimeOffset.Now;
        Updated?.Invoke();
    }

    /// <summary>Match an engine class name ("DRAK_Cutlass_Black_12345") or free text to a vehicle.</summary>
    public UexVehicle? Resolve(string? nameOrClass)
    {
        if (string.IsNullOrWhiteSpace(nameOrClass) || _vehicles.Count == 0) return null;
        var display = nameOrClass.Contains('_') ? Names.ShipDisplayName(nameOrClass) : nameOrClass;
        var target = Names.Normalize(display);
        if (target.Length == 0) return null;

        UexVehicle? best = null;
        var bestScore = 0;
        foreach (var v in _vehicles)
        {
            foreach (var cand in new[] { v.Name, v.NameFull, v.Slug })
            {
                var n = Names.Normalize(cand);
                if (n.Length == 0) continue;
                int score;
                if (n == target) score = 1000;
                else if (n.EndsWith(target) || target.EndsWith(n)) score = 500 + Math.Min(n.Length, target.Length);
                else if (n.Contains(target) || target.Contains(n)) score = 100 + Math.Min(n.Length, target.Length);
                else continue;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = v;
                }
            }
        }
        return best;
    }

    public async Task<ShipSpec?> GetSpecAsync(UexVehicle? v)
    {
        if (v is null) return null;
        lock (_specs)
            if (_specs.TryGetValue(v.Id, out var cached)) return cached;

        var spec = new ShipSpec { Vehicle = v };
        try
        {
            var name = Uri.EscapeDataString(v.Name ?? v.NameFull ?? "");
            // A saved copy older than the last "refresh specs" is fetched again.
            var maxAge = TimeSpan.FromDays(7);
            if (SpecsRefreshedAt is { } since && DateTimeOffset.Now - since < maxAge) maxAge = DateTimeOffset.Now - since;
            var r = await _cache.GetAsync(WikiUrl + name + "?locale=en_EN", maxAge);
            var root = JsonNode.Parse(r.Json);
            var data = root?["data"] ?? root;
            if (data is not null) spec.Specs.AddRange(ExtractSpecs(data));
        }
        catch (Exception ex)
        {
            Log.Info($"No wiki spec for {v.Label}: {ex.Message}");
        }

        lock (_specs) _specs[v.Id] = spec;
        return spec;
    }

    // The wiki schema evolves, so rather than bind to fixed fields we walk the JSON and pick
    // out numeric values whose path mentions something a pilot cares about.
    private static readonly (string key, string label)[] Interesting =
    {
        ("shield", "Shield"), ("health", "Health"), ("hull", "Hull"), ("armor", "Armor"),
        ("scm", "SCM"), ("max_speed", "Max speed"), ("speed", "Speed"), ("afterburner", "Afterburner"),
        ("pitch", "Pitch"), ("yaw", "Yaw"), ("roll", "Roll"), ("acceleration", "Accel"),
        ("quantum", "Quantum"), ("fuel", "Fuel"), ("cargo", "Cargo"), ("crew", "Crew"),
        ("mass", "Mass"), ("emission", "Emission"), ("signature", "Signature"), ("cross_section", "Cross section"),
        ("dps", "DPS"), ("damage", "Damage"), ("distortion", "Distortion")
    };

    internal static IEnumerable<KeyValuePair<string, string>> ExtractSpecs(JsonNode node)
    {
        var results = new List<KeyValuePair<string, string>>();
        Walk(node, "", results, 0);
        return results.DistinctBy(r => r.Key).Take(60);
    }

    private static void Walk(JsonNode? node, string path, List<KeyValuePair<string, string>> acc, int depth)
    {
        if (node is null || depth > 4) return;
        switch (node)
        {
            case JsonObject obj:
                foreach (var (k, v) in obj)
                {
                    if (k is "description" or "translations" or "media" or "links" or "loaner" or "skus" or "foci") continue;
                    Walk(v, path.Length == 0 ? k : $"{path}.{k}", acc, depth + 1);
                }
                break;
            case JsonValue val when val.TryGetValue<double>(out var d):
                var lower = path.ToLowerInvariant();
                if (Interesting.Any(i => lower.Contains(i.key)) && d != 0)
                    acc.Add(new(Prettify(path), d % 1 == 0 ? d.ToString("N0") : d.ToString("N2")));
                break;
        }
    }

    private static string Prettify(string path)
    {
        var parts = path.Split('.').Select(p => p.Replace('_', ' '));
        var s = string.Join(" / ", parts);
        return char.ToUpperInvariant(s[0]) + s[1..];
    }
}
