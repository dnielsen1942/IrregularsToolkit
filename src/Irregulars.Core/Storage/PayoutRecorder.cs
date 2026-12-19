using Irregulars.Core.Events;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.Storage;

/// <summary>
/// Adds contract rewards to the ledger. Game.log says a contract completed but not what it paid;
/// 5.0 live telemetry carries the wallet balance. When the balance goes up shortly after a
/// completion, and no shop purchase or commodity trade explains it, that rise is booked as the
/// contract's reward, described with the contract's title. Without live telemetry nothing is added.
/// </summary>
public sealed class PayoutRecorder : IDisposable
{
    /// <summary>How long after "contract complete" a balance rise still counts as its reward.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(90);
    /// <summary>A trade or purchase this close to the rise means the rise is that, not a reward.</summary>
    public static readonly TimeSpan TradeGuard = TimeSpan.FromSeconds(10);

    private readonly Database _db;
    private readonly IDisposable _sub;
    private readonly GameTelemetryClient? _live;
    private readonly object _gate = new();
    private readonly List<(string Title, string Id, DateTimeOffset At)> _waiting = new();
    private long? _balance;
    private DateTimeOffset _lastTrade = DateTimeOffset.MinValue;

    public PayoutRecorder(EventBus bus, Database db, GameTelemetryClient? live = null)
    {
        _db = db;
        _live = live;
        _sub = bus.Subscribe(OnEvent, e => e.Type is EventTypes.ContractCompleted or EventTypes.CommodityTrade or EventTypes.ShopPurchase);
        if (live is not null) live.Updated += OnLive;
    }

    /// <summary>Raised after a reward is written.</summary>
    public event Action? LedgerChanged;

    private void OnEvent(TelemetryEvent e)
    {
        lock (_gate)
        {
            if (e.Type == EventTypes.ContractCompleted)
            {
                // Only live events: a replayed old log has no matching wallet change.
                if (DateTimeOffset.Now - e.Timestamp > Window) return;
                _waiting.Add((e.Get("title"), e.Get("missionId"), DateTimeOffset.Now));
            }
            else _lastTrade = DateTimeOffset.Now;
        }
    }

    private void OnLive(LiveSnapshot snap)
    {
        if (snap.Player is not { } p || !snap.IsLive) return;
        Observe(p.Balance, DateTimeOffset.Now);
    }

    /// <summary>Feed a wallet reading. Public so it can be tested without a game connection.</summary>
    public void Observe(long balance, DateTimeOffset now)
    {
        LedgerEntry? entry = null;
        string? key = null;
        lock (_gate)
        {
            var previous = _balance;
            _balance = balance;
            _waiting.RemoveAll(w => now - w.At > Window);
            if (previous is not { } before || balance <= before || _waiting.Count == 0) return;
            if (now - _lastTrade < TradeGuard) return;

            var (title, id, at) = _waiting[0];
            _waiting.RemoveAt(0);
            entry = new LedgerEntry
            {
                Time = now,
                Kind = LedgerKind.Income,
                Amount = balance - before,
                Category = "Contract",
                Description = string.IsNullOrWhiteSpace(title) ? "Contract reward" : $"Contract reward: {title}",
                Source = "Telemetry"
            };
            key = $"payout|{id}|{title}|{at.ToUnixTimeSeconds()}";
        }
        if (_db.AddLedger(entry, key)) LedgerChanged?.Invoke();
    }

    public void Dispose()
    {
        _sub.Dispose();
        if (_live is not null) _live.Updated -= OnLive;
    }
}
