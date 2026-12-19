using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Irregulars.App.Modules;
using Irregulars.App.Services;
using Irregulars.App.Shell;
using Irregulars.App.Theme;
using Irregulars.Core.Cargo;
using Irregulars.Core.Events;
using Irregulars.Core.Feed;
using Irregulars.Core.External;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Mayday;
using Irregulars.Core.Mining;
using Irregulars.Core.Refinery;
using Irregulars.Core.Missions;
using Irregulars.Core.Settings;
using Irregulars.Core.State;
using Irregulars.Core.Storage;
using Irregulars.Core.Telemetry;
using Irregulars.Core.Telemetry.Live;
using Irregulars.Core.Trading;
using Microsoft.Extensions.DependencyInjection;

namespace Irregulars.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    public static IServiceProvider Services => ((App)Current)._services!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var paths = new AppPaths();
        Log.Init(paths);
        Log.Info("Starting Irregulars Toolkit");

        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("Unhandled", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            Log.Error("Unobserved task", a.Exception);
            a.SetObserved();
        };

        _services = ConfigureServices(paths).BuildServiceProvider();

        _services.GetRequiredService<ThemeManager>().Apply();

        var bus = _services.GetRequiredService<EventBus>();
        bus.HandlerFailed += (ex, ev) => Log.Error($"Handler failed for {ev.Type}", ex);

        // Create the always-on services so they start listening before the log replays.
        _services.GetRequiredService<GameState>();
        _services.GetRequiredService<ContractTracker>();
        _services.GetRequiredService<JournalRecorder>();
        _services.GetRequiredService<PayoutRecorder>();
        _services.GetRequiredService<Irregulars.Core.Trading.TradeRunStore>();
        _services.GetRequiredService<ActiveShip>();

        // Live telemetry (5.0) feeds the game state; Game.log fills in what it doesn't cover.
        var live = _services.GetRequiredService<GameTelemetryClient>();
        var state = _services.GetRequiredService<GameState>();
        live.Updated += state.ApplyLive;
        // The tracked contract's objective fills in cargo Game.log didn't log (cheap: only acts when it changes).
        var tracker = _services.GetRequiredService<ContractTracker>();
        live.Updated += snap => tracker.ApplyTracked(snap.Player?.TrackedContract);
        _services.GetRequiredService<MaydayService>();

        // Refinery jobs are tracked even when the Refinery page is hidden or closed.
        _services.GetRequiredService<RefineryJobStore>();
        bus.Subscribe(EventTypes.RefineryJobReady, _ => Dispatcher.BeginInvoke(() =>
        {
            System.Media.SystemSounds.Asterisk.Play();
            if (MainWindow is { IsActive: false } w) FlashTaskbar(w);
        }));

        var window = new MainWindow { DataContext = _services.GetRequiredService<MainViewModel>() };
        MainWindow = window;
        window.Show();

        var log = _services.GetRequiredService<GameLogSource>();
        log.StatusChanged += () => live.SetGameFolder(Path.GetDirectoryName(log.LogPath));
        log.Start();
        live.SetGameFolder(Path.GetDirectoryName(log.LogPath));
        live.Start();
        _services.GetRequiredService<ClipboardWatcher>().Start();
        _services.GetRequiredService<OcrScheduler>().Start();
        _services.GetRequiredService<OcrSetup>();
        _ = LoadExternalDataAsync();

        // Optional companion feed (off unless turned on in Settings › Companion feed).
        _services.GetRequiredService<FeedSnapshotBuilder>().ModuleIds =
            _services.GetRequiredService<ModuleRegistry>().All.Select(m => m.Id).ToList();
        _ = _services.GetRequiredService<LiveFeedServer>().ApplyAsync();
    }

    private static IServiceCollection ConfigureServices(AppPaths paths)
    {
        var s = new ServiceCollection();
        s.AddSingleton(paths);
        s.AddSingleton<SettingsStore>();
        s.AddSingleton<DataFiles>();
        s.AddSingleton<EventBus>();
        s.AddSingleton<LocationNames>();
        s.AddSingleton<GameState>();
        s.AddSingleton<GameLogSource>();
        s.AddSingleton<ContractTracker>();
        s.AddSingleton<Database>();
        s.AddSingleton<JournalRecorder>();
        s.AddSingleton<PayoutRecorder>();
        s.AddSingleton<Irregulars.Core.Trading.TradeRunStore>();
        s.AddSingleton<HttpCache>();
        s.AddSingleton<UexClient>();
        s.AddSingleton<ShipCatalog>();
        s.AddSingleton<TerminalDirectory>();
        s.AddSingleton<PriceBook>();
        s.AddSingleton<ActiveShip>();
        s.AddSingleton<CargoGridLibrary>();
        s.AddSingleton<SignatureClassifier>();
        s.AddSingleton<MiningData>();
        s.AddSingleton<MiningEquipmentCatalog>();
        s.AddSingleton<RefineryJobStore>();

        // Outside data the app keeps a copy of. To swap a provider, register its replacement here
        // (see IExternalDataSource); Settings › Data sources and the Update buttons list whatever is registered.
        s.AddSingleton<IExternalDataSource, UexTerminalsSource>();
        s.AddSingleton<IExternalDataSource, UexShipsSource>();
        s.AddSingleton<IExternalDataSource, UexPricesSource>();
        s.AddSingleton<IExternalDataSource, WikiShipSpecsSource>();
        s.AddSingleton<IExternalDataSource, WikiMiningEquipmentSource>();
        s.AddSingleton<DataRefresher>();
        s.AddSingleton<GameTelemetryClient>();
        s.AddSingleton<MaydayMonitor>();
        s.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
        s.AddSingleton<DiscordMaydaySender>();
        s.AddSingleton<FeedSnapshotBuilder>();
        s.AddSingleton<LiveFeedServer>();

        s.AddSingleton<ThemeManager>();
        s.AddSingleton<HotkeyService>();
        s.AddSingleton<OcrService>();
        s.AddSingleton<OcrScheduler>();
        s.AddSingleton<OcrSetup>();
        s.AddSingleton<ClipboardWatcher>();
        s.AddSingleton<RsiProfileService>();
        s.AddSingleton<MaydayService>();
        s.AddSingleton<ModuleRegistry>();
        s.AddSingleton<MainViewModel>();
        return s;
    }

    private async Task LoadExternalDataAsync()
    {
        var sp = _services!;
        try
        {
            await sp.GetRequiredService<DataRefresher>().StartupAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Loading external data failed", ex);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    /// <summary>Flash the taskbar button until the window is brought forward.</summary>
    private static void FlashTaskbar(Window w)
    {
        var info = new FLASHWINFO
        {
            hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle,
            dwFlags = 0x2 | 0xC // FLASHW_TRAY | FLASHW_TIMERNOFG
        };
        info.cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(info);
        FlashWindowEx(ref info);
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI exception", e.Exception);
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nThe app will keep running. Details are in the log.",
            "Irregulars Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _services?.GetRequiredService<SettingsStore>().SaveNow();
            // Close companion connections cleanly; don't let a stuck socket hold up exit.
            _services?.GetRequiredService<LiveFeedServer>().Dispose();
            _services?.GetRequiredService<RefineryJobStore>().Dispose();
            _services?.GetRequiredService<ModuleRegistry>().ReleaseAll();
            _services?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown", ex);
        }
        base.OnExit(e);
    }
}
