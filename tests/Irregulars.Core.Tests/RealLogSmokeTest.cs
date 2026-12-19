using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;
using Xunit.Abstractions;

namespace Irregulars.Core.Tests;

/// <summary>
/// Opt-in: replays a real Game.log through the shipped rules and prints what was recognised.
/// Set IRREGULARS_SAMPLE_LOG to a log file path (e.g. one from StarCitizen\LIVE\logbackups),
/// then run: dotnet test --filter RealLogSmokeTest --logger "console;verbosity=detailed"
/// Useful after a game patch to see which rules stopped matching.
/// </summary>
public class RealLogSmokeTest(ITestOutputHelper output)
{
    [Fact]
    public void Replays_sample_log()
    {
        var path = Environment.GetEnvironmentVariable("IRREGULARS_SAMPLE_LOG");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        var set = Json.Read<LogRuleSet>(Path.Combine(AppContext.BaseDirectory, "data", "log_rules.json"))!;
        var engine = new LogRuleEngine();
        engine.Load(set);

        var counts = new Dictionary<string, int>();
        var examples = new Dictionary<string, string>();
        var lines = 0;
        foreach (var line in File.ReadLines(path))
        {
            lines++;
            foreach (var e in engine.Parse(line, true))
            {
                counts[e.Type] = counts.GetValueOrDefault(e.Type) + 1;
                examples.TryAdd(e.Type, e.Summary);
            }
        }

        output.WriteLine($"{lines} lines");
        foreach (var (type, n) in counts.OrderByDescending(kv => kv.Value))
            output.WriteLine($"{n,6}  {type,-22} e.g. {examples[type]}");

        Assert.NotEmpty(counts);
    }

    /// <summary>Same log, through the contract tracker: what the Hauling page would show after a rescan.</summary>
    [Fact]
    public void Rescans_contracts_from_sample_log()
    {
        var path = Environment.GetEnvironmentVariable("IRREGULARS_SAMPLE_LOG");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        var root = Path.Combine(Path.GetTempPath(), "irr-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root, Path.Combine(AppContext.BaseDirectory, "data"));
            var data = new DataFiles(paths);
            var bus = new EventBus();
            var log = new GameLogSource(bus, new Settings.SettingsStore(paths), data);
            var tracker = new Missions.ContractTracker(bus, paths, data);
            var r = tracker.Rescan(log.ReadEvents(new[] { path }, Missions.ContractTracker.Handles));
            output.WriteLine($"{r.EventsRead} contract events, {r.ContractsAdded} contracts, {r.LinesAdded} cargo lines");
            foreach (var c in tracker.All)
            {
                output.WriteLine($"- [{c.Status}] {c.Title} (haul: {c.IsHaul}, {c.StopsText ?? "no markers"})");
                foreach (var l in c.Cargo)
                    output.WriteLine($"    {l.Scu} SCU {l.Commodity}: {l.Origin ?? "(aboard)"} -> {l.Destination} (delivered {l.Delivered})");
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
