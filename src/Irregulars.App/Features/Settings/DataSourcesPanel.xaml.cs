using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace Irregulars.App.Features.Settings;

public partial class DataSourcesPanel : UserControl
{
    public DataSourcesPanel()
    {
        InitializeComponent();
        if (System.ComponentModel.DesignerProperties.GetIsInDesignMode(this)) return;
        Loaded += (_, _) => DataContext = ActivatorUtilities.CreateInstance<DataSourcesViewModel>(App.Services);
        Unloaded += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
}
