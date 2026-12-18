using System.Globalization;
using System.Text.RegularExpressions;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Mining;

public sealed record OreShare(string Name, double Percent);

public sealed class RockScan
{
    public string? RockType { get; set; }
    public double? Mass { get; set; }
    public double? Resistance { get; set; }
    public double? Instability { get; set; }
    public List<OreShare> Composition { get; } = new();
    public int? Signal { get; set; }
    public string RawText { get; set; } = "";

    public bool HasAnything => Mass is not null || Resistance is not null || Composition.Count > 0 || Signal is not null;
}

/// <summary>
/// Pulls numbers out of OCR'd scanner text. OCR is noisy (O vs 0, missing colons, stray
/// symbols), so patterns are loose and ore names are fuzzy-matched against a known list.
/// </summary>
public static partial class ScanParser
{
    public static RockScan Parse(string text, IEnumerable<string> knownOres, IEnumerable<string>? knownRockTypes = null)
    {
        var scan = new RockScan { RawText = text };
        var clean = FixDigits(text);

        scan.Mass = Number(MassRx().Match(clean));
        scan.Resistance = Number(ResistanceRx().Match(clean));
        scan.Instability = Number(InstabilityRx().Match(clean));

        // A bare big number on its own line is usually the signal readout.
        var sig = SignalRx().Match(clean);
        if (sig.Success && int.TryParse(sig.Groups["v"].Value.Replace(",", "").Replace(".", ""), out var s)) scan.Signal = s;

        var ores = knownOres.ToList();
        foreach (Match m in OreLineRx().Matches(clean))
        {
            var name = m.Groups["name"].Value.Trim();
            if (!double.TryParse(m.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct)) continue;
            var ore = BestMatch(name, ores);
            if (ore is not null && pct is > 0 and <= 100 && scan.Composition.All(c => c.Name != ore))
                scan.Composition.Add(new OreShare(ore, pct));
        }

        if (knownRockTypes is not null)
        {
            var lower = clean.ToLowerInvariant();
            scan.RockType = knownRockTypes.FirstOrDefault(r => lower.Contains(r.ToLowerInvariant()));
        }
        return scan;
    }

    /// <summary>Find the signal number in text that may contain other numbers (e.g. "RS 3,400").</summary>
    public static int? ExtractSignal(string text)
    {
        var clean = FixDigits(text);
        var best = Regex.Matches(clean, @"\d{1,3}(?:[,.\s]\d{3})+|\d{3,6}")
            .Select(m => int.TryParse(Regex.Replace(m.Value, @"[,.\s]", ""), out var n) ? n : 0)
            .Where(n => n >= 1000)
            .DefaultIfEmpty(0)
            .Max();
        return best > 0 ? best : null;
    }

    private static string? BestMatch(string candidate, List<string> known)
    {
        var n = Names.Normalize(candidate);
        if (n.Length < 3) return null;
        string? best = null;
        var bestDist = int.MaxValue;
        foreach (var k in known)
        {
            var kn = Names.Normalize(k);
            if (kn == n || n.Contains(kn) && kn.Length >= 4) return k;
            var d = Levenshtein(n, kn);
            if (d < bestDist)
            {
                bestDist = d;
                best = k;
            }
        }
        // Allow roughly one OCR mistake per four letters.
        return best is not null && bestDist <= Math.Max(1, n.Length / 4) ? best : null;
    }

    internal static int Levenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    private static double? Number(Match m) =>
        m.Success && double.TryParse(m.Groups["v"].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    /// <summary>Common OCR confusions inside numbers: O→0, l/I→1, S→5 when surrounded by digits.</summary>
    private static string FixDigits(string s) =>
        DigitConfusion().Replace(s, m => m.Value
            .Replace('O', '0').Replace('o', '0').Replace('l', '1').Replace('I', '1').Replace('S', '5'));

    [GeneratedRegex(@"MASS\W*(?<v>[\d,]+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex MassRx();

    [GeneratedRegex(@"RESIST\w*\W*(?<v>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ResistanceRx();

    [GeneratedRegex(@"INSTAB\w*\W*(?<v>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex InstabilityRx();

    [GeneratedRegex(@"(?:^|\n|RS\W*)\s*(?<v>\d{1,3}(?:,\d{3})+|\d{4,6})\s*(?:\n|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SignalRx();

    [GeneratedRegex(@"(?<name>[A-Za-z][A-Za-z \(\)\-]{2,30}?)\W{0,3}(?<pct>\d{1,3}(?:\.\d{1,2})?)\s*%")]
    private static partial Regex OreLineRx();

    [GeneratedRegex(@"(?<=\d)[OolIS]+|[OolIS]+(?=\d)")]
    private static partial Regex DigitConfusion();
}
