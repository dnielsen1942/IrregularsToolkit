using Irregulars.Core.Events;
using Irregulars.Core.Mining;
using Irregulars.Core.Refinery;
using Irregulars.Core.Settings;

namespace Irregulars.Core.Tests;

public class MiningLoadoutAndRefineryTests
{
    // Shaped like the Star Citizen Wiki API v2 item lists, trimmed to what the catalog reads.
    private const string LasersJson = """
    { "data": [
      { "name": "Arbor MH1 Mining Laser", "size": 1, "type": "WeaponMining", "version": "4.10.3-LIVE.13165946",
        "mining_laser": { "laser_power": { "min": 189, "max": 1890 }, "module_slots": 1, "optimal_range": 60, "maximum_range": 180,
                          "modifier_map": { "resistance": 25, "laser_instability": -35 } },
        "description_data": [ { "name": "Mining Laser Power", "value": "189 - 1890" } ] },
      { "name": "Arbor MH1 Mining Laser", "size": 1, "type": "WeaponMining",
        "mining_laser": { "laser_power": { "min": 189, "max": 1890 }, "module_slots": 1 } },
      { "name": "Helix I Mining Laser", "size": 1, "type": "WeaponMining",
        "mining_laser": { "laser_power": { "min": 780, "max": 3900 }, "module_slots": 2, "optimal_range": 15, "maximum_range": 45,
                          "modifier_map": { "resistance": -30 } },
        "description_data": [ { "name": "Mining Laser Power", "value": "630 - 3150" } ] },
      { "name": "Arbor MH2 Mining Laser", "size": 2, "type": "WeaponMining",
        "mining_laser": { "laser_power": { "min": 480, "max": 2400 }, "module_slots": 2, "modifier_map": { "resistance": 25 } } },
      { "name": "mining_laser_gama_hyun_s1", "size": 1, "mining_laser": { "laser_power": { "max": 9999 } } },
      { "name": "Pyro RYT Multi-Tool Head", "size": 0, "mining_laser": { "laser_power": { "max": 100 } } }
    ] }
    """;

    private const string ModifiersJson = """
    { "data": [
      { "name": "Rieger-C3 Module", "type": "MiningModifier",
        "mining_modifier": { "type": "Passive", "power_modifier": 0.25, "modifier_map": { "optimal_charge_window_size": -1 } } },
      { "name": "Surge Module", "type": "MiningModifier",
        "mining_modifier": { "type": "Active", "charges": 7, "duration": 15, "power_modifier": 0.5, "modifier_map": { "resistance": -15 } } },
      { "name": "Mining Modules", "type": "MiningModifier", "mining_modifier": { "type": "Passive" } },
      { "name": "Sabir", "type": "Gadget", "mining_modifier": { "modifier_map": { "resistance": -50, "laser_instability": 15 } } }
    ] }
    """;

    private static MiningEquipmentCatalog Catalog(MiningEquipmentFile? file = null) =>
        new(file ?? new MiningEquipmentFile(), LasersJson, ModifiersJson);

    [Fact]
    public void Catalog_parses_heads_and_skips_junk()
    {
        var c = Catalog();
        Assert.Equal(new[] { "Arbor MH1 Mining Laser", "Helix I Mining Laser", "Arbor MH2 Mining Laser" }, c.Heads.Select(h => h.Name));
        var mh1 = c.Head("arbor mh1 mining laser")!; // case-insensitive lookup; the duplicate with more data wins
        Assert.Equal(1890, mh1.MaxPower);
        Assert.Equal(25, mh1.Modifiers[MiningStat.Resistance]);
        Assert.Equal("4.10.3-LIVE.13165946", c.GameVersion);
    }

    [Fact]
    public void Catalog_power_source_and_overrides()
    {
        Assert.Equal(3900, Catalog().Head("Helix I Mining Laser")!.MaxPower);
        Assert.Equal(3150, Catalog(new MiningEquipmentFile { PowerSource = "description" }).Head("Helix I Mining Laser")!.MaxPower);

        var file = new MiningEquipmentFile();
        file.Overrides["Helix I Mining Laser"] = new EquipmentOverride { MaxPower = 3500 };
        Assert.Equal(3500, Catalog(file).Head("Helix I Mining Laser")!.MaxPower);
    }

    [Fact]
    public void Catalog_splits_modules_and_gadgets()
    {
        var c = Catalog();
        Assert.Equal(2, c.Modules.Count); // the "Mining Modules" placeholder is dropped
        var surge = c.Module("Surge Module")!;
        Assert.True(surge.Active);
        Assert.Equal(7, surge.Uses);
        Assert.Single(c.Gadgets);
        Assert.Equal(-50, c.Gadget("Sabir")!.Modifiers[MiningStat.Resistance]);
    }

