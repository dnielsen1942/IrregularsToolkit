using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Irregulars.App.Controls;

/// <summary>A small "LABEL / value unit" block, the basic building piece of every page.</summary>
public sealed class Readout : StackPanel
{
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(Readout), new PropertyMetadata(""));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(object), typeof(Readout), new PropertyMetadata(null));

    public static readonly DependencyProperty UnitProperty =
        DependencyProperty.Register(nameof(Unit), typeof(string), typeof(Readout), new PropertyMetadata(""));

    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.Register(nameof(Tone), typeof(string), typeof(Readout), new PropertyMetadata(""));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(string), typeof(Readout), new PropertyMetadata("Large", OnSizeChanged));

    private readonly TextBlock _value;

    public Readout()
    {
        Margin = new Thickness(0, 0, 22, 6);
        var label = new TextBlock();
        label.SetResourceReference(StyleProperty, "Label");
        label.SetBinding(TextBlock.TextProperty, new Binding(nameof(Label)) { Source = this });

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _value = new TextBlock();
        _value.SetResourceReference(StyleProperty, "ValueLarge");
        _value.SetBinding(TextBlock.TextProperty, new Binding(nameof(Value)) { Source = this, TargetNullValue = "—" });
        _value.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Tone))
            { Source = this, Converter = new ToneToBrush() });

        var unit = new TextBlock { Margin = new Thickness(4, 0, 0, 2), VerticalAlignment = VerticalAlignment.Bottom };
        unit.SetResourceReference(StyleProperty, "Dim");
        unit.SetBinding(TextBlock.TextProperty, new Binding(nameof(Unit)) { Source = this });

        row.Children.Add(_value);
        row.Children.Add(unit);
        Children.Add(label);
        Children.Add(row);
    }

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public object? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string Tone { get => (string)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    /// <summary>"Normal", "Large" (default) or "Huge".</summary>
    public string Size { get => (string)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var r = (Readout)d;
        r._value.SetResourceReference(StyleProperty, e.NewValue switch
        {
            "Huge" => "ValueHuge",
            "Normal" => "Value",
            _ => "ValueLarge"
        });
    }
}
