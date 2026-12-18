using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Irregulars.Core.Events;
using Irregulars.Core.Settings;
using Irregulars.Core.Telemetry;

namespace Irregulars.App.Services;

/// <summary>
/// Picks up coordinates from the in-game `/showlocation` command, which copies
/// "Coordinates: x:… y:… z:…" to the clipboard.
/// </summary>
public sealed class ClipboardWatcher
{
    private readonly EventBus _bus;
    private readonly SettingsStore _settings;
    private readonly DispatcherTimer _timer;
    private string? _last;

    public ClipboardWatcher(EventBus bus, SettingsStore settings)
    {
        _bus = bus;
        _settings = settings;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, Tick, Dispatcher.CurrentDispatcher);
    }

    public void Start() => _timer.Start();

    private void Tick(object? sender, EventArgs e)
    {
        if (!_settings.Current.WatchClipboardForLocation) return;
        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch
        {
            return; // clipboard busy in another app
        }
        if (text == _last) return;
        _last = text;
        if (!ShowLocationParser.TryParse(text, out var x, out var y, out var z)) return;

        _bus.Publish(TelemetryEvent.Create(EventTypes.CoordinatesCaptured, EventCategory.Location, "Clipboard",
            new Dictionary<string, string>
            {
                ["x"] = x.ToString(CultureInfo.InvariantCulture),
                ["y"] = y.ToString(CultureInfo.InvariantCulture),
                ["z"] = z.ToString(CultureInfo.InvariantCulture)
            }, $"Coordinates captured ({x / 1000:N0}, {y / 1000:N0}, {z / 1000:N0} km)"));
    }
}
