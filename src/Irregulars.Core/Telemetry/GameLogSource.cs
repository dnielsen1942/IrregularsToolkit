using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;

namespace Irregulars.Core.Telemetry;

/// <summary>Wires Game.log tailing + rule parsing into the event bus.</summary>
public sealed class GameLogSource : IDisposable
{
    public const string RulesFile = "log_rules.json";

    private readonly EventBus _bus;
    private readonly SettingsStore _settings;
    private readonly DataFiles _data;
    private readonly LogRuleEngine _engine = new();
    private LogTailer? _tailer;
    private long _lines, _events;

    public GameLogSource(EventBus bus, SettingsStore settings, DataFiles data)
    {
        _bus = bus;
        _settings = settings;
        _data = data;
        ReloadRules();
        _data.Changed += f => { if (f.Equals(RulesFile, StringComparison.OrdinalIgnoreCase)) ReloadRules(); };
    }

    public string? LogPath { get; private set; }
    public string Status { get; private set; } = "Not started";
    public long LinesRead => Interlocked.Read(ref _lines);
    public long EventsEmitted => Interlocked.Read(ref _events);
    public int RuleCount => _engine.RuleCount;

    public event Action? StatusChanged;

    public void ReloadRules()
    {
        try
        {
            _engine.Load(_data.Load<LogRuleSet>(RulesFile));
            Log.Info($"Loaded {_engine.RuleCount} log rules");
        }
        catch (Exception ex)
        {
            Log.Error("Could not load log rules", ex);
        }
        StatusChanged?.Invoke();
    }

    public void Start()
    {
        _tailer?.Dispose();
        var s = _settings.Current;
        LogPath = !string.IsNullOrWhiteSpace(s.GameLogPath) ? s.GameLogPath : GameLogLocator.Find(s.GameChannel);
        if (LogPath is null)
        {
            SetStatus("Game.log not found. Set its location in Settings.");
            return;
        }

        _tailer = new LogTailer(LogPath);
        _tailer.LineRead += OnLine;
        _tailer.FileReset += () =>
        {
            _bus.Publish(TelemetryEvent.Create(EventTypes.LogReset, EventCategory.System, "Game.log",
                summary: "New game session (Game.log recreated)"));
            SetStatus($"Watching {LogPath}");
        };
        _tailer.Faulted += ex => Log.Warn($"Log tailer: {ex.Message}");
        _tailer.Start(s.ReplayLogOnStart);
        SetStatus(File.Exists(LogPath) ? $"Watching {LogPath}" : $"Waiting for {LogPath}");
    }

    /// <summary>Parse a line with the current rules without publishing anything (for the rule tester).</summary>
    public List<TelemetryEvent> TestParse(string line) => _engine.Parse(line, false).ToList();

    /// <summary>
    /// Game.log plus the backups the game made in the last <paramref name="within"/> (oldest first), for a rescan.
    /// </summary>
    public IReadOnlyList<string> RecentLogFiles(TimeSpan within)
    {
        var files = new List<string>();
        if (LogPath is null) return files;
        var cutoff = DateTime.Now - within;
        var backups = Path.Combine(Path.GetDirectoryName(LogPath) ?? "", "logbackups");
        try
        {
            if (Directory.Exists(backups))
                files.AddRange(new DirectoryInfo(backups).EnumerateFiles("Game*.log")
                    .Where(f => f.LastWriteTime >= cutoff).OrderBy(f => f.LastWriteTime).Select(f => f.FullName));
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not list log backups: {ex.Message}");
        }
        if (File.Exists(LogPath)) files.Add(LogPath);
        return files;
    }

    /// <summary>
    /// Reads whole log files again with the current rules and returns the events that pass
    /// <paramref name="keep"/>, without publishing them. The file is opened shared, so the game can keep writing.
    /// </summary>
    public List<TelemetryEvent> ReadEvents(IEnumerable<string> files, Func<string, bool> keep)
    {
        var engine = new LogRuleEngine();
        engine.Load(_data.Load<LogRuleSet>(RulesFile));
        var list = new List<TelemetryEvent>();
        foreach (var file in files)
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                while (reader.ReadLine() is { } line)
                    foreach (var e in engine.Parse(line, true))
                        if (keep(e.Type)) list.Add(e);
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not read {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return list;
    }

    /// <summary>Feed a line by hand (tests, or pasting a log excerpt in the debug console).</summary>
    public void Inject(string line, bool replay = false) => OnLine(line, replay);

    private void OnLine(string line, bool replay)
    {
        Interlocked.Increment(ref _lines);
        foreach (var e in _engine.Parse(line, replay))
        {
            Interlocked.Increment(ref _events);
            _bus.Publish(e);
        }
    }

    private void SetStatus(string s)
    {
        Status = s;
        StatusChanged?.Invoke();
    }

    public void Dispose() => _tailer?.Dispose();
}
