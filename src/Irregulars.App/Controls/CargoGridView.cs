using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Irregulars.Core.Cargo;

namespace Irregulars.App.Controls;

/// <summary>
/// Draws a loading plan top-down: one diagram per grid layer, door at the bottom,
/// boxes coloured by the stop they're delivered at (stop 1 nearest the door).
/// </summary>
public sealed class CargoGridView : FrameworkElement
{
    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(
        nameof(Result), typeof(PackResult), typeof(CargoGridView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Color[] StopColors =
    {
        Color.FromRgb(0x7F, 0x9D, 0xB4), Color.FromRgb(0xC8, 0xA2, 0x5A), Color.FromRgb(0x86, 0xA9, 0x7E),
        Color.FromRgb(0xB0, 0x7F, 0xA6), Color.FromRgb(0xC7, 0x66, 0x5B), Color.FromRgb(0x8A, 0xA6, 0xA3),
        Color.FromRgb(0xA8, 0x8E, 0x6A), Color.FromRgb(0x7E, 0x86, 0xB8)
    };

    public PackResult? Result
    {
        get => (PackResult?)GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    public static Brush StopBrush(int stop)
    {
        var b = new SolidColorBrush(StopColors[Math.Abs(stop) % StopColors.Length]);
        b.Freeze();
        return b;
    }

    private const double Gap = 18, LabelH = 18, DoorH = 16;

    private double CellSize(double width)
    {
        if (Result is null || Result.Ship.Grids.Count == 0) return 0;
        // All layers of the widest grid sit side by side.
        var cols = Result.Ship.Grids.Max(g => g.Height * g.Width + (g.Height - 1) * 1.0);
        var byWidth = double.IsInfinity(width) ? 26 : (width - 4) / Math.Max(cols, 1);
        return Math.Clamp(byWidth, 8, 30);
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Result is null) return new Size(0, 0);
        var cell = CellSize(available.Width);
        var h = Result.Ship.Grids.Sum(g => LabelH + g.Length * cell + DoorH + Gap);
        var w = Result.Ship.Grids.Max(g => (g.Height * g.Width + (g.Height - 1)) * cell) + 4;
        return new Size(double.IsInfinity(available.Width) ? w : Math.Min(w, available.Width), h);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Result is null) return;
        var cell = CellSize(ActualWidth);
        var text = TryFindResource("Brush.Text") as Brush ?? Brushes.White;
        var dim = TryFindResource("Brush.TextDim") as Brush ?? Brushes.Gray;
        var line = new Pen(TryFindResource("Brush.Border") as Brush ?? Brushes.DimGray, 1);
        var floor = TryFindResource("Brush.Bg") as Brush ?? Brushes.Black;
        var font = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Consolas");
        var typeface = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        line.Freeze();

        FormattedText Text(string s, Brush b, double size) =>
            new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, b, dpi);

        double y = 0;
        for (var gi = 0; gi < Result.Ship.Grids.Count; gi++)
        {
            var g = Result.Ship.Grids[gi];
            dc.DrawText(Text($"{g.Name}  ({g.Width}×{g.Length}×{g.Height}, max {g.MaxBox} SCU box)", dim, 11), new Point(0, y));
            y += LabelH;

            for (var z = 0; z < g.Height; z++)
            {
                var ox = z * (g.Width + 1) * cell;
                // Floor cells; row 0 (door) is drawn at the bottom.
                for (var cx = 0; cx < g.Width; cx++)
                for (var cy = 0; cy < g.Length; cy++)
                    dc.DrawRectangle(floor, line, new Rect(ox + cx * cell, y + (g.Length - 1 - cy) * cell, cell, cell));

                foreach (var b in Result.Placed.Where(p => p.GridIndex == gi && z >= p.Z && z < p.Z + p.Dz))
                {
                    var r = new Rect(ox + b.X * cell + 1, y + (g.Length - b.Y - b.Dy) * cell + 1, b.Dx * cell - 2, b.Dy * cell - 2);
                    dc.DrawRectangle(StopBrush(b.Stop), null, r);
                    if (z == b.Z && r.Width > 14 && r.Height > 12)
                    {
                        var t = Text(b.Size.ToString(), Brushes.Black, Math.Min(11, cell * 0.45));
                        dc.DrawText(t, new Point(r.X + (r.Width - t.Width) / 2, r.Y + (r.Height - t.Height) / 2));
                    }
                }

                var lbl = Text(g.Height > 1 ? $"layer {z + 1} · door ▼" : "door ▼", dim, 10);
                dc.DrawText(lbl, new Point(ox, y + g.Length * cell + 2));
            }
            y += g.Length * cell + DoorH + Gap;
        }
    }
}
