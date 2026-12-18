using System.Media;
using System.Windows;
using Irregulars.App.Features.Mayday;
using Irregulars.Core.Events;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mayday;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.App.Services;

/// <summary>
/// Owns the MAYDAY prompt window. Auto prompts come from <see cref="MaydayMonitor"/>; the manual
/// button calls <see cref="OpenManual"/>. In both cases nothing is sent until the player clicks Send.
/// </summary>
public sealed class MaydayService
{
    private readonly MaydayMonitor _monitor;
    private readonly DiscordMaydaySender _sender;
    private readonly SettingsStore _settings;
    private readonly GameState _state;
    private readonly GameTelemetryClient _live;
    private readonly EventBus _bus;
    private MaydayPromptWindow? _window;

    public MaydayService(MaydayMonitor monitor, DiscordMaydaySender sender, SettingsStore settings,
        GameState state, GameTelemetryClient live, EventBus bus)
    {
        _monitor = monitor;
        _sender = sender;
        _settings = settings;
        _state = state;
        _live = live;
        _bus = bus;
        monitor.PromptRequested += p => Application.Current.Dispatcher.BeginInvoke(() => ShowAuto(p));
    }

    public MaydayMonitor Monitor => _monitor;

    private bool ModuleOn => _settings.Current.IsModuleEnabled("mayday");

    private void ShowAuto(MaydayPrompt p)
    {
        if (!ModuleOn) return;
        if (_window is { IsVisible: true }) return; // already asking
        Log.Info($"MAYDAY prompt: {p.Reason}");
        Show(new MaydayPromptViewModel(this, p.Report, auto: true));
        if (_settings.Current.Mayday.PromptSound) SystemSounds.Exclamation.Play();
    }

    public void OpenManual(string type = "general")
    {
        if (_window is { IsVisible: true }) { _window.Activate(); return; }
        Show(new MaydayPromptViewModel(this, MaydayReport.Build(_state, _live.Current, type, "Manual"), auto: false));
    }

    /// <summary>Re-reads telemetry into the prompt's fields (Refresh button).</summary>
    public MaydayReport Rebuild(string type, string reason) => MaydayReport.Build(_state, _live.Current, type, reason);

    private void Show(MaydayPromptViewModel vm)
    {
        _window = new MaydayPromptWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        var window = _window;
        vm.CloseRequested += () => window.CloseOnce();
        _window.Show();
        _window.Activate();
    }

    public void Dismissed(bool auto)
    {
        if (auto) _monitor.Snooze();
    }

    /// <summary>The only path that sends. Called from the prompt's Send button.</summary>
    public async Task<(bool Ok, string Message)> SendAsync(MaydayReport report)
    {
        var s = _settings.Current.Mayday;
        if (_monitor.CooldownLeft > TimeSpan.Zero)
            return (false, $"Cooldown: you can send another MAYDAY in {_monitor.CooldownLeft:m\\:ss}.");

        var (ok, msg) = await _sender.SendAsync(report, s);
        if (!ok) return (false, msg);

        _bus.Publish(TelemetryEvent.Create(EventTypes.MaydaySent, EventCategory.Combat, "MAYDAY",
            new Dictionary<string, string>
            {
                ["type"] = report.Type,
                ["location"] = report.Location,
                ["reason"] = report.Reason
            }, $"MAYDAY sent ({report.Beacon.Label}) near {report.ShortLocation}"));

        if (s.CopyScorgCommand)
        {
            CopyScorgCommand(report);
            msg += " The SCORG /mayday command is on your clipboard if you want a site beacon too.";
        }
        return (true, msg);
    }

    public static void CopyScorgCommand(MaydayReport report)
    {
        try { Clipboard.SetText(report.ScorgCommand()); }
        catch (Exception ex) { Log.Warn($"Clipboard busy: {ex.Message}"); }
    }
}
