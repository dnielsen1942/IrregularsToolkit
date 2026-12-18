using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.Mining;

public sealed class OreInfo
{
    public string Name { get; set; } = "";

    /// <summary>Commodity name UEX uses for the refined product, for price lookups.</summary>
    public string? RefinedCommodity { get; set; }

    /// <summary>Commodity name for the raw ore, if sold raw.</summary>
    public string? RawCommodity { get; set; }

    /// <summary>Optional value tier (S/A/B/C) for quick at-a-glance judgement.</summary>
    public string? Tier { get; set; }

    public bool Volatile { get; set; }
    public string? Notes { get; set; }
}

public sealed class MiningDataFile
{
    public List<OreInfo> Ores { get; set; } = new();
    public List<string> RockTypes { get; set; } = new();

    /// <summary>Minutes before volatile cargo (e.g. Quantanium) becomes dangerous. Check after patches.</summary>
    public int VolatileTimerMinutes { get; set; } = 15;

    /// <summary>Highlight rocks with at least this much of a tier S/A ore.</summary>
    public double HighlightPercent { get; set; } = 10;
}

public sealed class MiningData
{
    public const string File = "mining_ores.json";
    private readonly DataFiles _data;

    public MiningData(DataFiles data)
    {
        _data = data;
        Current = data.Load<MiningDataFile>(File);
        data.Changed += f =>
        {
            if (!f.Equals(File, StringComparison.OrdinalIgnoreCase)) return;
            Current = data.Load<MiningDataFile>(File);
            Updated?.Invoke();
        };
    }

    public MiningDataFile Current { get; private set; }
    public event Action? Updated;

    public OreInfo? Ore(string name) =>
        Current.Ores.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
