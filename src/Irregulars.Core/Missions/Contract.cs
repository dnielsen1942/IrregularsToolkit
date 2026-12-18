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
    public decimal? Reward { get; set; }
    public List<Objective> Objectives { get; set; } = new();
    public List<CargoLine> Cargo { get; set; } = new();

    public ContractKind Kind => Classify(Title, Cargo.Count > 0);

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
