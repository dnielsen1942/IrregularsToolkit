using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Irregulars.App.Modules;
using Irregulars.Core.External;
using Irregulars.Core.Settings;

namespace Irregulars.App.Features.Settings;

/// <summary>One row in Settings › Data sources.</summary>
public sealed partial class DataSourceRow(IExternalDataSource source) : ObservableObject
{
    public IExternalDataSource Source { get; } = source;
    public string Id => Source.Id;
    public string Name => Source.Name;
    public string Provider => Source.Provider;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _tone = "dim";
    [ObservableProperty] private bool _busy;

    public void Refresh(string? busyId)
    {
        Busy = busyId == "*" || busyId == Id;
        if (Busy) { Status = "Updating…"; Tone = "dim"; return; }

        if (Source.Error is { } err) { Status = "Problem: " + err; Tone = "bad"; }
        else if (Source.FetchedAt is not { } at) { Status = "Not loaded yet"; Tone = "dim"; }
        else if (Source.Stale) { Status = $"Offline: using the copy saved {Ago(at)}"; Tone = "warn"; }
        else { Status = $"Updated {Ago(at)}"; Tone = "good"; }
    }

    internal static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d < TimeSpan.FromMinutes(1)) return "just now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} min ago";
        if (d < TimeSpan.FromDays(1)) return $"{(int)d.TotalHours} h ago";
        return $"on {t.LocalDateTime:MMM d, HH:mm}";
    }
}

/// <summary>Settings › Data sources: where outside data comes from, how fresh it is, and Update buttons.</summary>
public sealed partial class DataSourcesViewModel : FeatureViewModel
{
    private readonly DataRefresher _refresher;
    private readonly SettingsStore _settings;
    private readonly bool _loading;

    public DataSourcesViewModel(DataRefresher refresher, SettingsStore settings)
    {
        _refresher = refresher;
        _settings = settings;
        _loading = true;
        _refreshOnLaunch = settings.Current.ExternalData.RefreshOnLaunch;
        _loading = false;

        foreach (var s in refresher.Sources) Rows.Add(new DataSourceRow(s));
        Action onChange = () => OnUi(Refresh);
        refresher.Changed += onChange;
        OnCleanup(() => refresher.Changed -= onChange);
        Refresh();
    }

    public ObservableCollection<DataSourceRow> Rows { get; } = new();

    [ObservableProperty] private bool _refreshOnLaunch;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _summary = "";

    partial void OnRefreshOnLaunchChanged(bool value)
    {
        if (_loading) return;
        _settings.Current.ExternalData.RefreshOnLaunch = value;
        _settings.Update("external-data");
    }

    [RelayCommand] private Task UpdateAll() => _refresher.RefreshAllAsync(force: true);

    [RelayCommand] private Task UpdateOne(DataSourceRow? row) => row is null ? Task.CompletedTask : _refresher.RefreshAsync(row.Id);

    private void Refresh()
    {
        foreach (var r in Rows) r.Refresh(_refresher.Busy);
        Busy = _refresher.Busy is not null;
        Summary = Busy ? "Updating…"
            : _refresher.LastRun is { } t ? $"Last full update {DataSourceRow.Ago(t)}." : "";
    }
}
