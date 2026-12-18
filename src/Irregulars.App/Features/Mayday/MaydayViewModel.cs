using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.Core.Mayday;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.App.Features.Mayday;

public sealed partial class MaydayViewModel : FeatureViewModel
{
    private readonly MaydayService _service;
    private readonly SettingsStore _settings;
    private readonly GameTelemetryClient _live;
    private readonly GameState _state;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _timer;
    private bool _loading;

    public MaydayViewModel(MaydayService service, SettingsStore settings, GameTelemetryClient live, GameState state, HttpClient http)
    {
        _service = service;
        _settings = settings;
        _live = live;
        _state = state;
        _http = http;

        _loading = true;
        var m = settings.Current.Mayday;
        _autoPrompt = m.AutoPrompt;
        _webhookUrl = m.WebhookUrl;
        _pingMode = m.PingMode;
        _pingRoleId = m.PingRoleId;
        _copyScorg = m.CopyScorgCommand;
        _promptSound = m.PromptSound;
        _cooldownMinutes = m.CooldownMinutes;
        _snoozeMinutes = m.SnoozeMinutes;
        foreach (var r in m.Rules) Rules.Add(new RuleRow(r, Save));
        _loading = false;

        Action<LiveSnapshot> onLive = _ => OnUi(RefreshLive);
        _live.Updated += onLive;
        OnCleanup(() => _live.Updated -= onLive);

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RefreshCooldown(), Ui);
        _timer.Start();
        OnCleanup(_timer.Stop);

        RefreshLive();
        RefreshCooldown();
    }

    public IReadOnlyList<BeaconType> Types => BeaconType.All;
    public IReadOnlyList<string> PingModes { get; } = new[] { "everyone", "role", "none" };
    public ObservableCollection<RuleRow> Rules { get; } = new();
    public ObservableCollection<LiveLine> LiveLines { get; } = new();

    // ---- Live status ----
    [ObservableProperty] private string _liveStatus = "";
    [ObservableProperty] private string _liveTone = "dim";
    [ObservableProperty] private string _location = "";
    [ObservableProperty] private string _cooldown = "";

    // ---- Delivery ----
    [ObservableProperty] private bool _autoPrompt;
    [ObservableProperty] private string _webhookUrl;
    [ObservableProperty] private string _pingMode;
    [ObservableProperty] private string _pingRoleId;
    [ObservableProperty] private bool _copyScorg;
    [ObservableProperty] private bool _promptSound;
    [ObservableProperty] private int _cooldownMinutes;
    [ObservableProperty] private int _snoozeMinutes;
    [ObservableProperty] private string _webhookCheck = "";

    public bool WebhookLooksValid => DiscordMaydaySender.IsValidWebhook(WebhookUrl);

    partial void OnAutoPromptChanged(bool value) => Save();
    partial void OnWebhookUrlChanged(string value) { WebhookCheck = ""; OnPropertyChanged(nameof(WebhookLooksValid)); Save(); }
    partial void OnPingModeChanged(string value) => Save();
    partial void OnPingRoleIdChanged(string value) => Save();
    partial void OnCopyScorgChanged(bool value) => Save();
    partial void OnPromptSoundChanged(bool value) => Save();
    partial void OnCooldownMinutesChanged(int value) => Save();
    partial void OnSnoozeMinutesChanged(int value) => Save();

    private void Save()
    {
        if (_loading) return;
        var m = _settings.Current.Mayday;
        m.AutoPrompt = AutoPrompt;
        m.WebhookUrl = WebhookUrl.Trim();
        m.PingMode = PingMode;
        m.PingRoleId = PingRoleId.Trim();
        m.CopyScorgCommand = CopyScorg;
        m.PromptSound = PromptSound;
        m.CooldownMinutes = Math.Clamp(CooldownMinutes, 0, 120);
        m.SnoozeMinutes = Math.Clamp(SnoozeMinutes, 0, 60);
        _settings.Update("mayday");
    }

    [RelayCommand]
    private void SendManual(BeaconType? type) => _service.OpenManual(type?.Id ?? "general");

    /// <summary>Reads the webhook's info (name, channel) without posting anything.</summary>
    [RelayCommand]
    private async Task CheckWebhook()
    {
        if (!WebhookLooksValid) { WebhookCheck = "That isn't a Discord webhook URL (https://discord.com/api/webhooks/…)."; return; }
        WebhookCheck = "Checking…";
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(WebhookUrl.Trim()));
            var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : "?";
            WebhookCheck = $"OK: webhook \"{name}\" is live. Nothing was posted.";
        }
        catch (Exception ex)
        {
            WebhookCheck = $"Couldn't use that webhook: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ResetRules()
    {
        _settings.Current.Mayday.Rules = MaydayRule.Defaults();
        _settings.Update("mayday");
        Rules.Clear();
        foreach (var r in _settings.Current.Mayday.Rules) Rules.Add(new RuleRow(r, Save));
    }

    private void RefreshCooldown()
    {
        var left = _service.Monitor.CooldownLeft;
        Cooldown = left > TimeSpan.Zero ? $"Cooldown {left:m\\:ss}" : _service.Monitor.LastSent is { } t ? $"Last sent {t:HH:mm}" : "";
    }

    private void RefreshLive()
    {
        var s = _live.Current;
        (LiveStatus, LiveTone) = s.Status switch
        {
            Core.Telemetry.Live.LiveStatus.Live => ("Live telemetry connected", "good"),
            Core.Telemetry.Live.LiveStatus.Connected => ("Connected, waiting for the game to load in", "info"),
            Core.Telemetry.Live.LiveStatus.Unauthorized => ("Telemetry passphrase needed: Settings › Live telemetry", "bad"),
            Core.Telemetry.Live.LiveStatus.Off => ("Live telemetry is off in Settings; only Game.log triggers work", "warn"),
            _ => ("Game telemetry not running. Rules that need it wait until it is.", "dim")
        };
        Location = s.Player?.Location is { } l ? l.Full + (l.Jurisdiction is null ? "" : $"  ·  {l.Jurisdiction}") + (l.ArmisticeZone ? "  ·  Armistice" : "")
            : _state.LocationDisplay;

        LiveLines.Clear();
        foreach (var r in _settings.Current.Mayday.Rules.Where(r => !MaydayRule.IsEvent(r.Metric)).DistinctBy(r => r.Metric))
        {
            var v = MaydayMonitor.Read(r.Metric, s);
            var tripped = v is { } x && r.Enabled && (MaydayRule.IsAbove(r.Metric) ? x >= r.Threshold : x <= r.Threshold);
            LiveLines.Add(new LiveLine(MaydayMonitor.Label(r.Metric),
                v is null ? "—" : r.Metric == MaydayMetric.CrimeStat ? $"{v:0}" : $"{v:0}%",
                v is null ? "dim" : tripped ? "bad" : "normal"));
        }
    }
}

