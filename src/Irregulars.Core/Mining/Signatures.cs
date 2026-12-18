using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.Mining;

public sealed class SignatureEntry
{
    public string Name { get; set; } = "";

    /// <summary>"Asteroid", "Surface deposit", "Hand mining", "ROC / ground vehicle", "Salvage", ...</summary>
    public string Kind { get; set; } = "";

    /// <summary>Signal strength of one object of this type; clusters show multiples of it.</summary>
    public int Base { get; set; }

    /// <summary>Which mining method / ship class this is for (e.g. "Ship", "ROC", "FPS", "Salvage").</summary>
    public string Method { get; set; } = "Ship";

    public string? Notes { get; set; }
}

public sealed class SignatureFile
{
    /// <summary>How far off (as a fraction of the base) a reading may be and still match.</summary>
    public double Tolerance { get; set; } = 0.004;
    public int MaxCluster { get; set; } = 15;
    public List<SignatureEntry> Signatures { get; set; } = new();
}

public sealed record SignatureMatch(SignatureEntry Entry, int Count, int Expected, int Error)
{
    public string Label => Count == 1 ? Entry.Name : $"{Count} × {Entry.Name}";
}

/// <summary>
/// Identifies what a radar/scanner signal value is. Values are a base signature times the
/// number of objects in the cluster, so 3,400 = 2 × C-type (1,700).
/// </summary>
public sealed class SignatureClassifier
{
    public const string File = "mining_signatures.json";
    private readonly DataFiles? _data;
    private SignatureFile _file = new();

    public SignatureClassifier(DataFiles data)
    {
        _data = data;
        Reload();
        data.Changed += f => { if (f.Equals(File, StringComparison.OrdinalIgnoreCase)) Reload(); };
    }

    /// <summary>For tests.</summary>
    public SignatureClassifier(SignatureFile file) => _file = file;

    public IReadOnlyList<SignatureEntry> Entries => _file.Signatures;

    private void Reload()
    {
        if (_data is not null) _file = _data.Load<SignatureFile>(File);
    }

    public List<SignatureMatch> Classify(int signal)
    {
        var matches = new List<SignatureMatch>();
        if (signal <= 0) return matches;
        foreach (var e in _file.Signatures.Where(s => s.Base > 0))
        {
            var count = (int)Math.Round(signal / (double)e.Base);
            if (count < 1 || count > _file.MaxCluster) continue;
            var expected = count * e.Base;
            var err = Math.Abs(signal - expected);
            var tol = Math.Max(2, e.Base * _file.Tolerance * Math.Sqrt(count));
            if (err <= tol) matches.Add(new SignatureMatch(e, count, expected, err));
        }
        // Exact matches first, then fewer objects (a single big rock is likelier than 9 tiny ones).
        return matches.OrderBy(m => m.Error).ThenBy(m => m.Count).ToList();
    }
}
