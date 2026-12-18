using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace Irregulars.App.Features.Settings;

public partial class LiveTelemetryPanel : UserControl
{
    public LiveTelemetryPanel()
    {
        InitializeComponent();
        if (System.ComponentModel.DesignerProperties.GetIsInDesignMode(this)) return;
        // Fresh view model per visit: its 1 s status timer only runs while the tab is open.
        Loaded += (_, _) => DataContext = ActivatorUtilities.CreateInstance<LiveTelemetryViewModel>(App.Services);
        Unloaded += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
}