public sealed record LiveLine(string Name, string Value, string Tone);

/// <summary>One editable rule row; writes straight back into settings.</summary>
public sealed partial class RuleRow : ObservableObject
{
    private readonly MaydayRule _rule;
    private readonly Action _save;

    public RuleRow(MaydayRule rule, Action save)
    {
        _rule = rule;
        _save = save;
        _enabled = rule.Enabled;
        _threshold = rule.Threshold;
        _sustain = rule.SustainSeconds;
        _type = BeaconType.Get(rule.BeaconType);
    }

    public string Name => MaydayMonitor.Label(_rule.Metric);
    public bool HasThreshold => !MaydayRule.IsEvent(_rule.Metric);
    public string Comparison => MaydayRule.IsAbove(_rule.Metric) ? "at or above" : "at or below";
    public string Unit => _rule.Metric == MaydayMetric.CrimeStat ? "" : "%";
    public string Source => _rule.Metric switch
    {
        MaydayMetric.ShipDisabled => "Game.log",
        MaydayMetric.ShipHull or MaydayMetric.ShieldsAverage or MaydayMetric.ShieldFaceLowest or MaydayMetric.CrimeStat => "Telemetry 5.0",
        _ => "Telemetry"
    };

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private double _threshold;
    [ObservableProperty] private double _sustain;
    [ObservableProperty] private BeaconType _type;

    partial void OnEnabledChanged(bool value) { _rule.Enabled = value; _save(); }
    partial void OnThresholdChanged(double value) { _rule.Threshold = value; _save(); }
    partial void OnSustainChanged(double value) { _rule.SustainSeconds = Math.Max(0, value); _save(); }
    partial void OnTypeChanged(BeaconType value) { _rule.BeaconType = value.Id; _save(); }
}
