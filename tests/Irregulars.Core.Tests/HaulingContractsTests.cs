using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Missions;
using Irregulars.Core.Settings;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.Tests;

/// <summary>
/// Several hauling contracts at once, built from real 4.x/5.0 Game.log lines: the game logs the objective text
/// for some contracts only, but always logs an objective marker per pick-up and drop-off.
/// </summary>
public class HaulingContractsTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "irr-haul-" + Guid.NewGuid().ToString("N"));
        public readonly EventBus Bus = new();
        public readonly AppPaths Paths;
        public readonly DataFiles Data;
        public readonly GameLogSource Log;
        public readonly ContractTracker Tracker;

        public Rig()
        {
            Paths = new AppPaths(Root, Path.Combine(AppContext.BaseDirectory, "data"));
            Data = new DataFiles(Paths);
            Log = new GameLogSource(Bus, new SettingsStore(Paths), Data);
            Tracker = new ContractTracker(Bus, Paths, Data);
        }

        public void Feed(params string[] lines)
        {
            foreach (var l in lines) Log.Inject(l);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    private const string CovalexId = "30996bac-9043-421f-96ad-7b53ae852a85";
    private const string LingId = "2aaeff14-d677-4df6-b72a-dfa7407e88cc";

    private static string Marker(string ts, string mission, string generator, string objective) =>
        $"<{ts}> [Notice] <CLocalMissionPhaseMarker::CreateMarker> Creating objective marker: missionId [{mission}], generator name [{generator}], " +
        $"contract [HaulCargo_Test], contractDefinitionId[f7cb7b85-10ca-4e4d-b874-082611618939], objectiveId [{objective}], markerEntityId [6361], " +
        "zoneHostId [990378608700], position [x: 1.0, y: 2.0, z: 3.0] [Team_MissionFeatures][Missions]";

    private static string Accepted(string ts, string title, string mission) =>
        $"<{ts}> [Notice] <SHUDEvent_OnNotification> Added notification \"Contract Accepted:  {title}: \" [14] to queue. New queue size: 1, " +
        $"MissionId: [{mission}], ObjectiveId: [] [Team_CoreGameplayFeatures][Missions][Comms]";

    private static string Objective(string ts, string text, string mission, string objective) =>
        $"<{ts}> [Notice] <SHUDEvent_OnNotification> Added notification \"New Objective: {text}: \" [15] to queue. New queue size: 2, " +
        $"MissionId: [{mission}], ObjectiveId: [{objective}] [Team_CoreGameplayFeatures][Missions][Comms]";

    private static string[] TwoContracts() => new[]
    {
        Marker("2026-12-19T13:54:19.700Z", CovalexId, "Covalex_Hauling", "pickup_1f93_0"),
        Marker("2026-12-19T13:54:19.700Z", CovalexId, "Covalex_Hauling", "dropoff_1f93_0"),
        Accepted("2026-12-19T13:54:19.790Z", "Opportunity for Independent Cargo Hauler", CovalexId),
        Objective("2026-12-19T13:54:19.790Z", "Deliver 0/6 SCU of Medical Supplies to Spooner's Operations", CovalexId, "dropoff_1f93_0"),
        // Ling: markers and acceptance, but the game logged no objective text at all.
        Marker("2026-12-19T13:54:43.077Z", LingId, "LingFamilyHauling_Hauling", "pickup_6b98_0"),
        Marker("2026-12-19T13:54:43.078Z", LingId, "LingFamilyHauling_Hauling", "pickup_6b98_1"),
        Marker("2026-12-19T13:54:43.078Z", LingId, "LingFamilyHauling_Hauling", "dropoff_6b98_0"),
        Marker("2026-12-19T13:54:43.078Z", LingId, "LingFamilyHauling_Hauling", "pickup_6b98_0"),
        Accepted("2026-12-19T13:54:43.083Z", "Cargo Hauling Opportunity with Ling Hauling", LingId),
    };

    [Fact]
    public void Every_accepted_contract_reaches_the_hauling_page_even_without_objective_text()
    {
        using var rig = new Rig();
        rig.Feed(TwoContracts());

        var active = rig.Tracker.Active;
        Assert.Equal(2, active.Count);
        Assert.All(active, c => Assert.True(c.IsHaul));

        var covalex = active.Single(c => c.Id == CovalexId);
        Assert.True(covalex.HasRoutableCargo);
        Assert.Equal("Spooner's Operations", Assert.Single(covalex.Cargo).Destination);

        var ling = active.Single(c => c.Id == LingId);
        Assert.False(ling.HasRoutableCargo);
        Assert.Equal("LingFamilyHauling_Hauling", ling.Generator);
        Assert.Equal("2 pick-ups and 1 drop-off", ling.StopsText);
    }

    [Fact]
    public void Objective_markers_are_read_from_the_log()
    {
        using var rig = new Rig();
        var seen = new List<string>();
        rig.Bus.Subscribe(e => seen.Add(e.Type), _ => true);
        rig.Feed(Marker("2026-12-19T13:54:19.700Z", CovalexId, "Covalex_Hauling", "pickup_1f93_0"));
        Assert.Contains(EventTypes.ObjectiveMarker, seen);
    }

    [Fact]
    public void Identical_looking_drop_offs_with_different_objective_ids_stay_separate()
    {
        using var rig = new Rig();
        const string id = "23e06440-0000-0000-0000-000000000000";
        rig.Feed(
            Accepted("2026-11-17T03:03:49.000Z", "Rookie Hauler Needed for Large Shipment", id),
            Objective("2026-11-17T03:03:49.000Z", "Deliver 0/32 SCU of Hydrogen to Pyro System", id, "obj-a"),
            Objective("2026-11-17T03:03:49.000Z", "Deliver 0/32 SCU of Hydrogen to Pyro System", id, "obj-b"),
            Objective("2026-11-17T03:20:00.000Z", "Deliver 32/32 SCU of Hydrogen to Pyro System", id, "obj-a"));

        var lines = rig.Tracker.Active.Single().Cargo;
        Assert.Equal(2, lines.Count);
        Assert.Equal(64, lines.Sum(l => l.Scu));
        Assert.Equal(32, lines.Single(l => l.ObjectiveId == "obj-a").Delivered);
        Assert.Equal(0, lines.Single(l => l.ObjectiveId == "obj-b").Delivered);
    }

    [Fact]
    public void Objective_without_a_mission_id_goes_to_the_contract_the_game_last_logged()
    {
        using var rig = new Rig();
        rig.Feed(TwoContracts());
        // Covalex is logged again (newest contract is Ling), then a split line arrives with no MissionId.
        rig.Feed(Objective("2026-12-19T14:10:00.000Z", "Deliver 0/6 SCU of Medical Supplies to Spooner's Operations", CovalexId, "dropoff_1f93_0"),
                 "<2026-12-19T14:10:01.000Z> [Notice] <SHUDEvent_OnNotification> Added notification \"New Objective: Collect 6 SCU of Medical Supplies from Area18");

        var covalex = rig.Tracker.Active.Single(c => c.Id == CovalexId);
        Assert.Equal("Area18", Assert.Single(covalex.Cargo).Origin);
        Assert.Empty(rig.Tracker.Active.Single(c => c.Id == LingId).Cargo);
    }

    [Fact]
    public void Tracked_contract_telemetry_fills_in_the_missing_cargo()
    {
        using var rig = new Rig();
        rig.Feed(TwoContracts());

        rig.Tracker.ApplyTracked(new LiveContract("def-id", "Cargo Hauling Opportunity with Ling Hauling", "Ling Family Hauling",
            "Deliver 0/12 SCU of Souvenirs to Baijini Point", 0, 3, null));

        var ling = rig.Tracker.Active.Single(c => c.Id == LingId);
        Assert.True(ling.HasRoutableCargo);
        var line = Assert.Single(ling.Cargo);
        Assert.Equal(12, line.Scu);
        Assert.Equal("Baijini Point", line.Destination);

        // Both contracts are now planned together.
        var plan = new RoutePlanner(_ => null).Plan(rig.Tracker.ActiveCargo, null, 100);
        Assert.Contains(plan.Stops, s => s.Location == "Baijini Point");
        Assert.Contains(plan.Stops, s => s.Location == "Spooner's Operations");
    }

    [Fact]
    public void Completing_one_contract_leaves_the_others_in_the_plan()
    {
        using var rig = new Rig();
        rig.Feed(TwoContracts());
        rig.Tracker.ApplyTracked(new LiveContract("def-id", "Cargo Hauling Opportunity with Ling Hauling", "", "Deliver 0/12 SCU of Souvenirs to Baijini Point", 0, 3, null));
        rig.Feed($"<2026-12-19T14:30:00.000Z> [Notice] <SHUDEvent_OnNotification> Added notification \"Contract Complete: Opportunity for Independent Cargo Hauler: \" [20] to queue. New queue size: 1, MissionId: [{CovalexId}], ObjectiveId: [] [Team_CoreGameplayFeatures][Missions][Comms]");

        var active = Assert.Single(rig.Tracker.Active);
        Assert.Equal(LingId, active.Id);
        var plan = new RoutePlanner(_ => null).Plan(rig.Tracker.ActiveCargo, null, 100);
        Assert.Equal("Baijini Point", Assert.Single(plan.Stops).Location);
    }

    [Fact]
    public void Rescan_finds_missed_contracts_without_reviving_removed_or_finished_ones()
    {
        using var rig = new Rig();
        var file = Path.Combine(rig.Root, "Game.log");
        Directory.CreateDirectory(rig.Root);
        File.WriteAllLines(file, TwoContracts().Append(
            $"<2026-12-19T14:30:00.000Z> [Notice] <SHUDEvent_OnNotification> Added notification \"Contract Complete: Opportunity for Independent Cargo Hauler: \" [20] to queue. New queue size: 1, MissionId: [{CovalexId}], ObjectiveId: [] [Team_CoreGameplayFeatures][Missions][Comms]"));

        // First rescan: the app missed everything (e.g. it was closed).
        var r = rig.Tracker.Rescan(rig.Log.ReadEvents(new[] { file }, ContractTracker.Handles));
        Assert.Equal(2, r.ContractsAdded);
        var ling = Assert.Single(rig.Tracker.Active); // Covalex was completed in the same log
        Assert.Equal(LingId, ling.Id);
        Assert.Equal(3, ling.Markers.Count);

        // Remove it, rescan again: it stays removed, and nothing is doubled.
        rig.Tracker.Remove(ling);
        r = rig.Tracker.Rescan(rig.Log.ReadEvents(new[] { file }, ContractTracker.Handles));
        Assert.Equal(0, r.ContractsAdded);
        Assert.Empty(rig.Tracker.Active);
        Assert.DoesNotContain(rig.Tracker.All, c => c.Id == LingId);
    }
}
