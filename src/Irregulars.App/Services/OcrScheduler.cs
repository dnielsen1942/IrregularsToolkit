using System.Windows.Threading;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;

namespace Irregulars.App.Services;

/// <summary>How a feature keybind ended up after registering.</summary>
public enum KeyState { None, Registered, Covered, Duplicate, Failed, Invalid }

/// <summary>
/// Turns configured OCR regions into telemetry: reads them on a timer or hotkey and publishes
/// "OcrRead" events tagged with the region's purpose, which feature pages listen for.
/// Triggers: a region's own hotkey, a region's auto-read interval, a page's Read button, or a
/// feature keybind (Settings › Screen reading), which reads every region of that purpose. A feature
/// keybind is only used when the feature has no other trigger.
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
    private readonly Dictionary<string, (KeyState State, string Detail)> _featureKeys = new();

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

    /// <summary>Raised after hotkeys are (re)registered, so Settings can show each keybind's state.</summary>
    public event Action? KeysChanged;

    public (KeyState State, string Detail) FeatureKeyState(string purpose) =>
        _featureKeys.TryGetValue(purpose, out var s) ? s : (KeyState.None, "");

    public void Start()
    {
        RegisterHotkeys();
        _timer.Start();
    }

    /// <summary>Read every enabled region with this purpose right now.</summary>
    /// <summary>
    /// Read every enabled region of a feature. With offerSetup (a button press in the app, never a
    /// hotkey pressed in game), a feature with no screen area yet asks for one instead.
    /// </summary>
    public async Task TriggerAsync(string purpose, bool offerSetup = false)
    {
        if (offerSetup && !OcrFeatures.IsSetUp(purpose, _settings.Current.OcrRegions) && SetupNeeded is { } setup)
        {
            await setup(purpose);
            return;
        }
        foreach (var r in _settings.Current.OcrRegions.Where(r => r.Enabled && r.Purpose == purpose && r.Width > 0).ToList())
            await RunAsync(r);
    }

    /// <summary>Set by <see cref="OcrSetup"/>: runs the guided "drag a box" setup for a feature.</summary>
    public Func<string, Task>? SetupNeeded { get; set; }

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
        _featureKeys.Clear();
        var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // gesture -> who has it

        // Region hotkeys first: they're the existing triggers.
        foreach (var r in _settings.Current.OcrRegions.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Hotkey)))
        {
            var region = r;
            var gesture = OcrFeatures.NormalizeGesture(r.Hotkey);
            if (used.ContainsKey(gesture))
            {
                Log.Warn($"Hotkey '{r.Hotkey}' for region '{r.Name}' is already used by {used[gesture]}.");
                continue;
            }
            var reg = _hotkeys.Register(r.Hotkey, () => _ = RunAsync(region));
            if (reg is not null) { _hotkeyRegs.Add(reg); used[gesture] = $"region \"{r.Name}\""; }
            else Log.Warn($"Hotkey '{r.Hotkey}' for region '{r.Name}' couldn't be registered (invalid or in use).");
        }

        // Then one keybind per feature, only where the feature has no trigger already.
        foreach (var (purpose, raw) in _settings.Current.OcrFeatureKeys)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var existing = OcrFeatures.ExistingTrigger(purpose, _settings.Current.OcrRegions);
            if (existing is not null) { _featureKeys[purpose] = (KeyState.Covered, existing); continue; }
            if (!HotkeyService.TryParse(raw, out _, out _)) { _featureKeys[purpose] = (KeyState.Invalid, "Not a valid key combination"); continue; }
            var gesture = OcrFeatures.NormalizeGesture(raw);
            if (used.TryGetValue(gesture, out var who)) { _featureKeys[purpose] = (KeyState.Duplicate, $"Already used by {who}"); continue; }

            var p = purpose;
            var reg = _hotkeys.Register(raw, () => _ = TriggerAsync(p));
            if (reg is null)
            {
                _featureKeys[purpose] = (KeyState.Failed, "Another program already uses this combination");
                continue;
            }
            _hotkeyRegs.Add(reg);
            used[gesture] = OcrFeatures.All.FirstOrDefault(f => f.Purpose == purpose)?.Title ?? purpose;
            _featureKeys[purpose] = (KeyState.Registered, "Active");
        }
        KeysChanged?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var h in _hotkeyRegs) h.Dispose();
    }
}
