using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;

namespace Irregulars.App.Features.Settings;

public partial class LiveFeedPanel : UserControl
{
    public LiveFeedPanel()
    {
        InitializeComponent();
        if (System.ComponentModel.DesignerProperties.GetIsInDesignMode(this)) return;
        Loaded += (_, _) => DataContext = ActivatorUtilities.CreateInstance<LiveFeedViewModel>(App.Services);
        Unloaded += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
}
