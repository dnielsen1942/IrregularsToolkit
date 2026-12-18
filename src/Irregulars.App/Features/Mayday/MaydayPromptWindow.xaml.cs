using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace Irregulars.App.Features.Mayday;

public partial class MaydayPromptWindow : Window
{
    /// <summary>"Dismiss" before sending, "Close" after.</summary>
    public static readonly IValueConverter DismissText = new DismissTextConverter();

    public MaydayPromptWindow()
    {
        InitializeComponent();
        // Closing with Alt+F4 counts as Dismiss.
        Closing += (_, _) =>
        {
            if (IsClosing) return;
            IsClosing = true;
            if (DataContext is MaydayPromptViewModel vm) vm.DismissCommand.Execute(null);
        };
    }

    /// <summary>True once closing has started, so Dismiss doesn't try to close it again.</summary>
    public bool IsClosing { get; private set; }

    public void CloseOnce()
    {
        if (IsClosing) return;
        IsClosing = true;
        Close();
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private sealed class DismissTextConverter : IValueConverter
    {
        public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? "Close" : "Dismiss";
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
    }
}
