using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Tests;

/// <summary>
/// Runs the shipped log_rules.json against sample lines shaped like real Game.log output.
/// When CIG changes a format, add the new line here and fix the rule until it passes.
/// </summary>
public class LogRuleTests
{
    private static readonly LogRuleEngine Engine = Load();

    private static LogRuleEngine Load()
    {
        var set = Json.Read<LogRuleSet>(Path.Combine(AppContext.BaseDirectory, "data", "log_rules.json"))!;
        var e = new LogRuleEngine();
        e.Load(set);
        return e;
    }

    private static TelemetryEvent Single(string line)
    {
        var events = Engine.Parse(line, false).ToList();
        Assert.Single(events);
        return events[0];
    }

    // Lines below are copied (with ids shortened) from real Game.log files, build 4.x, Nov 2026.

    [Fact]
    public void Parses_character_login()
    {
        var e = Single("<2026-12-15T04:52:23.970Z> [Notice] <AccountLoginCharacterStatus_Character> Character: createdAt 1794491673464 - updatedAt 1794491673871 - geid 203604417004 - accountId 449974 - name Some-Pilot - state STATE_CURRENT [Team_GameServices][Login]");
        Assert.Equal(EventTypes.CharacterLogin, e.Type);
        Assert.Equal("Some-Pilot", e.Get("handle"));
        Assert.Equal(2026, e.Timestamp.UtcDateTime.Year);
    }

    [Fact]
    public void Parses_vehicle_release_and_navigation()
    {
        var left = Single("<2026-11-19T03:50:54.245Z> [Notice] <Vehicle Control Flow> CVehicleMovementBase::ClearDriver: Local client node [203604417004] releasing control token for 'RSI_Zeus_CL_941526924313' [941526924313] [Team_CGP4][Vehicle]");
        Assert.Equal(EventTypes.VehicleExited, left.Type);
        Assert.Equal("RSI_Zeus_CL_941526924313", left.Get("vehicle"));

        var nav = Single("<2026-11-19T03:48:20.945Z> [Notice] <Failed to get starmap route data!> [ItemNavigation][CL][4808] | NOT AUTH | RSI_Zeus_CL_941526924313[941526924313]|CSCItemNavigation::GetStarmapRouteSegmentData|No Route loaded! [Team_CGP4][QuantumTravel]");
        Assert.Equal(EventTypes.VehicleActive, nav.Type);
        Assert.Equal("941526924313", nav.Get("vehicleId"));
        Assert.Equal("Zeus CL", Names.ShipDisplayName(nav.Get("vehicle")));
    }

    [Fact]
    public void Parses_quantum_target_and_arrival()
    {
        var t = Single("<2026-11-19T03:48:28.443Z> [Notice] <Player Selected Quantum Target - Local> [ItemNavigation][CL][4808] | NOT AUTH | RSI_Zeus_CL_941526924313[941526924313]|CSCItemNavigation::OnPlayerSelectedQuantumTarget|Player has selected point ObjectContainer_RestStop as target [Team_CGP4][QuantumTravel]");
        Assert.Equal(EventTypes.QuantumTargetSelected, t.Type);
        Assert.Equal("ObjectContainer_RestStop", t.Get("target"));

        var a = Single("<2026-11-19T03:49:25.748Z> [Notice] <Quantum Drive Arrived - Arrived at Final Destination> [ItemNavigation][CL][4808] | NOT AUTH | RSI_Zeus_CL_941526924313[941526924313]|CSCItemNavigation::OnQuantumDriveArrived|Quantum Drive has arrived at final destination [Team_CGP4][QuantumTravel]");
        Assert.Equal(EventTypes.QuantumArrived, a.Type);
    }

    [Fact]
    public void Parses_vehicle_destroyed()
    {
        var e = Single("<2026-11-19T04:23:45.141Z> [Notice] <Vehicle Destroyed> Vehicle 'VNCL_Blade_PU_AI_VAN_929073822745' [929073822745] class 'VNCL_Blade_PU_AI_VAN' (owner player [0], driver [0]) destroyed: reason [Combat] level [0] -> [2] flags [4066] killer 'PilotB' [204721232812] authority [0] [Team_CGP4][Vehicle]");
        Assert.Equal(EventTypes.VehicleDamaged, e.Type);
        Assert.Equal("PilotB", e.Get("cause"));
        Assert.Equal("Combat", e.Get("damageType"));
        Assert.Equal("2", e.Get("to"));
    }

