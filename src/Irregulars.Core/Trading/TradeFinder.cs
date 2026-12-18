using Irregulars.Core.External;

namespace Irregulars.Core.Trading;

public sealed class TradeQuery
{
    public int CapacityScu { get; set; } = 32;
    public double Budget { get; set; } = 100_000;

    /// <summary>Limit to one star system (null = any).</summary>
    public string? StarSystem { get; set; }

    /// <summary>Where you are now; adds travel effort to reach the buy terminal.</summary>
    public UexTerminal? Start { get; set; }

    public int ShipMaxContainer { get; set; } = 32;
    public bool IncludeIllegal { get; set; }
    public double MinProfit { get; set; } = 1000;
    public int MaxResults { get; set; } = 60;
}

public sealed record TradeOption(
    string Commodity,
    int CommodityId,
    PriceRow BuyAt,
    PriceRow SellAt,
    int Scu,
    double Investment,
    double Profit,
    double Effort,
    double Score,
    int BoxLimit)
{
    public double MarginPerScu => SellAt.Sell - BuyAt.Buy;
    public double RoiPercent => Investment > 0 ? Profit / Investment * 100 : 0;
}

/// <summary>Finds and ranks buy-here-sell-there trades from the <see cref="PriceBook"/>.</summary>
public static class TradeFinder
{
    public static List<TradeOption> Find(IReadOnlyList<PriceRow> rows, TradeQuery q, Func<int, bool>? isIllegal = null)
    {
        bool InScope(PriceRow r) =>
            q.StarSystem is null || string.Equals(r.Terminal?.StarSystem, q.StarSystem, StringComparison.OrdinalIgnoreCase);

        var results = new List<TradeOption>();
        foreach (var group in rows.GroupBy(r => r.CommodityId))
        {
            if (!q.IncludeIllegal && isIllegal?.Invoke(group.Key) == true) continue;
            var buys = group.Where(r => r.Buy > 0 && InScope(r)).ToList();
            var sells = group.Where(r => r.Sell > 0 && InScope(r)).ToList();
            if (buys.Count == 0 || sells.Count == 0) continue;

            foreach (var b in buys)
            foreach (var s in sells)
            {
                if (s.TerminalId == b.TerminalId || s.Sell <= b.Buy) continue;

                var qty = (double)q.CapacityScu;
                qty = Math.Min(qty, Math.Floor(q.Budget / b.Buy));
                if (b.BuyStock is > 0) qty = Math.Min(qty, b.BuyStock.Value);
                if (s.SellDemand is > 0) qty = Math.Min(qty, s.SellDemand.Value);
                var scu = (int)Math.Floor(qty);
                if (scu <= 0) continue;

                var profit = scu * (s.Sell - b.Buy);
                if (profit < q.MinProfit) continue;

                var effort = TerminalDirectory.Effort(b.Terminal, s.Terminal)
                             + (q.Start is null ? 0 : TerminalDirectory.Effort(q.Start, b.Terminal) * 0.5);
                var boxLimit = Math.Min(q.ShipMaxContainer, Math.Min(b.MaxContainer, s.MaxContainer));
                results.Add(new TradeOption(group.First().Commodity, group.Key, b, s, scu, scu * b.Buy, profit,
                    effort, profit / (1 + effort / 4), boxLimit));
            }
        }

        return results.OrderByDescending(r => r.Score).Take(q.MaxResults).ToList();
    }

    /// <summary>Greedy multi-leg loop: each leg starts where the previous one sold.</summary>
    public static List<TradeOption> Chain(IReadOnlyList<PriceRow> rows, TradeQuery q, int legs, Func<int, bool>? isIllegal = null)
    {
        var chain = new List<TradeOption>();
        var start = q.Start;
        var budget = q.Budget;
        for (var i = 0; i < legs; i++)
        {
            var leg = Find(rows, new TradeQuery
            {
                CapacityScu = q.CapacityScu,
                Budget = budget,
                StarSystem = q.StarSystem,
                Start = start,
                ShipMaxContainer = q.ShipMaxContainer,
                IncludeIllegal = q.IncludeIllegal,
                MinProfit = q.MinProfit,
                MaxResults = 1
            }, isIllegal).FirstOrDefault();
            if (leg is null) break;
            chain.Add(leg);
            start = leg.SellAt.Terminal;
            budget += leg.Profit;
        }
        return chain;
    }
}
