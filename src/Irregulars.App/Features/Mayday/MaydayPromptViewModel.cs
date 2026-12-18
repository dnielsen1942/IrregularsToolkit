using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Services;
using Irregulars.Core.Mayday;

namespace Irregulars.App.Features.Mayday;

/// <summary>The confirm-before-send prompt. Every field is editable; nothing is sent until Send.</summary>
public sealed partial class MaydayPromptViewModel : ObservableObject
{
    private readonly MaydayService _service;
    private readonly bool _auto;
    private readonly string _reason;
    private bool _sent;

    public MaydayPromptViewModel(MaydayService service, MaydayReport report, bool auto)
    {
        _service = service;
        _auto = auto;
        _reason = report.Reason;
        Load(report);
    }

    public event Action? CloseRequested;

    public IReadOnlyList<BeaconType> Types => BeaconType.All;

    public string Heading => _auto ? "Send a MAYDAY?" : "Send a MAYDAY";
    public string Trigger => _auto ? $"Triggered by: {_reason}" : "Manual MAYDAY";
    public bool IsAuto => _auto;

    [ObservableProperty] private BeaconType _selectedType = BeaconType.All[^1];
    [ObservableProperty] private string _handle = "";
    [ObservableProperty] private string _location = "";
    [ObservableProperty] private string _ship = "";
    [ObservableProperty] private string _condition = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _extra = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _done;

    private MaydayReport _report = new();

    private void Load(MaydayReport r)
    {
        _report = r;
        SelectedType = r.Beacon;
        Handle = r.Handle;
        Location = r.Location;
        Ship = r.Ship is null ? "" : r.Ship + (r.Seat is null ? "" : $" ({r.Seat})");
        Condition = r.Condition;
        Message = r.Message;
        var extra = new List<string>();
        if (r.Jurisdiction is not null) extra.Add($"Jurisdiction: {r.Jurisdiction}{(r.ArmisticeZone ? " (armistice)" : "")}");
        if (r.Activity is not null) extra.Add($"Activity: {r.Activity}");
        if (r.Contract is not null) extra.Add($"Contract: {r.Contract}");
        if (r.CrimeStat > 0) extra.Add($"CrimeStat: {r.CrimeStat}");
        if (r.Shard is not null) extra.Add($"Shard: {r.Shard}");
        Extra = string.Join("\n", extra);
    }

    partial void OnSelectedTypeChanged(BeaconType value)
    {
        // Keep the default text in step with the type unless the player has written their own.
        if (BeaconType.All.Any(b => Message.StartsWith(b.Description, StringComparison.Ordinal)))
            Message = value.Description + (_reason == "Manual" ? "" : $" ({_reason})");
    }

    private MaydayReport Collect()
    {
        _report.Type = SelectedType.Id;
        _report.Handle = Handle.Trim();
        _report.Location = Location.Trim();
        var ship = Ship.Trim();
        _report.Ship = ship.Length == 0 ? null : ship;
        _report.Seat = null; // already folded into the ship text
        _report.Condition = Condition.Trim();
        _report.Message = Message.Trim();
        _report.Time = DateTimeOffset.Now;
        return _report;
    }

    [RelayCommand]
    private void Refresh()
    {
        var msg = Message;
        Load(_service.Rebuild(SelectedType.Id, _reason));
        if (msg.Length > 0) Message = msg;
        Status = "Refreshed from live data.";
    }

    [RelayCommand]
    private async Task Send()
    {
        if (Busy || _sent) return;
        Busy = true;
        Status = "Sending…";
        var (ok, msg) = await _service.SendAsync(Collect());
        Busy = false;
        Status = msg;
        if (ok)
        {
            _sent = true;
            Done = true;
        }
    }

    [RelayCommand]
    private void CopyScorg()
    {
        MaydayService.CopyScorgCommand(Collect());
        Status = "Copied the SCORG /mayday command. Paste it in Discord to fire a SCORG beacon.";
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (!_sent) _service.Dismissed(_auto);
        CloseRequested?.Invoke();
    }
}
