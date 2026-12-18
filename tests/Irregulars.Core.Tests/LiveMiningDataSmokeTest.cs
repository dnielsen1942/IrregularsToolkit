using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mining;
using Xunit.Abstractions;

namespace Irregulars.Core.Tests;

/// <summary>
/// Opt-in: parses the live Star Citizen Wiki mining equipment lists and prints what the planner would offer.
/// Set IRREGULARS_LIVE_MINING=1, then run:
///   dotnet test --filter LiveMiningDataSmokeTest --logger "console;verbosity=detailed"
/// Useful after a patch, to check the wiki's format still parses and the numbers look sane.
/// </summary>
public class LiveMiningDataSmokeTest(ITestOutputHelper output)
{
    [Fact]
    public async Task Parses_live_wiki_data()
    {
        if (Environment.GetEnvironmentVariable("IRREGULARS_LIVE_MINING") != "1") return;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("IrregularsToolkit-tests");
        var lasers = await http.GetStringAsync("https://api.star-citizen.wiki/api/v2/items?filter[type]=WeaponMining&page[size]=200");
        var mods = await http.GetStringAsync("https://api.star-citizen.wiki/api/v2/items?filter[category]=mining-modifiers&page[size]=200");

        var file = Json.Read<MiningEquipmentFile>(Path.Combine(AppContext.BaseDirectory, "data", "mining_equipment.json"))!;
        var c = new MiningEquipmentCatalog(file, lasers, mods);
        output.WriteLine($"Game data {c.GameVersion} · error: {c.Error ?? "none"}");
        foreach (var h in c.Heads)
            output.WriteLine($"  S{h.Size} {h.Name,-32} {h.MinPower,6:0}-{h.MaxPower,-6:0} MW (text {h.DescribedMaxPower?.ToString("0") ?? "-"}) slots {h.ModuleSlots} " +
                             string.Join(" ", h.Modifiers.Select(m => $"{m.Key}={m.Value:+0;-0}")));
        foreach (var m in c.Modules)
            output.WriteLine($"  {(m.Active ? "A" : "P")} {m.Name,-28} power {m.PowerModifier * 100:+0;-0}% " +
                             string.Join(" ", m.Modifiers.Select(x => $"{x.Key}={x.Value:+0;-0}")));
        foreach (var g in c.Gadgets)
            output.WriteLine($"  G {g.Name,-28} " + string.Join(" ", g.Modifiers.Select(x => $"{x.Key}={x.Value:+0;-0}")));

        Assert.Null(c.Error);
        Assert.NotEmpty(c.Heads);
        Assert.NotEmpty(c.Modules);
        Assert.NotEmpty(c.Gadgets);
        foreach (var ship in file.Ships.Where(s => s.DefaultHead is not null))
            Assert.True(c.Head(ship.DefaultHead) is not null, $"{ship.Name}'s default head \"{ship.DefaultHead}\" isn't in the wiki data");
    }
}
