using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Telemetry;

namespace Irregulars.Core.Trading;

/// <summary>One buy or sell on a trade route you're flying.</summary>
public sealed class TradeRunStep
{
    public int Leg { get; set; }
    /// <summary>"Buy" or "Sell".</summary>
    public string Side { get; set; } = "Buy";
    public string Terminal { get; set; } = "";
    public string Commodity { get; set; } = "";
    public int Scu { get; set; }
    public double Price { get; set; }
    public int BoxLimit { get; set; } = 32;
    public bool Done { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
    /// <summary>"you" when ticked by hand, "Game.log" when a matching trade was seen.</summary>
    public string? DoneBy { get; set; }

    public double Total => Scu * Price;
}

/// <summary>A trade route you've started flying, step by step.</summary>
public sealed class TradeRun
{
    public DateTimeOffset Started { get; set; } = DateTimeOffset.Now;
    public double ExpectedProfit { get; set; }
    public List<TradeRunStep> Steps { get; set; } = new();

    public TradeRunStep? Current => Steps.FirstOrDefault(s => !s.Done);
    public int DoneCount => Steps.Count(s => s.Done);
    public bool Finished => Steps.Count > 0 && Steps.All(s => s.Done);
}

/// <summary>
/// Keeps the active trade run (saved to disk so it survives a restart) and ticks off the
/// current step when Game.log reports a matching commodity trade.
/// </summary>
public sealed class TradeRunStore : IDisposable
{
    private readonly string _path;
    private readonly IDisposable? _sub;
    private readonly object _gate = new();

    public TradeRunStore(AppPaths paths, EventBus? bus = null)
    {
        _path = Path.Combine(paths.Root, "trade_run.json");
        try { if (File.Exists(_path)) Current = Json.Read<TradeRun>(_path); }
        catch (Exception ex) { Log.Error("Couldn't read the saved trade run", ex); }
        if (bus is not null) _sub = bus.Subscribe(OnTrade, e => e.Type == EventTypes.CommodityTrade);
    }

    public TradeRun? Current { get; private set; }
    public event Action? Changed;

    public void Start(TradeRun run)
    {
        lock (_gate) Current = run;
        Save();
    }

    public void End()
    {
        lock (_gate) Current = null;
        Save();
    }

    /// <summary>Tick a step (and any earlier ones still open, since the route is done in order).</summary>
    public void Complete(TradeRunStep step, string by = "you")
    {
        lock (_gate)
        {
            if (Current is null) return;
            var idx = Current.Steps.IndexOf(step);
            if (idx < 0) return;
            for (var i = 0; i <= idx; i++)
                if (!Current.Steps[i].Done)
                {
                    Current.Steps[i].Done = true;
                    Current.Steps[i].DoneAt = DateTimeOffset.Now;
                    Current.Steps[i].DoneBy = by;
                }
        }
        Save();
    }

    /// <summary>Re-open the most recently ticked step.</summary>
    public void UndoLast()
    {
        lock (_gate)
        {
            var last = Current?.Steps.LastOrDefault(s => s.Done);
            if (last is null) return;
            last.Done = false;
            last.DoneAt = null;
            last.DoneBy = null;
        }
        Save();
    }

    private void OnTrade(TelemetryEvent e)
    {
        // Old log lines replayed at startup aren't progress on today's route.
        if (DateTimeOffset.Now - e.Timestamp > TimeSpan.FromMinutes(5)) return;
        var step = Current?.Current;
        if (step is null) return;
        var side = e.Get("side");
        var selling = side.Equals("Sell", StringComparison.OrdinalIgnoreCase) || (e.Raw?.Contains("SellRequest", StringComparison.Ordinal) ?? false);
        if (selling != step.Side.Equals("Sell", StringComparison.OrdinalIgnoreCase)) return;
        var commodity = e.Get("commodity");
        if (commodity.Length > 0 && Names.Normalize(commodity) != Names.Normalize(step.Commodity)) return;
        Complete(step, "Game.log");
    }

    private void Save()
    {
        try
        {
            if (Current is null) { if (File.Exists(_path)) File.Delete(_path); }
            else Json.Write(_path, Current);
        }
        catch (Exception ex) { Log.Error("Couldn't save the trade run", ex); }
        Changed?.Invoke();
    }

    public void Dispose() => _sub?.Dispose();
}
