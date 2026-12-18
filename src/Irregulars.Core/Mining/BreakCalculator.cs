namespace Irregulars.Core.Mining;

/// <summary>One laser in a saved loadout (stored in settings by item name).</summary>
public sealed class LaserSetup
{
    public string Head { get; set; } = "";
    public List<string> Modules { get; set; } = new();

    /// <summary>Active modules (Surge, Brandt…) that are switched on for the calculation.</summary>
    public List<string> Engaged { get; set; } = new();

    /// <summary>Off = this laser isn't firing on the rock (e.g. a MOLE turret nobody is in).</summary>
    public bool Firing { get; set; } = true;
}

/// <summary>A named mining setup: ship, lasers with modules, and the gadget on the rock.</summary>
public sealed class MiningLoadout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "New loadout";
    public string Ship { get; set; } = "Prospector";

    public override string ToString() => Name;
    public List<LaserSetup> Lasers { get; set; } = new();
    public string? Gadget { get; set; }
}

public sealed record RockInput(double Mass, double ResistancePct, double? Instability = null);

/// <summary>A laser resolved against the catalog: final power and stat multipliers.</summary>
public sealed record ResolvedLaser(string Label, LaserHead Head, double MaxPower, double MinPower,
    IReadOnlyDictionary<string, double> Multipliers, IReadOnlyList<string> Missing)
{
    public double Mult(string stat) => Multipliers.TryGetValue(stat, out var m) ? m : 1;
}

public sealed record BreakResult(
    double TotalPower,
    double ResistanceMultiplier,
    double EffectiveResistancePct,
    double RequiredPower,
    double Utilization,
    bool Breakable,
    double MaxBreakableMass,
    int? LasersNeeded,
    double? EstimatedInstability,
    IReadOnlyList<string> GadgetsThatWouldBreak,
    bool WouldBreakWithActives)
{
    public bool Impossible => double.IsInfinity(RequiredPower);
}

/// <summary>
/// Rock breakability, using the community model (mort13's BreakabilityChart, MIT):
///   effective resistance = rock resistance × product of resistance multipliers (heads, modules, gadget)
///   required power (MW) = mass × c ÷ (1 − effective resistance), with c = 0.2 by default
///   laser power = head max power × product of (1 + module power change)
/// Power adds up across lasers firing on the same rock; resistance multipliers multiply.
/// Instability, charge window and charge rate don't decide whether a rock can break; they decide how
/// hard it is to hold the charge in the window, so they're shown for information only.
/// </summary>
public static class BreakCalculator
{
    public static ResolvedLaser Resolve(LaserSetup setup, MiningEquipmentCatalog catalog, bool engageAllActives = false)
    {
        var missing = new List<string>();
        var head = catalog.Head(setup.Head);
        if (head is null)
        {
            missing.Add(setup.Head);
            head = new LaserHead(setup.Head, 0, 0, 0, 0, 0, 0, null, new Dictionary<string, double>());
        }

        var mult = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        void Apply(IReadOnlyDictionary<string, double> mods)
        {
            foreach (var (k, v) in mods) mult[k] = (mult.TryGetValue(k, out var m) ? m : 1) * (1 + v / 100);
        }

        Apply(head.Modifiers);
        var powerFactor = 1.0;
        foreach (var name in setup.Modules.Take(Math.Max(head.ModuleSlots, 0)))
        {
            var m = catalog.Module(name);
            if (m is null) { missing.Add(name); continue; }
            if (m.Active && !engageAllActives && !setup.Engaged.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            powerFactor *= 1 + m.PowerModifier;
            Apply(m.Modifiers);
        }
        return new ResolvedLaser(head.Short, head, head.MaxPower * powerFactor, head.MinPower * powerFactor, mult, missing);
    }

    public static double GadgetResistance(MiningGadget? g) =>
        g is not null && g.Modifiers.TryGetValue(MiningStat.Resistance, out var r) ? 1 + r / 100 : 1;

    public static double RequiredPower(double mass, double resistancePct, double resistanceMultiplier, double coefficient = 0.2)
    {
        var effR = Math.Clamp(resistancePct / 100 * resistanceMultiplier, 0, 1);
        return 1 - effR <= 0 ? double.PositiveInfinity : mass * coefficient / (1 - effR);
    }

    public static BreakResult Calculate(IReadOnlyList<ResolvedLaser> lasers, MiningGadget? gadget, RockInput rock,
        double coefficient = 0.2, IReadOnlyList<MiningGadget>? allGadgets = null, IReadOnlyList<ResolvedLaser>? withActives = null)
    {
        var (power, resMult) = Combine(lasers, gadget);
        var effR = Math.Clamp(rock.ResistancePct / 100 * resMult, 0, 1);
        var required = RequiredPower(rock.Mass, rock.ResistancePct, resMult, coefficient);
        var util = power > 0 ? required / power : double.PositiveInfinity;
        var maxMass = power * (1 - effR) / coefficient;

        double? instability = rock.Instability is { } i
            ? i * lasers.Aggregate(1.0, (a, l) => a * l.Mult(MiningStat.Instability)) *
              (gadget is not null && gadget.Modifiers.TryGetValue(MiningStat.Instability, out var gi) ? 1 + gi / 100 : 1)
            : null;

        var gadgetsThatWould = util <= 1 || allGadgets is null
            ? new List<string>()
            : allGadgets.Where(g => g != gadget && Breaks(lasers, g, rock, coefficient)).Select(g => g.Name).ToList();

        var withActivesBreaks = util > 1 && withActives is not null && Breaks(withActives, gadget, rock, coefficient);

        return new BreakResult(power, resMult, effR * 100, required, util, util <= 1, maxMass,
            FewestLasers(lasers, gadget, rock, coefficient), instability, gadgetsThatWould, withActivesBreaks);
    }

    private static (double Power, double ResMult) Combine(IReadOnlyList<ResolvedLaser> lasers, MiningGadget? gadget) =>
        (lasers.Sum(l => l.MaxPower),
         lasers.Aggregate(1.0, (a, l) => a * l.Mult(MiningStat.Resistance)) * GadgetResistance(gadget));

    private static bool Breaks(IReadOnlyList<ResolvedLaser> lasers, MiningGadget? gadget, RockInput rock, double c)
    {
        var (power, resMult) = Combine(lasers, gadget);
        return power > 0 && RequiredPower(rock.Mass, rock.ResistancePct, resMult, c) <= power;
    }

    /// <summary>Smallest number of the given lasers that can break it together, or null if even all can't.</summary>
    internal static int? FewestLasers(IReadOnlyList<ResolvedLaser> lasers, MiningGadget? gadget, RockInput rock, double c)
    {
        var n = Math.Min(lasers.Count, 12);
        for (var k = 1; k <= n; k++)
            foreach (var subset in Subsets(n, k))
                if (Breaks(subset.Select(i => lasers[i]).ToList(), gadget, rock, c)) return k;
        return null;
    }

    private static IEnumerable<int[]> Subsets(int n, int k)
    {
        var idx = Enumerable.Range(0, k).ToArray();
        while (true)
        {
            yield return (int[])idx.Clone();
            var i = k - 1;
            while (i >= 0 && idx[i] == n - k + i) i--;
            if (i < 0) yield break;
            idx[i]++;
            for (var j = i + 1; j < k; j++) idx[j] = idx[j - 1] + 1;
        }
    }
}
