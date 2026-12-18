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
