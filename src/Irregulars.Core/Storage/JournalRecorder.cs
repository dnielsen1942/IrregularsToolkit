using System.Globalization;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.Storage;

/// <summary>
/// Writes every telemetry event to the journal, and turns money-related events
/// (shop purchases, commodity trades) into ledger entries automatically.
/// Runs inserts on a background queue so the log tailer is never blocked by disk I/O.
/// </summary>
public sealed class JournalRecorder : IDisposable
{
    private readonly Database _db;
    private readonly System.Threading.Channels.Channel<TelemetryEvent> _queue =
        System.Threading.Channels.Channel.CreateUnbounded<TelemetryEvent>();
    private readonly IDisposable _sub;
    private readonly Task _worker;

    public JournalRecorder(EventBus bus, Database db)
    {
        _db = db;
        _sub = bus.Subscribe(e => _queue.Writer.TryWrite(e), e => e.Type is not (EventTypes.OcrRead or EventTypes.ObjectiveMarker));
        _worker = Task.Run(WorkAsync);
    }

    /// <summary>Raised (on a worker thread) after new rows are written.</summary>
    public event Action? Written;
    public event Action? LedgerChanged;

    private async Task WorkAsync()
    {
        var reader = _queue.Reader;
        while (await reader.WaitToReadAsync())
        {
            var wrote = false;
            var ledger = false;
            while (reader.TryRead(out var e))
            {
                try
                {
                    wrote |= _db.InsertEvent(e);
                    ledger |= ToLedger(e);
                }
                catch (Exception ex)
                {
                    Log.Error("Journal insert failed", ex);
                }
            }
            if (wrote) Written?.Invoke();
            if (ledger) LedgerChanged?.Invoke();
        }
    }

    private bool ToLedger(TelemetryEvent e)
    {
        string key = $"{e.Timestamp.ToUnixTimeMilliseconds()}|{e.Raw}";
        switch (e.Type)
        {
            case EventTypes.ShopPurchase when TryAmount(e, out var total):
                return _db.AddLedger(new LedgerEntry
                {
                    Time = e.Timestamp,
                    Kind = LedgerKind.Expense,
                    Amount = total,
                    Category = "Shopping",
                    Description = e.Summary.Length > 0 ? e.Summary : e.Get("item"),
                    Source = "Game.log"
                }, key);

            case EventTypes.CommodityTrade when TryAmount(e, out var total):
                var selling = e.Get("side").Equals("Sell", StringComparison.OrdinalIgnoreCase) ||
                              (e.Raw?.Contains("SellRequest", StringComparison.Ordinal) ?? false);
                return _db.AddLedger(new LedgerEntry
                {
                    Time = e.Timestamp,
                    Kind = selling ? LedgerKind.Income : LedgerKind.Expense,
                    Amount = total,
                    Category = "Trading",
                    Description = e.Summary,
                    Source = "Game.log"
                }, key);

            default:
                return false;
        }
    }

    /// <summary>Uses "total" if present, otherwise price × quantity.</summary>
    private static bool TryAmount(TelemetryEvent e, out decimal amount)
    {
        amount = 0;
        if (decimal.TryParse(e.Get("total"), NumberStyles.Number, CultureInfo.InvariantCulture, out amount) && amount > 0)
            return true;
        if (!decimal.TryParse(e.Get("price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price)) return false;
        decimal.TryParse(e.Get("quantity", "1"), NumberStyles.Number, CultureInfo.InvariantCulture, out var qty);
        amount = price * Math.Max(qty, 1);
        return amount > 0;
    }

    public void Dispose()
    {
        _sub.Dispose();
        _queue.Writer.TryComplete();
        try { _worker.Wait(2000); } catch { }
    }
}
