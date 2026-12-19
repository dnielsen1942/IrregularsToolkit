using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mayday;
using Irregulars.Core.Missions;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;
using Irregulars.Core.Trading;

namespace Irregulars.Core.Tests;

/// <summary>Reproductions of the issues filed on the repository (#1 to #4).</summary>
public class IssueRegressionTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "irr-issue-" + Guid.NewGuid().ToString("N"));
        public readonly EventBus Bus = new();
        public readonly AppPaths Paths;
        public readonly SettingsStore Settings;
        public readonly DataFiles Data;
        public readonly GameState State;
        public readonly GameTelemetryClient Live;

        public Rig()
        {
            Paths = new AppPaths(Root, Path.Combine(AppContext.BaseDirectory, "data"));
            Settings = new SettingsStore(Paths);
            Data = new DataFiles(Paths);
            State = new GameState(Bus, Settings, new LocationNames(Data));
            Live = new GameTelemetryClient(Bus, Settings);
        }

        public void Publish(string type, params (string k, string v)[] f) =>
            Bus.Publish(new TelemetryEvent(type, EventCategory.Vehicle, DateTimeOffset.Now, f.ToDictionary(x => x.k, x => x.v), "test"));

        public void Dispose()
        {
            Data.Dispose();
            try { Directory.Delete(Root, true); } catch { /* temp */ }
        }
    }

    // ---- #1: another ship of the same model ----

    [Fact]
    public void Same_model_ship_with_another_id_is_not_yours()
    {
        using var rig = new Rig();
        using var mayday = new MaydayMonitor(rig.Bus, rig.State, rig.Live, rig.Settings);
        var prompts = 0;
        mayday.PromptRequested += _ => prompts++;

        rig.Publish(EventTypes.VehicleEntered, ("vehicle", "ANVL_Hornet_F7C_Mk2_111"), ("vehicleId", "111"));
        rig.Publish(EventTypes.VehicleDamaged, ("vehicle", "ANVL_Hornet_F7C_Mk2_222"), ("vehicleId", "222"), ("to", "2"), ("cause", "Someone"));

        Assert.Equal(0, rig.State.Vehicle!.DestroyLevel);
        Assert.False(rig.State.CombatLog.Single().PlayerIsVictim);
        Assert.Equal(0, prompts);

        rig.Publish(EventTypes.VehicleDamaged, ("vehicle", "ANVL_Hornet_F7C_Mk2_111"), ("vehicleId", "111"), ("to", "1"), ("cause", "Someone"));
        Assert.Equal(1, rig.State.Vehicle!.DestroyLevel);
        Assert.Equal(1, prompts);
    }

    [Fact]
    public void Without_ids_the_model_name_still_matches()
    {
        using var rig = new Rig();
        rig.Publish(EventTypes.VehicleEntered, ("vehicle", "ANVL_Hornet_F7C_Mk2_111"));
        Assert.True(rig.State.IsActiveVehicle("ANVL_Hornet_F7C_Mk2_999", null));
        Assert.True(rig.State.IsActiveVehicle("ANVL_Hornet_F7C_Mk2_999", "999"));
        Assert.False(rig.State.IsActiveVehicle("RSI_Aurora_MR_1", null));
    }

    // ---- #2: location after telemetry disconnects ----

    private static LiveSnapshot LiveAt(params string[] places)
    {
        var loc = new LiveLocation(places.ToList(), places.ToList(), "Hurston Dynamics", false);
        var player = new PlayerVitals("Some-Pilot", 100, 100, null, null, null, null, 0, "OnFoot", "", null, null,
            0, 0, loc, null, null, null);
        return new LiveSnapshot(LiveStatus.Live, DateTimeOffset.Now, player, null, null);
    }

    [Fact]
    public void Newer_log_location_wins_after_telemetry_disconnects()
    {
        using var rig = new Rig();
        rig.State.ApplyLive(LiveAt("Stanton", "Hurston", "Aberdeen"));
        Assert.Contains("Aberdeen", rig.State.LocationDisplay);

        // Still live: Game.log can't override telemetry.
        rig.Publish(EventTypes.LocationChanged, ("location", "Crusader_Orison"));
        Assert.Contains("Aberdeen", rig.State.LocationDisplay);

        // Disconnected: the last live location stays until the log reports a newer one.
        rig.State.ApplyLive(new LiveSnapshot(LiveStatus.Waiting, DateTimeOffset.Now, null, null, null));
        Assert.Contains("Aberdeen", rig.State.LocationDisplay);
        rig.Publish(EventTypes.LocationChanged, ("location", "Crusader_Orison"));
        Assert.DoesNotContain("Aberdeen", rig.State.LocationDisplay);
        Assert.Null(rig.State.LiveLocation);

        var report = MaydayReport.Build(rig.State, rig.Live.Current, "combat", "test");
        Assert.DoesNotContain("Aberdeen", report.Location);
        Assert.NotEmpty(report.Location);

        // Reconnecting brings the live location back.
        rig.State.ApplyLive(LiveAt("Stanton", "Crusader", "Daymar"));
        Assert.Contains("Daymar", rig.State.LocationDisplay);
    }

    // ---- #3: per-cSCU prices ----

    [Fact]
    public void Prices_per_cscu_are_saved_per_scu()
    {
        var prices = TerminalOcrParser.Parse("Gold 2/cSCU\nLaranite 200/SCU\nAgricium 1.5k/SCU", new[] { "Gold", "Laranite", "Agricium" });
        Assert.Equal(200, prices.Single(p => p.Commodity == "Gold").Price);
        Assert.Equal(200, prices.Single(p => p.Commodity == "Laranite").Price);
        Assert.Equal(1500, prices.Single(p => p.Commodity == "Agricium").Price);
    }

    // ---- #4: completed pick-ups ----

    [Fact]
    public void Completed_pickup_marks_the_row_loaded_instead_of_adding_one()
    {
        using var rig = new Rig();
        var tracker = new ContractTracker(rig.Bus, rig.Paths, rig.Data);
        void Ev(string type, string text) => rig.Bus.Publish(new TelemetryEvent(type, EventCategory.Mission, DateTimeOffset.Now,
            new Dictionary<string, string> { ["text"] = text, ["missionId"] = "m1", ["title"] = "Haul" }, "test"));

        Ev(EventTypes.ContractAccepted, "");
        Ev(EventTypes.ObjectiveAdded, "Collect 8 SCU of Copper from Alpha");
        Ev(EventTypes.ObjectiveAdded, "Deliver 0/8 SCU of Copper to Bravo");
        Ev(EventTypes.ObjectiveCompleted, "Collect 8 SCU of Copper from Alpha");
        Ev(EventTypes.ObjectiveCompleted, "Collect 8 SCU of Copper from Alpha");

        var line = Assert.Single(tracker.ActiveCargo);
        Assert.True(line.Loaded);
        Assert.Equal("Alpha", line.Origin);
        Assert.Equal("Bravo", line.Destination);

        var plan = new RoutePlanner(_ => null).Plan(tracker.ActiveCargo, "Alpha", 8);
        Assert.DoesNotContain(plan.Stops.SelectMany(s => s.Actions), a => a.IsPickup);
    }

    // ---- #5: the hold after a chosen stop ----

    [Fact]
    public void Hold_after_each_stop_holds_only_what_is_aboard()
    {
        // Two 8 SCU runs in an 8 SCU hold: A→B, then C→D. Never more than 8 aboard at once.
        var first = new CargoLine { ContractId = "k", Commodity = "Copper", Scu = 8, Origin = "A", Destination = "B" };
        var second = new CargoLine { ContractId = "k", Commodity = "Tin", Scu = 8, Origin = "C", Destination = "D" };
        var plan = new RoutePlanner(_ => null).Plan(new[] { first, second }, "A", 8);
        Assert.Equal(8, plan.PeakScu);

        var stops = plan.Stops.Count;
        Assert.Empty(plan.AboardAfter(stops)); // all delivered at the end
        for (var k = 0; k <= stops; k++)
            Assert.True(plan.AboardAfter(k).Count <= 1, $"after stop {k}");
        Assert.Contains(Enumerable.Range(0, stops + 1), k => plan.AboardAfter(k).Contains(first.Id));
        Assert.Contains(Enumerable.Range(0, stops + 1), k => plan.AboardAfter(k).Contains(second.Id));

        // Cargo already aboard at the start (no pick-up on the route) counts from stop 0.
        var loaded = new CargoLine { ContractId = "k", Commodity = "Gold", Scu = 4, Loaded = true, Destination = "B" };
        var plan2 = new RoutePlanner(_ => null).Plan(new[] { loaded }, "A", 8);
        Assert.Contains(loaded.Id, plan2.AboardAfter(0));
        Assert.Empty(plan2.AboardAfter(1));
    }
}
