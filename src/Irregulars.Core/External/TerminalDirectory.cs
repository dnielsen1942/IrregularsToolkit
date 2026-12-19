using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.External;

/// <summary>
/// Knows every trade/cargo terminal (from UEX) and can match free text such as
/// "Port Tressler" or "HUR-L2 Faithful Dream Station" to one, and estimate travel effort
/// between two places from where they sit in the system hierarchy.
/// </summary>
public sealed class TerminalDirectory
{
    private readonly UexClient _uex;
    private List<UexTerminal> _terminals = new();
    private Dictionary<int, UexTerminal> _byId = new();

    public TerminalDirectory(UexClient uex) => _uex = uex;

    public IReadOnlyList<UexTerminal> All => _terminals;
    public event Action? Updated;
    public DateTimeOffset? FetchedAt => _uex.Fetched("terminals")?.At;
    public bool Stale => _uex.Fetched("terminals")?.Stale ?? false;
    public string? Error { get; private set; }

    public async Task LoadAsync(bool force = false)
    {
        try
        {
            var list = (await _uex.GetTerminalsAsync(force)).ToList();
            if (list.Count > 0 || _terminals.Count == 0)
            {
                _terminals = list;
                _byId = _terminals.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
            }
            Error = list.Count == 0 ? "UEX returned no terminals." : null;
            Updated?.Invoke();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Error("Loading terminals failed", ex);
        }
    }

    /// <summary>For tests and offline use.</summary>
    public void SetTerminals(IEnumerable<UexTerminal> terminals)
    {
        _terminals = terminals.ToList();
        _byId = _terminals.ToDictionary(t => t.Id);
    }

    public UexTerminal? Get(int id) => _byId.GetValueOrDefault(id);

    public UexTerminal? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var target = Names.Normalize(text);
        UexTerminal? best = null;
        var bestScore = 0;
        foreach (var t in _terminals)
        {
            foreach (var cand in new[] { t.DisplayName, t.Name, t.Nickname, t.FullName, t.SpaceStation, t.City, t.Outpost, t.Code })
            {
                var n = Names.Normalize(cand);
                if (n.Length < 3) continue;
                int score;
                if (n == target) score = 1000 + n.Length;
                else if (target.Contains(n)) score = 300 + n.Length;
                else if (n.Contains(target)) score = 200 + target.Length;
                else continue;
                // Prefer cargo/commodity terminals when names tie.
                if (t.Type is "commodity" or "cargo_center") score += 5;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = t;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// Relative travel effort between two places (not real distance — UEX has no coordinates
    /// per terminal). 0 = same place, 1 = same body, 3 = same planet system, 8 = across the
    /// star system, 40 = another star system. Unknown places count as 10.
    /// </summary>
    public static double Effort(UexTerminal? a, UexTerminal? b)
    {
        if (a is null || b is null) return 10;
        if (a.Id == b.Id) return 0;
        if (!Same(a.StarSystem, b.StarSystem)) return 40;
        if (Same(a.SpaceStation, b.SpaceStation) || Same(a.City, b.City) || Same(a.Outpost, b.Outpost)) return 0.5;
        if (a.Body is not null && Same(a.Body, b.Body)) return 1;
        if (a.PlanetGroup is not null && Same(a.PlanetGroup, b.PlanetGroup)) return 3;
        return 8;
    }

    private static bool Same(string? x, string? y) =>
        !string.IsNullOrWhiteSpace(x) && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
}
