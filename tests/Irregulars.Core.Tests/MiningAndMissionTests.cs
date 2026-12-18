using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mining;
using Irregulars.Core.Missions;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Trading;

namespace Irregulars.Core.Tests;

public class MiningAndMissionTests
{
    private static SignatureClassifier Classifier() =>
        new(Json.Read<SignatureFile>(Path.Combine(AppContext.BaseDirectory, "data", "mining_signatures.json"))!);

    [Fact]
    public void Classifies_clusters_as_multiples()
    {
        var matches = Classifier().Classify(3400);
        Assert.Contains(matches, m => m.Entry.Name == "C-type asteroid" && m.Count == 2 && m.Error == 0);
    }

    [Fact]
    public void Classifies_salvage_panels()
    {
        var best = Classifier().Classify(6000).First(m => m.Entry.Method == "Salvage");
        Assert.Equal(3, best.Count);
    }

    [Fact]
    public void Unknown_signal_has_no_match() => Assert.Empty(Classifier().Classify(1234));

    [Fact]
    public void Parses_noisy_scan_text()
    {
        const string ocr = "GRANITE (ORE)\nMASS: 12,345\nRESISTANCE: 23%\nINSTABILITY: 12.5\nQuantainum 14.20%\nInert Materials 70.1 %\nCopper 3.5%";
        var scan = ScanParser.Parse(ocr, new[] { "Quantanium", "Copper", "Inert Materials" }, new[] { "Granite" });
        Assert.Equal(12345, scan.Mass);
        Assert.Equal(23, scan.Resistance);
        Assert.Equal(12.5, scan.Instability);
        Assert.Equal("Granite", scan.RockType);
        Assert.Contains(scan.Composition, c => c.Name == "Quantanium" && Math.Abs(c.Percent - 14.2) < 0.001);
        Assert.Contains(scan.Composition, c => c.Name == "Copper");
    }

    [Fact]
    public void Extracts_signal_from_text() => Assert.Equal(3400, ScanParser.ExtractSignal("RS 3,400"));

    [Fact]
    public void Reads_prices_from_terminal_capture()
    {
        const string ocr = "Laranite\n¤28.50/SCU\nAgricium   ¤ 25.1/SCU\nSomething else";
        var prices = TerminalOcrParser.Parse(ocr, new[] { "Laranite", "Agricium", "Gold" });
        Assert.Equal(28.5, prices.Single(p => p.Commodity == "Laranite").Price);
        Assert.Equal(25.1, prices.Single(p => p.Commodity == "Agricium").Price);
    }

    [Fact]
    public void Contract_tracker_builds_cargo_lines_from_objectives()
    {
        var root = Path.Combine(Path.GetTempPath(), "irr-test-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(root, Path.Combine(AppContext.BaseDirectory, "data"));
        using var data = new DataFiles(paths);
        var bus = new EventBus();
        var tracker = new ContractTracker(bus, paths, data);

        TelemetryEvent Ev(string type, params (string k, string v)[] f) =>
            new(type, EventCategory.Mission, DateTimeOffset.Now, f.ToDictionary(x => x.k, x => x.v), "test");

        bus.Publish(Ev(EventTypes.ContractAccepted, ("title", "Covalex Hauling"), ("missionId", "m1")));
        bus.Publish(Ev(EventTypes.ObjectiveAdded, ("text", "Collect Agricium from Port Tressler"), ("missionId", "m1")));
        bus.Publish(Ev(EventTypes.ObjectiveAdded, ("text", "Deliver 0/22 SCU of Agricium to Everus Harbor"), ("missionId", "m1")));
        bus.Publish(Ev(EventTypes.ObjectiveAdded, ("text", "Deliver 10/22 SCU of Agricium to Everus Harbor"), ("missionId", "m1")));

        var line = Assert.Single(tracker.ActiveCargo);
        Assert.Equal("Port Tressler", line.Origin);
        Assert.Equal("Everus Harbor", line.Destination);
        Assert.Equal(22, line.Scu);
        Assert.Equal(10, line.Delivered);
        Assert.Equal(2, tracker.Active.Single().Objectives.Count);

        bus.Publish(Ev(EventTypes.ContractCompleted, ("title", "Covalex Hauling"), ("missionId", "m1")));
        Assert.Empty(tracker.Active);
        try { Directory.Delete(root, true); } catch { }
    }

    [Theory]
    [InlineData("Coordinates: x:-18930539540.392 y:-2610158765.315 z:0.000", true)]
    [InlineData("hello", false)]
    public void Parses_showlocation(string text, bool ok) =>
        Assert.Equal(ok, ShowLocationParser.TryParse(text, out _, out _, out _));
}
