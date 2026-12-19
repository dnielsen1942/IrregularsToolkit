using Irregulars.Core.Cargo;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Storage;
using Irregulars.Core.Trading;

namespace Irregulars.Core.Tests;

/// <summary>Route progress (trade runs), automatic contract rewards, ledger edits and saved cargo grids.</summary>
public class ProgressAndLedgerTests
{
    private static AppPaths NewPaths() =>
        new(Path.Combine(Path.GetTempPath(), "irr-prog-" + Guid.NewGuid().ToString("N")), Path.Combine(AppContext.BaseDirectory, "data"));

    private static TelemetryEvent Ev(string type, params (string k, string v)[] f) =>
        new(type, EventCategory.Mission, DateTimeOffset.Now, f.ToDictionary(x => x.k, x => x.v), "test");

    private static TradeRun SampleRun() => new()
    {
        ExpectedProfit = 10_000,
        Steps =
        {
            new TradeRunStep { Leg = 1, Side = "Buy", Terminal = "TDD Area18", Commodity = "Laranite", Scu = 32, Price = 2500 },
            new TradeRunStep { Leg = 1, Side = "Sell", Terminal = "Lorville CBD", Commodity = "Laranite", Scu = 32, Price = 2800 }
        }
    };

    [Fact]
    public void Trade_run_steps_complete_in_order_undo_and_survive_a_restart()
    {
        var paths = NewPaths();
        var store = new TradeRunStore(paths);
        store.Start(SampleRun());
        Assert.Equal("Buy", store.Current!.Current!.Side);

        // Ticking the sell also ticks the earlier buy: the route is flown in order.
        store.Complete(store.Current.Steps[1]);
        Assert.True(store.Current.Finished);

        store.UndoLast();
        Assert.Equal(1, store.Current.DoneCount);

        var reopened = new TradeRunStore(paths);
        Assert.NotNull(reopened.Current);
        Assert.Equal(1, reopened.Current!.DoneCount);
        Assert.Equal("Sell", reopened.Current.Current!.Side);

        reopened.End();
        Assert.Null(new TradeRunStore(paths).Current);
    }

    [Fact]
    public void Trade_run_ticks_itself_when_the_log_reports_a_matching_trade()
    {
        var bus = new EventBus();
        var store = new TradeRunStore(NewPaths(), bus);
        store.Start(SampleRun());

        bus.Publish(Ev(EventTypes.CommodityTrade, ("side", "Sell"), ("commodity", "Laranite")));
        Assert.Equal(0, store.Current!.DoneCount); // a sell doesn't complete a buy step

        bus.Publish(Ev(EventTypes.CommodityTrade, ("side", "Buy"), ("commodity", "Agricium")));
        Assert.Equal(0, store.Current.DoneCount); // wrong commodity

        bus.Publish(Ev(EventTypes.CommodityTrade, ("side", "Buy"), ("commodity", "Laranite")));
        Assert.Equal(1, store.Current.DoneCount);
        Assert.Equal("Game.log", store.Current.Steps[0].DoneBy);
    }

    [Fact]
    public void Wallet_rise_after_a_completed_contract_is_booked_with_its_title()
    {
        var paths = NewPaths();
        var db = new Database(paths);
        var bus = new EventBus();
        var rec = new PayoutRecorder(bus, db);
        var now = DateTimeOffset.Now;

        rec.Observe(100_000, now);
        bus.Publish(Ev(EventTypes.ContractCompleted, ("title", "Covalex Local Delivery"), ("missionId", "m1")));
        rec.Observe(124_500, now.AddSeconds(3));

        var row = Assert.Single(db.QueryLedger());
        Assert.Equal(LedgerKind.Income, row.Kind);
        Assert.Equal(24_500m, row.Amount);
        Assert.Equal("Contract", row.Category);
        Assert.Equal("Contract reward: Covalex Local Delivery", row.Description);
        Assert.Equal("Telemetry", row.Source);

        // A later rise with no completed contract waiting isn't booked.
        rec.Observe(150_000, now.AddSeconds(20));
        Assert.Single(db.QueryLedger());
    }

    [Fact]
    public void Wallet_rise_explained_by_a_trade_is_not_booked_as_a_reward()
    {
        var db = new Database(NewPaths());
        var bus = new EventBus();
        var rec = new PayoutRecorder(bus, db);
        rec.Observe(100_000, DateTimeOffset.Now);
        bus.Publish(Ev(EventTypes.ContractCompleted, ("title", "Delivery")));
        bus.Publish(Ev(EventTypes.CommodityTrade, ("side", "Sell"), ("commodity", "Gold")));
        rec.Observe(180_000, DateTimeOffset.Now);
        Assert.Empty(db.QueryLedger());
    }

    [Fact]
    public void Ledger_entries_can_be_edited()
    {
        var db = new Database(NewPaths());
        db.AddLedger(new LedgerEntry { Kind = LedgerKind.Expense, Amount = 1200, Category = "Shopping", Description = "", Source = "Game.log" }, "k1");
        var e = Assert.Single(db.QueryLedger());
        e.Description = "Ammo for the Hornet";
        e.Category = "Repairs & fuel";
        db.UpdateLedger(e);

        var back = Assert.Single(db.QueryLedger());
        Assert.Equal("Ammo for the Hornet", back.Description);
        Assert.Equal("Repairs & fuel", back.Category);
        Assert.Equal("Game.log", back.Source); // where it came from stays as recorded
    }

    [Fact]
    public void Saved_cargo_grid_goes_to_the_user_copy_and_wins()
    {
        var paths = NewPaths();
        using var data = new DataFiles(paths);
        var lib = new CargoGridLibrary(data);
        Assert.Null(lib.Find("Taurus"));

        lib.Save(new ShipGrids
        {
            Ship = "Taurus",
            Approximate = false,
            Grids = { new CargoGridDef { Name = "Hold", Width = 4, Length = 12, Height = 4, MaxBox = 32 } }
        });

        var found = lib.Find("Constellation Taurus");
        Assert.NotNull(found);
        Assert.False(found!.Approximate);
        Assert.Equal(192, found.Capacity);
        Assert.True(File.Exists(Path.Combine(paths.DataOverrides, CargoGridLibrary.File)));
        Assert.NotNull(lib.Find("Cutlass Black")); // bundled ships are kept in the user copy
    }
}
