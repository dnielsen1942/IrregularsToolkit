namespace Irregulars.Core.Infrastructure;

/// <summary>
/// Loads the JSON data files that drive parsing and reference info (log rules, rock
/// signatures, cargo grids, ...). A copy in %APPDATA%\IrregularsToolkit\data overrides
/// the bundled default, and edits to either are picked up live.
/// </summary>
public sealed class DataFiles : IDisposable
{
    private readonly AppPaths _paths;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Dictionary<string, DateTime> _lastRaised = new();

    public DataFiles(AppPaths paths)
    {
        _paths = paths;
        foreach (var dir in new[] { paths.BundledData, paths.DataOverrides })
        {
            if (!Directory.Exists(dir)) continue;
            var w = new FileSystemWatcher(dir, "*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
            };
            w.Changed += OnFsEvent;
            w.Created += OnFsEvent;
            w.Renamed += (_, e) => Raise(e.Name);
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    /// <summary>Raised with the file name (e.g. "log_rules.json") when a data file changes.</summary>
    public event Action<string>? Changed;

    public string Resolve(string fileName)
    {
        var over = Path.Combine(_paths.DataOverrides, fileName);
        return File.Exists(over) ? over : Path.Combine(_paths.BundledData, fileName);
    }

    public T Load<T>(string fileName) where T : new()
    {
        var path = Resolve(fileName);
        if (!File.Exists(path)) return new T();
        // Retry briefly: editors often hold the file for a moment while saving.
        for (var i = 0; ; i++)
        {
            try { return Json.Read<T>(path) ?? new T(); }
            catch (IOException) when (i < 5) { Thread.Sleep(100); }
        }
    }

    /// <summary>Copies the bundled file into the override folder (if not already) and returns its path.</summary>
    public string EnsureOverride(string fileName)
    {
        var over = Path.Combine(_paths.DataOverrides, fileName);
        if (!File.Exists(over))
        {
            var bundled = Path.Combine(_paths.BundledData, fileName);
            if (File.Exists(bundled)) File.Copy(bundled, over);
        }
        return over;
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e) => Raise(e.Name);

    private void Raise(string? name)
    {
        if (name is null) return;
        lock (_lastRaised)
        {
            // FileSystemWatcher fires several times per save; collapse bursts.
            if (_lastRaised.TryGetValue(name, out var t) && DateTime.UtcNow - t < TimeSpan.FromMilliseconds(500)) return;
            _lastRaised[name] = DateTime.UtcNow;
        }
        Task.Delay(250).ContinueWith(_ => Changed?.Invoke(name));
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
    }
}
