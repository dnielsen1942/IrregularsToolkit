namespace Irregulars.Core.Events;

/// <summary>
/// Simple synchronous pub/sub hub. Handlers run on the publisher's thread;
/// UI code must marshal to the dispatcher itself.
/// </summary>
public sealed class EventBus
{
    private readonly object _gate = new();
    private List<Subscription> _subs = new();

    public event Action<Exception, TelemetryEvent>? HandlerFailed;

    public IDisposable Subscribe(Action<TelemetryEvent> handler, Func<TelemetryEvent, bool>? filter = null)
    {
        var sub = new Subscription(this, handler, filter);
        lock (_gate) _subs = new List<Subscription>(_subs) { sub };
        return sub;
    }

    public IDisposable Subscribe(string type, Action<TelemetryEvent> handler) =>
        Subscribe(handler, e => e.Type == type);

    public IDisposable Subscribe(IEnumerable<string> types, Action<TelemetryEvent> handler)
    {
        var set = new HashSet<string>(types);
        return Subscribe(handler, e => set.Contains(e.Type));
    }

    public void Publish(TelemetryEvent e)
    {
        List<Subscription> snapshot;
        lock (_gate) snapshot = _subs;
        foreach (var s in snapshot)
        {
            try
            {
                if (s.Filter is null || s.Filter(e)) s.Handler(e);
            }
            catch (Exception ex)
            {
                HandlerFailed?.Invoke(ex, e);
            }
        }
    }

    private void Remove(Subscription s)
    {
        lock (_gate)
        {
            var copy = new List<Subscription>(_subs);
            copy.Remove(s);
            _subs = copy;
        }
    }

    private sealed class Subscription(EventBus bus, Action<TelemetryEvent> handler, Func<TelemetryEvent, bool>? filter) : IDisposable
    {
        public Action<TelemetryEvent> Handler { get; } = handler;
        public Func<TelemetryEvent, bool>? Filter { get; } = filter;
        public void Dispose() => bus.Remove(this);
    }
}
