using Irregulars.Core.Cargo;
using Irregulars.Core.External;
using Irregulars.Core.Missions;
using Irregulars.Core.Trading;

namespace Irregulars.Core.Tests;

public class PlanningTests
{
    private static readonly UexTerminal Tressler = new() { Id = 1, DisplayName = "Port Tressler", SpaceStation = "Port Tressler", StarSystem = "Stanton", Planet = "microTech" };
    private static readonly UexTerminal Babbage = new() { Id = 2, DisplayName = "New Babbage", City = "New Babbage", StarSystem = "Stanton", Planet = "microTech" };
    private static readonly UexTerminal Everus = new() { Id = 3, DisplayName = "Everus Harbor", SpaceStation = "Everus Harbor", StarSystem = "Stanton", Planet = "Hurston" };
    private static readonly UexTerminal Lorville = new() { Id = 4, DisplayName = "Lorville", City = "Lorville", StarSystem = "Stanton", Planet = "Hurston" };

    private static TerminalDirectory Directory()
    {
        var d = new TerminalDirectory(null!);
        d.SetTerminals(new[] { Tressler, Babbage, Everus, Lorville });
        return d;
    }

    [Fact]
    public void Splits_scu_into_standard_boxes()
    {
        Assert.Equal(new[] { 32, 24, 4, 2 }, CargoPacker.SplitIntoBoxes(62, 32));
        Assert.Equal(new[] { 8, 8, 4 }, CargoPacker.SplitIntoBoxes(20, 8));
    }

    [Fact]
    public void Packs_first_stop_nearest_door_and_never_buries_it()
    {
        var ship = new ShipGrids { Grids = { new CargoGridDef { Width = 2, Length = 8, Height = 2, MaxBox = 8 } } };
        var result = CargoPacker.Pack(ship, new[]
        {
            new PackItem("Agricium", 8, 8, Stop: 1, "Everus Harbor"),
            new PackItem("Gold", 16, 8, Stop: 2, "Lorville")
        });

        Assert.Equal(24, result.PlacedScu);
        Assert.Empty(result.Unplaced);
        var firstStopMaxY = result.Placed.Where(b => b.Stop == 1).Max(b => b.Y + b.Dy);
        var secondStopMinY = result.Placed.Where(b => b.Stop == 2).Min(b => b.Y);
        Assert.True(firstStopMaxY <= secondStopMinY, "Stop 1 cargo must sit between the door and stop 2 cargo.");
    }

    [Fact]
    public void Reports_cargo_that_does_not_fit()
    {
        var ship = new ShipGrids { Grids = { new CargoGridDef { Width = 1, Length = 4, Height = 1, MaxBox = 2 } } };
        var result = CargoPacker.Pack(ship, new[] { new PackItem("Iron", 6, 2, 1, "X") });
        Assert.Equal(4, result.PlacedScu);
        Assert.Equal(2, result.UnplacedScu);
    }

    [Fact]
    public void Route_picks_up_before_delivering_and_groups_nearby_stops()
    {
        var dir = Directory();
        var lines = new[]
        {
            new CargoLine { Commodity = "Agricium", Scu = 10, Origin = "Port Tressler", Destination = "Everus Harbor" },
            new CargoLine { Commodity = "Gold", Scu = 10, Origin = "New Babbage", Destination = "Lorville" }
        };
        var plan = new RoutePlanner(dir.Resolve).Plan(lines, "Port Tressler", 64);

        Assert.Empty(plan.Warnings);
        var order = plan.Stops.Select(s => s.Location).ToList();
        foreach (var l in lines)
            Assert.True(order.IndexOf(dir.Resolve(l.Origin)!.Label) < order.IndexOf(dir.Resolve(l.Destination)!.Label));
        // Both microTech pickups should come before crossing to Hurston.
        Assert.Equal(new[] { "Port Tressler", "New Babbage" }, order.Take(2));
    }

    [Fact]
    public void Route_respects_capacity()
    {
        var dir = Directory();
        var lines = new[]
        {
            new CargoLine { Commodity = "A", Scu = 30, Origin = "Port Tressler", Destination = "Everus Harbor" },
            new CargoLine { Commodity = "B", Scu = 30, Origin = "Port Tressler", Destination = "Lorville" }
        };
        var plan = new RoutePlanner(dir.Resolve).Plan(lines, "Port Tressler", 32);
        Assert.True(plan.PeakScu <= 32);
        Assert.Equal(2, plan.Stops.Count(s => s.Location == "Port Tressler"));
    }

    [Fact]
    public void Trade_finder_ranks_profit_and_respects_budget_and_stock()
    {
        var rows = new List<PriceRow>
        {
            new() { CommodityId = 1, Commodity = "Laranite", TerminalId = 1, TerminalName = "A", Terminal = Tressler, Buy = 100, BuyStock = 50 },
            new() { CommodityId = 1, Commodity = "Laranite", TerminalId = 3, TerminalName = "B", Terminal = Everus, Sell = 150 },
            new() { CommodityId = 2, Commodity = "Iron", TerminalId = 1, TerminalName = "A", Terminal = Tressler, Buy = 10 },
            new() { CommodityId = 2, Commodity = "Iron", TerminalId = 2, TerminalName = "C", Terminal = Babbage, Sell = 11 }
        };
        var q = new TradeQuery { CapacityScu = 100, Budget = 4_000, MinProfit = 0 };
        var results = TradeFinder.Find(rows, q);

        var lar = results.Single(r => r.Commodity == "Laranite");
        Assert.Equal(40, lar.Scu);              // budget 4000 / 100 per SCU
        Assert.Equal(2_000, lar.Profit);
        Assert.Equal("Laranite", results[0].Commodity);
    }
}
