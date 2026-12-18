using System.Windows.Threading;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;

namespace Irregulars.App.Services;

/// <summary>
/// Turns configured OCR regions into telemetry: reads them on a timer or hotkey and publishes
/// "OcrRead" events tagged with the region's purpose, which feature pages listen for.
/// </summary>
public sealed class OcrScheduler : IDisposable
{
    private readonly OcrService _ocr;
    private readonly EventBus _bus;
    private readonly SettingsStore _settings;
    private readonly HotkeyService _hotkeys;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, DateTime> _lastRun = new();
    private readonly HashSet<string> _busy = new();
    private readonly List<IDisposable> _hotkeyRegs = new();

    public OcrScheduler(OcrService ocr, EventBus bus, SettingsStore settings, HotkeyService hotkeys)
    {
        _ocr = ocr;
        _bus = bus;
        _settings = settings;
        _hotkeys = hotkeys;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, Tick, Dispatcher.CurrentDispatcher);
        settings.Changed += area => { if (area == "ocr") RegisterHotkeys(); };
    }

    /// <summary>Last text read per region id, for previews.</summary>
    public Dictionary<string, string> LastText { get; } = new();

    public event Action<OcrRegion, string>? Read;

    public void Start()
    {
        RegisterHotkeys();
        _timer.Start();
    }

    /// <summary>Read every enabled region with this purpose right now.</summary>
    public async Task TriggerAsync(string purpose)
    {
        foreach (var r in _settings.Current.OcrRegions.Where(r => r.Enabled && r.Purpose == purpose).ToList())
            await RunAsync(r);
    }

    public async Task<string> RunAsync(OcrRegion region)
    {
        if (!_ocr.Available || region.Width <= 0 || region.Height <= 0) return "";
        if (!_busy.Add(region.Id)) return LastText.GetValueOrDefault(region.Id, "");
        try
        {
            var (text, img) = await _ocr.ReadRegionAsync(region);
            img.Dispose();
            _lastRun[region.Id] = DateTime.UtcNow;
            LastText[region.Id] = text;
            Read?.Invoke(region, text);
            _bus.Publish(TelemetryEvent.Create(EventTypes.OcrRead, EventCategory.Ocr, "OCR",
                new Dictionary<string, string>
                {
                    ["purpose"] = region.Purpose,
                    ["region"] = region.Name,
                    ["regionId"] = region.Id,
                    ["text"] = text
                }));
            return text;
        }
        catch (Exception ex)
        {
            Log.Warn($"OCR region '{region.Name}' failed: {ex.Message}");
            return "";
        }
        finally
        {
            _busy.Remove(region.Id);
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        foreach (var r in _settings.Current.OcrRegions)
        {
            if (!r.Enabled || r.IntervalMs <= 0) continue;
            if (_lastRun.TryGetValue(r.Id, out var last) && (now - last).TotalMilliseconds < r.IntervalMs) continue;
            _lastRun[r.Id] = now;
            _ = RunAsync(r);
        }
    }

    private void RegisterHotkeys()
    {
        foreach (var h in _hotkeyRegs) h.Dispose();
        _hotkeyRegs.Clear();
        foreach (var r in _settings.Current.OcrRegions.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Hotkey)))
        {
            var region = r;
            var reg = _hotkeys.Register(r.Hotkey, () => _ = RunAsync(region));
            if (reg is not null) _hotkeyRegs.Add(reg);
            else Log.Warn($"Hotkey '{r.Hotkey}' for region '{r.Name}' couldn't be registered (invalid or in use).");
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var h in _hotkeyRegs) h.Dispose();
    }
}
