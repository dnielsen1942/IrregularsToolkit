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
}