    [Fact]
    public void Parses_shop_and_commodity_purchases()
    {
        var shop = Single("<2026-11-17T02:04:40.280Z> [Notice] <CEntityComponentShopUIProvider::SendShopBuyRequest> Sending SShopBuyRequest - playerId[203604417004] shopId[926484795608] shopName[SCShop_RefineryAdmin_ITEM] kioskId[926484795602] client_price[4250.000000] itemClassGUID[d6f1b600-353d-42d7-a592-450172889f00] itemName[Carryable_TBO_InventoryContainer_2SCU] quantity[1]  [Team_CoreGameplayFeatures][Shops][UI]");
        Assert.Equal(EventTypes.ShopPurchase, shop.Type);
        Assert.Equal("4250.000000", shop.Get("total"));
        Assert.Equal("Carryable_TBO_InventoryContainer_2SCU", shop.Get("item"));

        var cargo = Single("<2026-11-19T03:53:41.740Z> [Notice] <CEntityComponentCommodityUIProvider::SendCommodityBuyRequest> Sending SShopCommodityBuyRequest - playerId[203604417004] shopId[926408712288] shopName[SCShop_Admin_lt_base_g] kioskId[926408712284] price[971041.000000] shopPricePerCentiSCU[75.862503] resourceGUID[a0e6c4cf-face-4f52-a020-dfa869607901] autoLoading[0] quantity[12800.000000 cSCU] Cargo Box Data: boxSize[8.000000] | unit");
        Assert.Equal(EventTypes.CommodityTrade, cargo.Type);
        Assert.Equal("971041.000000", cargo.Get("total"));
        Assert.Equal("12800.000000", cargo.Get("cscu"));
    }

    [Fact]
    public void Counts_item_recovery_lines_as_player_death() =>
        Assert.Equal(EventTypes.PlayerDied, Single("<2026-11-17T04:10:08.155Z> [Notice] <Adding non kept item [CSCActorCorpseUtils::PopulateItemPortForItemRecoveryEntitlement]> Item 'body_01_noMagicPocket_933830371068 - Class(body_01_noMagicPocket) - Context(Streamable Runtime-spawned) - Socpak()', Recorded data is: Port Name 'Body_ItemPort' [Team_CoreGameplayFeatures][Unknown]").Type);

    [Fact]
    public void Parses_objective_split_across_lines()
    {
        var e = Single("<2026-11-19T04:18:27.608Z> [Notice] <SHUDEvent_OnNotification> Added notification \"Objective Complete: Go to QV Extraction Station");
        Assert.Equal(EventTypes.ObjectiveCompleted, e.Type);
        Assert.Equal("Go to QV Extraction Station", e.Get("text"));
    }

    [Fact]
    public void Legacy_actor_death_format_still_parses()
    {
        var e = Single("<2025-06-01T18:22:10.123Z> [Notice] <Actor Death> CActor::Kill: 'SomePilot' [200146295176] in zone 'ANVL_Arrow_9876543210' killed by 'OtherGuy' [200146295188] using 'KLWE_LaserRepeater_S3_123456' [Class KLWE_LaserRepeater_S3] with damage type 'Bullet' from direction x: 0.1, y: 0.2, z: 0.3 [Team_ActorTech][Actor]");
        Assert.Equal(EventTypes.ActorDeath, e.Type);
        Assert.Equal("OtherGuy", e.Get("killer"));
    }
    [Fact]
    public void Generic_notifications_fall_through()
    {
        var e = Single("<2025-06-01T18:05:01.000Z> [Notice] <SHUDEvent_OnNotification> Added notification \"Entered Armistice Zone: \" [7] to queue.");
        Assert.Equal(EventTypes.Notification, e.Type);
        Assert.Equal("Entered Armistice Zone", e.Get("text"));
    }

    [Fact]
    public void Parses_location_and_shard()
    {
        Assert.Equal("Stanton1_Lorville",
            Single("<2025-06-01T18:01:00.000Z> [Notice] <RequestLocationInventory> Player[SomePilot] requested inventory for Location[Stanton1_Lorville] [Team_CoreGameplayFeatures][Inventory]").Get("location"));
        Assert.Equal("e3c1363c-78f6-4c85-9179-3f8d5abb32d8",
            Single("<2026-11-19T18:33:47.225Z> [+] [CIG] {Join PU} [0] id[e3c1363c-78f6-4c85-9179-3f8d5abb32d8] status[1] port[64340]").Get("shard"));
    }

    [Fact]
    public void Ignores_unrelated_lines() =>
        Assert.Empty(Engine.Parse("<2025-06-01T18:01:00.000Z> [Notice] <Something Else> nothing interesting", false));
}
