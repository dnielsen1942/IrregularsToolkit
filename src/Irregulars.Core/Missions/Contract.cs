namespace Irregulars.Core.Missions;

public enum ContractStatus { Active, Completed, Failed, Abandoned }

public enum ContractKind { Other, Hauling, Salvage, Mining, Combat, Delivery, Investigation }

public sealed class Contract
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public DateTimeOffset Accepted { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Ended { get; set; }
    public ContractStatus Status { get; set; } = ContractStatus.Active;
    public bool Manual { get; set; }

    /// <summary>Removed by the user. Kept (hidden) so a log rescan doesn't bring it back.</summary>
    public bool Dismissed { get; set; }

    /// <summary>The game's mission generator, e.g. "Covalex_Hauling" (from objective markers).</summary>
    public string? Generator { get; set; }
    public decimal? Reward { get; set; }
    public List<Objective> Objectives { get; set; } = new();
    public List<CargoLine> Cargo { get; set; } = new();

    /// <summary>
    /// Objective ids the game placed markers for ("pickup_…", "dropoff_…"). Game.log always logs these,
    /// even when it skips the objective text, so they show how many stops a contract has.
    /// </summary>
    public List<string> Markers { get; set; } = new();

    public int PickupCount => Markers.Count(m => m.StartsWith("pickup", StringComparison.OrdinalIgnoreCase));
    public int DropoffCount => Markers.Count(m => m.StartsWith("dropoff", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when at least one cargo line has where it goes, so the planner can route it.</summary>
    public bool HasRoutableCargo => Cargo.Any(l => !l.Done && l.Destination.Length > 0);

    /// <summary>"2 pick-ups and 1 drop-off" from the markers, or null when none were logged.</summary>
    public string? StopsText => Markers.Count == 0 ? null
        : $"{PickupCount} pick-up{(PickupCount == 1 ? "" : "s")} and {DropoffCount} drop-off{(DropoffCount == 1 ? "" : "s")}";

    public ContractKind Kind =>
        Generator is { } g && (g.Contains("Hauling", StringComparison.OrdinalIgnoreCase) || g.Contains("Cargo", StringComparison.OrdinalIgnoreCase))
            ? ContractKind.Hauling
            : Classify(Title, Cargo.Count > 0);

    /// <summary>Belongs on the Hauling page: a hauling contract, or anything with cargo or drop-offs.</summary>
    public bool IsHaul => Kind == ContractKind.Hauling || Cargo.Count > 0 || DropoffCount > 0;

    public static ContractKind Classify(string title, bool hasCargo)
    {
        var t = title.ToLowerInvariant();
        if (t.Contains("salvage") || t.Contains("recover") && t.Contains("hull")) return ContractKind.Salvage;
        if (hasCargo || t.Contains("haul") || t.Contains("cargo") || t.Contains("freight") || t.Contains("supply")
            || t.Contains("covalex") || t.Contains("red wind") || t.Contains("ling family")) return ContractKind.Hauling;
        if (t.Contains("mining") || t.Contains("mine ")) return ContractKind.Mining;
        if (t.Contains("bounty") || t.Contains("eliminate") || t.Contains("kill") || t.Contains("defend")
            || t.Contains("assault") || t.Contains("security")) return ContractKind.Combat;
        if (t.Contains("delivery") || t.Contains("package")) return ContractKind.Delivery;
        if (t.Contains("investigat") || t.Contains("missing")) return ContractKind.Investigation;
        return ContractKind.Other;
    }
}

public sealed class Objective
{
    public string Text { get; set; } = "";
    public bool Completed { get; set; }
    public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;
}

/// <summary>One commodity to move from an origin to a destination. Notifies changes so UI grids stay live.</summary>
public sealed class CargoLine : System.ComponentModel.INotifyPropertyChanged
{
    private string _commodity = "";
    private int _scu;
    private int _delivered;
    private string? _origin;
    private string _destination = "";
    private int _maxBox = 32;
    private bool _loaded;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string ContractId { get; set; } = "";

    /// <summary>The game's objective id this line came from, so identical-looking objectives stay separate.</summary>
    public string? ObjectiveId { get; set; }

    public string Commodity { get => _commodity; set => Set(ref _commodity, value); }
    public int Scu { get => _scu; set => Set(ref _scu, value); }
    public int Delivered { get => _delivered; set => Set(ref _delivered, value); }
    public string? Origin { get => _origin; set => Set(ref _origin, value); }
    public string Destination { get => _destination; set => Set(ref _destination, value); }

    /// <summary>Largest box size the pickup will hand out (1..32 SCU).</summary>
    public int MaxBox { get => _maxBox; set => Set(ref _maxBox, value); }

    /// <summary>Cargo is aboard (set from objectives or by hand).</summary>
    public bool Loaded { get => _loaded; set => Set(ref _loaded, value); }

    public int Remaining => Math.Max(0, Scu - Delivered);
    public bool Done => Scu > 0 && Delivered >= Scu;

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}
