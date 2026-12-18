using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.Core.Settings;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.App.Features.Settings;

/// <summary>Connection settings and status for the game's live telemetry.</summary>
public sealed partial class LiveTelemetryViewModel : FeatureViewModel
{
    private readonly GameTelemetryClient _client;
    private readonly SettingsStore _settings;
    private bool _loading = true;

    public LiveTelemetryViewModel(GameTelemetryClient client, SettingsStore settings)
    {
        _client = client;
        _settings = settings;
        var t = settings.Current.LiveTelemetry;
        _enabled = t.Enabled;
        _passphrase = t.Passphrase;
        _port = t.Port == 0 ? "" : t.Port.ToString();
        _loading = false;

        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Refresh(), Ui);
        timer.Start();
        OnCleanup(timer.Stop);
        Refresh();
    }

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _passphrase;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _tone = "dim";
    [ObservableProperty] private string _detail = "";

    partial void OnEnabledChanged(bool value) => Save();
    partial void OnPassphraseChanged(string value) => Save();
    partial void OnPortChanged(string value) => Save();

    private void Save()
    {
        if (_loading) return;
        var t = _settings.Current.LiveTelemetry;
        t.Enabled = Enabled;
        t.Passphrase = Passphrase.Trim();
        t.Port = int.TryParse(Port, out var p) && p is >= 1024 and <= 65535 ? p : 0;
        _settings.Update("telemetry");
    }

    [RelayCommand]
    private void Reconnect() => _client.Reconnect();

    private void Refresh()
    {
        var s = _client.Current;
        (Status, Tone) = s.Status switch
        {
            LiveStatus.Live => ("Live", "good"),
            LiveStatus.Connected => ("Connected, waiting for frames (load into the game)", "info"),
            LiveStatus.Unauthorized => ("Passphrase missing or wrong", "bad"),
            LiveStatus.Off => ("Off", "dim"),
            _ => ("Not connected (game closed, or Game Telemetry is off in the game's options)", "warn")
        };
        Detail = $"127.0.0.1:{_client.Port} · {_client.FramesReceived:N0} frames" +
                 (_client.PassphraseSource is { } src ? $" · passphrase from {src}" : "") +
                 (s.Game is { } g ? $" · game: {g.State}" + (g.ShardName is { } sh ? $" · shard {sh}" : "") : "");
    }
}
