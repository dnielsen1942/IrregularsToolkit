using Irregulars.Core.External;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;

namespace Irregulars.Core.Tests;

public class DataRefresherTests
{
    private sealed class FakeSource(string id, int order, List<string> calls, bool fail = false) : IExternalDataSource
    {
        public string Id => id;
        public string Name => id;
        public string Provider => "Test";
        public int Order => order;
        public DateTimeOffset? FetchedAt { get; private set; }
        public bool Stale => false;
        public string? Error { get; private set; }

        public async Task RefreshAsync(bool force, CancellationToken ct = default)
        {
            await Task.Yield();
            lock (calls) calls.Add($"{id}:{(force ? "force" : "cache")}");
            if (fail) { Error = "boom"; throw new InvalidOperationException("boom"); }
            FetchedAt = DateTimeOffset.Now;
        }
    }

    private static SettingsStore Settings(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "irr-data-" + Guid.NewGuid().ToString("N"));
        return new SettingsStore(new AppPaths(root, Path.Combine(AppContext.BaseDirectory, "data")));
    }

    [Fact]
    public async Task Refreshes_in_order_and_keeps_going_after_a_failure()
    {
        var calls = new List<string>();
        var settings = Settings(out var root);
        var r = new DataRefresher(new IExternalDataSource[]
        {
            new FakeSource("prices", 1, calls),
            new FakeSource("terminals", 0, calls, fail: true),
            new FakeSource("ships", 0, calls)
        }, settings);

        await r.RefreshAllAsync();

        Assert.Equal(3, calls.Count);
        Assert.Equal("prices:force", calls[^1]); // order 1 runs after both order-0 sources
        Assert.Null(r.Busy);
        Assert.NotNull(r.LastRun);
        Assert.Equal("boom", r.Sources.Single(s => s.Id == "terminals").Error);
        Assert.NotNull(r.Sources.Single(s => s.Id == "prices").FetchedAt);
        try { Directory.Delete(root, true); } catch { }
    }

    [Theory]
    [InlineData(true, "force")]
    [InlineData(false, "cache")]
    public async Task Launch_refresh_follows_the_setting(bool onLaunch, string expected)
    {
        var calls = new List<string>();
        var settings = Settings(out var root);
        settings.Current.ExternalData.RefreshOnLaunch = onLaunch;
        var r = new DataRefresher(new IExternalDataSource[] { new FakeSource("ships", 0, calls) }, settings);

        await r.StartupAsync();
        Assert.Equal($"ships:{expected}", Assert.Single(calls));

        await r.RefreshAsync("ships"); // the Update button always fetches fresh
        Assert.Equal("ships:force", calls[^1]);
        try { Directory.Delete(root, true); } catch { }
    }
}
