using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.Core.Feed;
using Irregulars.Core.Settings;

namespace Irregulars.App.Features.Settings;

public sealed record FeedAddress(string Url, string Adapter);
public sealed record FeedDevice(string Address, string Since);

/// <summary>Settings › Companion feed: the on/off switch, address, access code and connected devices.</summary>
public sealed partial class LiveFeedViewModel : FeatureViewModel
{
    private readonly LiveFeedServer _server;
    private readonly SettingsStore _settings;
    private readonly bool _loading;

    public LiveFeedViewModel(LiveFeedServer server, SettingsStore settings)
    {
        _server = server;
        _settings = settings;
        _loading = true;
        var f = settings.Current.Feed;
        _enabled = f.Enabled;
        _port = f.Port.ToString();
        _loading = false;

        Action onStatus = () => OnUi(Refresh);
        server.StatusChanged += onStatus;
        OnCleanup(() => server.StatusChanged -= onStatus);
        Refresh();
    }

    public ObservableCollection<FeedAddress> Addresses { get; } = new();
    public ObservableCollection<FeedDevice> Devices { get; } = new();

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _port;
    [ObservableProperty] private bool _showCode;
    [ObservableProperty] private string _accessCode = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _tone = "dim";
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string _copied = "";

    public string MaskedCode => ShowCode ? AccessCode : "••••-••••-••••-••••";

    partial void OnShowCodeChanged(bool value) => OnPropertyChanged(nameof(MaskedCode));
    partial void OnAccessCodeChanged(string value) => OnPropertyChanged(nameof(MaskedCode));
    partial void OnEnabledChanged(bool value) => Save();

    partial void OnPortChanged(string value)
    {
        // Only restart for a usable port; the box keeps whatever is typed until then.
        if (int.TryParse(value, out var p) && p is >= 1024 and <= 65535 && p != _settings.Current.Feed.Port) Save();
    }

    private void Save()
    {
        if (_loading) return;
        var f = _settings.Current.Feed;
        f.Enabled = Enabled;
        if (int.TryParse(Port, out var p) && p is >= 1024 and <= 65535) f.Port = p;
        _settings.Update("feed"); // the server restarts or stops to match
    }

    [RelayCommand]
    private void CopyCode() => Copy(AccessCode, "Access code copied.");

    [RelayCommand]
    private void CopyAddress(string? url) => Copy(url, "Address copied.");

    [RelayCommand]
    private void RegenerateCode()
    {
        var ok = MessageBox.Show(
            "Make a new access code?\n\nDevices using the old one are disconnected and will need the new code.",
            "Companion feed", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        _server.RegenerateCode();
        ShowCode = true;
        Refresh();
    }

    private void Copy(string? text, string done)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); Copied = done; }
        catch { Copied = "Clipboard is busy; try again."; }
    }

    private void Refresh()
    {
        AccessCode = _settings.Current.Feed.AccessCode;
        Running = _server.State == FeedState.Running;
        (Status, Tone) = _server.State switch
        {
            FeedState.Running => (_server.Clients.Count switch
            {
                0 => $"On · port {_server.Port} · no devices connected",
                1 => $"On · port {_server.Port} · 1 device connected",
                var n => $"On · port {_server.Port} · {n} devices connected"
            }, "good"),
            FeedState.Starting => ("Starting…", "info"),
            FeedState.Error => (_server.Error ?? "Couldn't start", "bad"),
            _ => ("Off. Nothing is shared.", "dim")
        };

        Addresses.Clear();
        if (Running)
            foreach (var (address, adapter) in FeedAccess.LanAddresses())
                Addresses.Add(new FeedAddress($"http://{address}:{_server.Port}", adapter));

        Devices.Clear();
        foreach (var c in _server.Clients)
            Devices.Add(new FeedDevice(c.Address, $"since {c.Since.LocalDateTime:HH:mm}"));
    }
}
