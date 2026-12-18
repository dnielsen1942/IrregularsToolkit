using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Irregulars.Core.Events;

namespace Irregulars.App.Modules;

/// <summary>
/// Base view model for feature pages: tracks subscriptions so they're released with the page,
/// and marshals updates onto the UI thread (telemetry arrives on background threads).
/// </summary>
public abstract class FeatureViewModel : ObservableObject, IDisposable
{
    private readonly List<IDisposable> _subs = new();
    private readonly List<Action> _cleanup = new();
    private bool _disposed;

    protected static Dispatcher Ui => Application.Current.Dispatcher;

    protected void Track(IDisposable d) => _subs.Add(d);

    protected void OnCleanup(Action a) => _cleanup.Add(a);

    /// <summary>Subscribe to bus events; the handler runs on the UI thread.</summary>
    protected void Listen(EventBus bus, Func<TelemetryEvent, bool> filter, Action<TelemetryEvent> handler) =>
        Track(bus.Subscribe(e => OnUi(() => handler(e)), filter));

    protected static void OnUi(Action a)
    {
        if (Ui.CheckAccess()) a();
        else Ui.BeginInvoke(a, DispatcherPriority.Background);
    }

    /// <summary>Coalesce bursts (e.g. a log replay) into a single refresh.</summary>
    protected Action Debounced(Action a, int ms = 150)
    {
        DispatcherTimer? t = null;
        return () => OnUi(() =>
        {
            t ??= new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background, (_, _) =>
            {
                t!.Stop();
                if (!_disposed) a();
            }, Ui);
            t.Stop();
            t.Start();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var s in _subs) s.Dispose();
        foreach (var c in _cleanup) c();
        _subs.Clear();
        GC.SuppressFinalize(this);
    }
}
