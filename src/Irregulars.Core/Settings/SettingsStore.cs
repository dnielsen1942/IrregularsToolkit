using Irregulars.Core.Infrastructure;

namespace Irregulars.Core.Settings;

public sealed class SettingsStore
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();
    private Timer? _saveTimer;

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
        Current = Load();
    }

    public AppSettings Current { get; }

    /// <summary>Raised after a change is announced, with a hint of what changed ("theme", "modules", ...).</summary>
    public event Action<string>? Changed;

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_paths.SettingsFile))
                return Json.Read<AppSettings>(_paths.SettingsFile) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Settings file unreadable, using defaults", ex);
            try { File.Copy(_paths.SettingsFile, _paths.SettingsFile + ".bad", true); } catch { }
        }
        return new AppSettings();
    }

    /// <summary>Call after mutating <see cref="Current"/>. Saves (debounced) and notifies listeners.</summary>
    public void Update(string area)
    {
        lock (_gate)
        {
            _saveTimer?.Dispose();
            _saveTimer = new Timer(_ => SaveNow(), null, 400, Timeout.Infinite);
        }
        Changed?.Invoke(area);
    }

    public void SaveNow()
    {
        lock (_gate)
        {
            try { Json.Write(_paths.SettingsFile, Current); }
            catch (Exception ex) { Log.Error("Saving settings failed", ex); }
        }
    }
}
