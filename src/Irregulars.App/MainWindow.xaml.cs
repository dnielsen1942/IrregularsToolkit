using System.Windows;
using System.Windows.Interop;
using Irregulars.App.Services;
using Irregulars.Core.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Irregulars.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        var settings = App.Services.GetRequiredService<SettingsStore>();
        Width = settings.Current.WindowWidth;
        Height = settings.Current.WindowHeight;

        SourceInitialized += (_, _) =>
            App.Services.GetRequiredService<HotkeyService>().Attach(new WindowInteropHelper(this).Handle);

        StateChanged += (_, _) =>
            // A maximized borderless window overhangs the screen by the resize border; pad it back.
            Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);

        Closing += (_, _) =>
        {
            if (WindowState == WindowState.Normal)
            {
                settings.Current.WindowWidth = Width;
                settings.Current.WindowHeight = Height;
            }
        };
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
