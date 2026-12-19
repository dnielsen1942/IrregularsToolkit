using Irregulars.Core.External;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Storage;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Trading;

public sealed class PriceRow
{
    public int CommodityId { get; init; }
    public required string Commodity { get; init; }
    public int TerminalId { get; init; }
    public required string TerminalName { get; init; }
    public UexTerminal? Terminal { get; init; }

    /// <summary>What you pay to buy here (0 = not sold here).</summary>
    public double Buy { get; set; }

    /// <summary>What you get selling here (0 = not bought here).</summary>
    public double Sell { get; set; }

    public double? BuyStock { get; init; }
    public double? SellDemand { get; init; }
    public int MaxContainer { get; init; } = 32;
    public string Source { get; set; } = "UEX";
    public DateTimeOffset? Updated { get; set; }
}

/// <summary>
/// Current commodity prices: UEX community data, overridden by prices you've seen yourself
/// in game (OCR or log) within the last few hours.
/// </summary>
public sealed class PriceBook
{
    private readonly UexClient _uex;
    private readonly TerminalDirectory _terminals;
    private readonly Database _db;
    private List<PriceRow> _rows = new();
    private Dictionary<int, UexCommodity> _commodities = new();

    public PriceBook(UexClient uex, TerminalDirectory terminals, Database db)
    {
        _uex = uex;
        _terminals = terminals;
        _db = db;
    }

    public TimeSpan ObservedPriceLifetime { get; set; } = TimeSpan.FromHours(3);
    public IReadOnlyList<PriceRow> Rows => _rows;
    public IReadOnlyDictionary<int, UexCommodity> Commodities => _commodities;
    public DateTimeOffset? FetchedAt => _uex.PricesFetchedAt;
    public bool Stale => _uex.PricesStale;
    public string? Error { get; private set; }
    public event Action? Updated;

    public async Task RefreshAsync(bool force = false)
    {
        try
        {
            if (_terminals.All.Count == 0) await _terminals.LoadAsync();
            var commodities = await _uex.GetCommoditiesAsync(force);
            if (commodities.Count > 0) _commodities = commodities.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
            var prices = await _uex.GetPricesAsync(force);
            if (prices.Count == 0 && _rows.Count > 0)
            {
                Error = "UEX returned no prices; keeping the ones already loaded.";
                Updated?.Invoke();
                return;
            }
            Error = prices.Count == 0 ? "UEX returned no prices." : null;
            _rows = prices.Select(p =>
            {
                var t = _terminals.Get(p.TerminalId);
                var sizes = (p.ContainerSizes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => int.TryParse(s.Trim(), out var n) ? n : 0).Where(n => n > 0).ToList();
                return new PriceRow
                {
                    CommodityId = p.CommodityId,
                    Commodity = p.CommodityName ?? $"#{p.CommodityId}",
                    TerminalId = p.TerminalId,
                    TerminalName = t?.Label ?? p.TerminalName ?? $"#{p.TerminalId}",
                    Terminal = t,
                    Buy = p.PriceBuy ?? 0,
                    Sell = p.PriceSell ?? 0,
                    BuyStock = p.ScuBuy is > 0 ? p.ScuBuy : p.ScuBuyAvg,
                    SellDemand = p.ScuSell is > 0 ? p.ScuSell : p.ScuSellAvg,
                    MaxContainer = sizes.Count > 0 ? sizes.Max() : t?.MaxContainerSize ?? 32,
                    Updated = p.DateModified is > 0 ? DateTimeOffset.FromUnixTimeSeconds(p.DateModified.Value).ToLocalTime() : null
                };
            }).ToList();
            ApplyObserved();
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Error("Price refresh failed", ex);
        }
        Updated?.Invoke();
    }

    /// <summary>Record a price seen in game; it overrides UEX for a while.</summary>
    public void Observe(string terminal, string commodity, string side, double price, string source)
    {
        _db.AddObservedPrice(new ObservedPrice(DateTimeOffset.Now, terminal, commodity, side, price, source));
        ApplyObserved();
        Updated?.Invoke();
    }

    private void ApplyObserved()
    {
        var observed = _db.LatestObservedPrices(DateTimeOffset.Now - ObservedPriceLifetime);
        foreach (var o in observed)
        {
            var t = _terminals.Resolve(o.Terminal);
            var nc = Names.Normalize(o.Commodity);
            var row = _rows.FirstOrDefault(r => Names.Normalize(r.Commodity) == nc &&
                                                (t is not null ? r.TerminalId == t.Id : Names.Normalize(r.TerminalName) == Names.Normalize(o.Terminal)));
            if (row is null) continue;
            if (o.Side == "Buy") row.Buy = o.Price;
            else row.Sell = o.Price;
            row.Source = o.Source;
            row.Updated = o.Time;
        }
    }

    public bool IsIllegal(int commodityId) =>
        _commodities.TryGetValue(commodityId, out var c) && c.IsIllegal == 1;

    /// <summary>Best place(s) to sell a commodity by name, highest price first.</summary>
    public IEnumerable<PriceRow> BestSells(string commodity)
    {
        var n = Names.Normalize(commodity);
        return _rows.Where(r => r.Sell > 0 && Names.Normalize(r.Commodity) == n).OrderByDescending(r => r.Sell);
    }
}