    [Fact]
    public void Required_power_follows_the_community_formula()
    {
        // 10,000 mass at 50% resistance: 10000 × 0.2 ÷ 0.5 = 4000 MW
        Assert.Equal(4000, BreakCalculator.RequiredPower(10000, 50, 1), 6);
        // A ×0.5 resistance multiplier halves the effective resistance to 25%: 2000 ÷ 0.75
        Assert.Equal(2000 / 0.75, BreakCalculator.RequiredPower(10000, 50, 0.5), 6);
        Assert.True(double.IsPositiveInfinity(BreakCalculator.RequiredPower(1000, 100, 1)));
    }

    [Fact]
    public void Resolve_applies_modules_and_only_engaged_actives()
    {
        var c = Catalog();
        var setup = new LaserSetup { Head = "Helix I Mining Laser", Modules = { "Rieger-C3 Module", "Surge Module" } };

        var idle = BreakCalculator.Resolve(setup, c);
        Assert.Equal(3900 * 1.25, idle.MaxPower, 6);            // passive counts, active doesn't
        Assert.Equal(0.7, idle.Mult(MiningStat.Resistance), 6); // head -30%

        setup.Engaged.Add("Surge Module");
        var engaged = BreakCalculator.Resolve(setup, c);
        Assert.Equal(3900 * 1.25 * 1.5, engaged.MaxPower, 6);
        Assert.Equal(0.7 * 0.85, engaged.Mult(MiningStat.Resistance), 6);
    }

    [Fact]
    public void Resolve_ignores_modules_beyond_the_heads_slots()
    {
        var setup = new LaserSetup { Head = "Arbor MH1 Mining Laser", Modules = { "Rieger-C3 Module", "Rieger-C3 Module" } };
        Assert.Equal(1890 * 1.25, BreakCalculator.Resolve(setup, Catalog()).MaxPower, 6); // MH1 has one slot
    }

    [Fact]
    public void Calculate_breakable_verdict_gadget_hint_and_fewest_lasers()
    {
        var c = Catalog();
        var mh2 = BreakCalculator.Resolve(new LaserSetup { Head = "Arbor MH2 Mining Laser" }, c); // 2400 MW, resistance ×1.25
        var lasers = new[] { mh2, mh2, mh2 };

        // 20,000 mass at 40%: each MH2 multiplies resistance by 1.25, so 40% × 1.25³ = 78.125% effective,
        // needing 4000 ÷ 0.21875 ≈ 18,286 MW; three MH2s give 7200.
        var r = BreakCalculator.Calculate(lasers, null, new RockInput(20000, 40), allGadgets: c.Gadgets);
        Assert.False(r.Breakable);
        Assert.Equal(78.125, r.EffectiveResistancePct, 6);
        Assert.Equal(4000 / 0.21875, r.RequiredPower, 6);
        Assert.Contains("Sabir", r.GadgetsThatWouldBreak); // ×0.5 → 39% effective → ≈ 6557 MW, within 7200
        Assert.Null(r.LasersNeeded);

        // A smaller rock: one MH2 is enough out of three.
        var small = BreakCalculator.Calculate(lasers, null, new RockInput(3000, 40));
        Assert.True(small.Breakable);
        Assert.Equal(1, small.LasersNeeded);
    }

    [Fact]
    public void Calculate_reports_when_actives_would_break_it()
    {
        var c = Catalog();
        var setup = new LaserSetup { Head = "Helix I Mining Laser", Modules = { "Surge Module" } };
        var off = new[] { BreakCalculator.Resolve(setup, c) };
        var on = new[] { BreakCalculator.Resolve(setup, c, engageAllActives: true) };
        // Helix alone: 3900 MW, resistance ×0.7. With Surge: 5850 MW, ×0.595.
        var r = BreakCalculator.Calculate(off, null, new RockInput(20000, 30), withActives: on);
        Assert.False(r.Breakable);
        Assert.True(r.WouldBreakWithActives);
    }

    // ---------------- Refinery ----------------

    [Theory]
    [InlineData("Time remaining: 02:15:30", 2, 15, 30)]
    [InlineData("Processing time 3h 20m", 3, 20, 0)]
    [InlineData("1d 2h", 26, 0, 0)]
    [InlineData("45m 10s", 0, 45, 10)]
    [InlineData("01:30", 1, 30, 0)]
    public void Refinery_durations(string text, int h, int m, int s) =>
        Assert.Equal(new TimeSpan(h, m, s), RefineryOcrParser.Duration(text));

