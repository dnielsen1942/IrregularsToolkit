using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.State;

public sealed class LocationData
{
    /// <summary>Exact engine location code -> description.</summary>
    public Dictionary<string, LocationEntry> Codes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Token -> readable name, used for codes not listed above (e.g. "Stanton1" -> "Hurston").</summary>
    public Dictionary<string, string> Tokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LocationEntry
{
    public string Name { get; set; } = "";
    public string? Body { get; set; }
    public string? System { get; set; }
}

/// <summary>Turns engine location codes (e.g. "Stanton1_Lorville", "RR_HUR_LEO") into readable names.</summary>
public sealed class LocationNames
{
    public const string File = "locations.json";
    private readonly DataFiles _data;
    private LocationData _loc = new();

    public LocationNames(DataFiles data)
    {
        _data = data;
        Reload();
        data.Changed += f => { if (f.Equals(File, StringComparison.OrdinalIgnoreCase)) Reload(); };
    }

    private void Reload()
    {
        var d = _data.Load<LocationData>(File);
        // Re-wrap so lookups are case-insensitive regardless of how JSON populated them.
        _loc = new LocationData
        {
            Codes = new Dictionary<string, LocationEntry>(d.Codes, StringComparer.OrdinalIgnoreCase),
            Tokens = new Dictionary<string, string>(d.Tokens, StringComparer.OrdinalIgnoreCase)
        };
    }

    public LocationEntry Describe(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return new LocationEntry { Name = "Unknown" };
        if (_loc.Codes.TryGetValue(code, out var e)) return e;

        var tokens = code.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var mapped = tokens.Select(t => _loc.Tokens.TryGetValue(t, out var n) ? n : t).ToList();
        string? system = mapped.FirstOrDefault(m => m is "Stanton" or "Pyro" or "Nyx" or "Castra");
        return new LocationEntry
        {
            Name = string.Join(' ', mapped.Where(m => m.Length > 0 && m != system).Distinct()),
            System = system
        };
    }

    public string Display(string? code)
    {
        var e = Describe(code);
        var parts = new[] { e.Name, e.Body, e.System }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct();
        return string.Join(", ", parts);
    }
}