    [Fact]
    public void Refinery_duration_none() => Assert.Null(RefineryOcrParser.Duration("Quantanium"));

    [Fact]
    public void Refinery_parser_reads_a_work_order()
    {
        const string text = """
            WORK ORDER
            Quantanium (Raw)      12.5 SCU
            Gold                  340 cSCU
            Inert Materials       20 SCU
            Method: Dinyx Solventation
            Total cost: 4,250 aUEC
            Processing time 6h 30m
            Time remaining 5h 10m
            """;
        var c = RefineryOcrParser.Parse(text, new[] { "Quantanium", "Gold", "Inert Materials" }, new[] { "Dinyx Solventation", "Cormack Method" });
        Assert.True(c.HasAnything);
        Assert.Equal(new[] { "Quantanium", "Gold", "Inert Materials" }, c.Ores.Select(o => o.Name));
        Assert.Equal(12.5, c.Ores[0].Scu);
        Assert.Equal(3.4, c.Ores[1].Scu!.Value, 6); // cSCU → SCU
        Assert.Equal("Dinyx Solventation", c.Method);
        Assert.Equal(4250, c.Cost);
        Assert.Equal(new TimeSpan(5, 10, 0), c.TimeLeft); // "remaining" beats processing time
        Assert.True(c.TimeIsRemaining);
    }

    [Fact]
    public void Refinery_jobs_survive_a_restart_and_alert_once()
    {
        var file = Path.Combine(Path.GetTempPath(), $"irr-refinery-{Guid.NewGuid():N}.json");
        try
        {
            var start = DateTimeOffset.UtcNow;
            var bus = new EventBus();
            var ready = new List<TelemetryEvent>();
            bus.Subscribe(EventTypes.RefineryJobReady, ready.Add);

            var store = new RefineryJobStore(file, bus, startTimer: false);
            store.Add(new RefineryJob { Location = "ARC-L1", StartedAt = start, ReadyAt = start.AddHours(2), Ores = { new RefineryOre { Name = "Gold", Scu = 3 } } });

            // "Close the app" and reopen: same absolute ready time comes back.
            var reopened = new RefineryJobStore(file, bus, startTimer: false);
            var job = Assert.Single(reopened.Jobs);
            Assert.Equal(start.AddHours(2), job.ReadyAt);
            Assert.Equal("ARC-L1", job.Location);

            reopened.CheckReady(start.AddHours(1));
            Assert.Empty(ready);
            reopened.CheckReady(start.AddHours(2).AddSeconds(1));
            reopened.CheckReady(start.AddHours(3));
            Assert.Single(ready); // once only

            // The "already alerted" flag is saved too, so a restart doesn't alert again.
            var again = new RefineryJobStore(file, bus, startTimer: false);
            again.CheckReady(start.AddHours(4));
            Assert.Single(ready);

            again.MarkCollected(job.Id);
            Assert.Empty(new RefineryJobStore(file, null, startTimer: false).Active);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ---------------- OCR feature keybinds ----------------

    [Fact]
    public void Existing_trigger_means_no_keybind_needed()
    {
        var regions = new List<OcrRegion>
        {
            new() { Purpose = "mining.scan", Enabled = true, Hotkey = "Ctrl+Alt+M" },
            new() { Purpose = "flight.speed", Enabled = true, IntervalMs = 500 },
            new() { Purpose = "salvage.scan", Enabled = false, Hotkey = "Ctrl+Alt+S" },
            new() { Purpose = "refinery.jobs", Enabled = true }
        };
        Assert.NotNull(OcrFeatures.ExistingTrigger("mining.scan", regions));
        Assert.NotNull(OcrFeatures.ExistingTrigger("flight.speed", regions));
        Assert.Null(OcrFeatures.ExistingTrigger("salvage.scan", regions)); // disabled regions don't count
        Assert.Null(OcrFeatures.ExistingTrigger("refinery.jobs", regions));
        Assert.Contains("refinery.jobs", OcrFeatures.Purposes);
    }

    [Theory]
    [InlineData("alt+ctrl+m", "Ctrl+Alt+M")]
    [InlineData(" Shift + Ctrl + F5 ", "Ctrl+Shift+F5")]
    [InlineData("", "")]
    public void Gestures_normalize(string input, string expected) => Assert.Equal(expected, OcrFeatures.NormalizeGesture(input));
}
