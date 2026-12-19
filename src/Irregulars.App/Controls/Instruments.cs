using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Irregulars.App.Theme;

namespace Irregulars.App.Controls;

/// <summary>
/// Base for the drawn instruments (gauges, shield display, lamps). Colours come from the
/// theme, so they follow Settings › Appearance; they repaint when the theme changes.
/// </summary>
public abstract class Instrument : FrameworkElement
{
    protected Instrument()
    {
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeManager.Applied += Repaint;
        Unloaded += (_, _) => ThemeManager.Applied -= Repaint;
    }

    private void Repaint() => Dispatcher.BeginInvoke(InvalidateVisual);

    protected static Brush Res(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    protected static Brush Faded(Brush b, byte alpha)
    {
        if (b is not SolidColorBrush s) return b;
        var c = new SolidColorBrush(Color.FromArgb(alpha, s.Color.R, s.Color.G, s.Color.B));
        c.Freeze();
        return c;
    }

    protected static double ResDouble(string key, double fallback) =>
        Application.Current?.TryFindResource(key) is double d ? d : fallback;

    protected FormattedText Text(string s, double size, Brush brush, bool mono = false, bool bold = false)
    {
        var family = Application.Current?.TryFindResource(mono ? "Font.Mono" : "Font.Ui") as FontFamily ?? new FontFamily("Segoe UI");
        return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    protected void DrawCentered(DrawingContext dc, FormattedText t, Point centre) =>
        dc.DrawText(t, new Point(centre.X - t.Width / 2, centre.Y - t.Height / 2));

    /// <summary>"good" / "warn" / "bad" for a percentage where low is bad.</summary>
    public static string ToneFor(double? pct, double warnBelow = 50, double badBelow = 25) =>
        pct is null ? "dim" : pct <= badBelow ? "bad" : pct <= warnBelow ? "warn" : "good";

    protected static Brush ToneBrush(string tone) => tone switch
    {
        "good" => Res("Brush.Good"),
        "warn" => Res("Brush.Warn"),
        "bad" => Res("Brush.Bad"),
        "info" => Res("Brush.Info"),
        "accent" => Res("Brush.Accent"),
        _ => Res("Brush.TextDim")
    };

    protected static PathGeometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var fig = new PathFigure { StartPoint = P(startDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(startDeg + sweepDeg), new Size(r, r), 0, Math.Abs(sweepDeg) > 180,
            sweepDeg >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
        var g = new PathGeometry();
        g.Figures.Add(fig);
        return g;
    }

    protected static FrameworkPropertyMetadataOptions Render => FrameworkPropertyMetadataOptions.AffectsRender;
}

/// <summary>A 270° dial: value in the middle, label underneath, coloured by tone.</summary>
public sealed class ArcGauge : Instrument
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double?), typeof(ArcGauge), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(ArcGauge), new FrameworkPropertyMetadata(100.0, Render));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(ArcGauge), new FrameworkPropertyMetadata("", Render));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(ArcGauge), new FrameworkPropertyMetadata("%", Render));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(string), typeof(ArcGauge), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(nameof(Format), typeof(string), typeof(ArcGauge), new FrameworkPropertyMetadata("0", Render));
    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(nameof(Caption), typeof(string), typeof(ArcGauge), new FrameworkPropertyMetadata(null, Render));

    public ArcGauge() { Width = 120; Height = 112; }

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    /// <summary>Colour; when empty a percentage tone (low = bad) is used.</summary>
    public string? Tone { get => (string?)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public string Format { get => (string)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }
    /// <summary>Small text under the value, e.g. "of 220 m/s".</summary>
    public string? Caption { get => (string?)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var r = Math.Min(w, h - 16) / 2 - 6;
        if (r <= 4) return;
        var c = new Point(w / 2, r + 6);
        var thick = Math.Max(5, r * 0.16);

        var track = new Pen(Res("Brush.Border"), thick) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        dc.DrawGeometry(null, track, Arc(c, r, 135, 270));

        var max = Maximum <= 0 ? 100 : Maximum;
        var tone = string.IsNullOrEmpty(Tone) ? ToneFor(Value is { } v0 ? v0 / max * 100 : null) : Tone!;
        var brush = ToneBrush(tone);
        if (Value is { } v)
        {
            var frac = Math.Clamp(v / max, 0, 1);
            if (frac > 0.002)
                dc.DrawGeometry(null, new Pen(brush, thick) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }, Arc(c, r, 135, 270 * frac));
        }
        // Tick marks every 10%.
        var tick = new Pen(Res("Brush.Bg"), 1.5);
        for (var i = 1; i < 10; i++)
        {
            var a = (135 + 27 * i) * Math.PI / 180;
            dc.DrawLine(tick, new Point(c.X + (r - thick / 2) * Math.Cos(a), c.Y + (r - thick / 2) * Math.Sin(a)),
                new Point(c.X + (r + thick / 2) * Math.Cos(a), c.Y + (r + thick / 2) * Math.Sin(a)));
        }

        var fontSize = ResDouble("Font.Size", 13);
        var valueText = Value is { } vv ? vv.ToString(Format, CultureInfo.CurrentCulture) : "—";
        var big = Text(valueText, Math.Max(fontSize * 1.5, r * 0.42), Value is null ? Res("Brush.TextDim") : brush, mono: true, bold: true);
        DrawCentered(dc, big, new Point(c.X, c.Y - (Caption is null ? 0 : 6)));
        if (!string.IsNullOrEmpty(Unit) && Value is not null)
        {
            var unit = Text(Unit, fontSize * 0.85, Res("Brush.TextDim"));
            dc.DrawText(unit, new Point(c.X - unit.Width / 2, c.Y + big.Height / 2 - 4 - (Caption is null ? 0 : 6)));
        }
        if (Caption is { Length: > 0 } cap)
        {
            var ct = Text(cap, fontSize * 0.8, Res("Brush.TextDim"));
            dc.DrawText(ct, new Point(c.X - ct.Width / 2, c.Y + r * 0.45));
        }
        var label = Text(Label.ToUpperInvariant(), fontSize * 0.8, Res("Brush.TextDim"));
        dc.DrawText(label, new Point(c.X - label.Width / 2, h - label.Height));
    }
}

/// <summary>A labelled horizontal or vertical bar with a fill and optional marker.</summary>
public sealed class BarGauge : Instrument
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double?), typeof(BarGauge), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(BarGauge), new FrameworkPropertyMetadata(100.0, Render));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(BarGauge), new FrameworkPropertyMetadata("", Render));
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(BarGauge), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(string), typeof(BarGauge), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty VerticalProperty = DependencyProperty.Register(nameof(Vertical), typeof(bool), typeof(BarGauge), new FrameworkPropertyMetadata(false, Render));
    public static readonly DependencyProperty HighIsBadProperty = DependencyProperty.Register(nameof(HighIsBad), typeof(bool), typeof(BarGauge), new FrameworkPropertyMetadata(false, Render));
    public static readonly DependencyProperty MarkerProperty = DependencyProperty.Register(nameof(Marker), typeof(double?), typeof(BarGauge), new FrameworkPropertyMetadata(null, Render));

    public BarGauge() { Height = 34; MinWidth = 120; }

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    /// <summary>Text shown on the right; defaults to the value as a percentage.</summary>
    public string? ValueText { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? Tone { get => (string?)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public bool Vertical { get => (bool)GetValue(VerticalProperty); set => SetValue(VerticalProperty, value); }
    /// <summary>For loads and instability: a full bar is bad rather than good.</summary>
    public bool HighIsBad { get => (bool)GetValue(HighIsBadProperty); set => SetValue(HighIsBadProperty, value); }
    /// <summary>A thin line at this value (e.g. a limit).</summary>
    public double? Marker { get => (double?)GetValue(MarkerProperty); set => SetValue(MarkerProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var fontSize = ResDouble("Font.Size", 13);
        var max = Maximum <= 0 ? 100 : Maximum;
        var pct = Value is { } v ? v / max * 100 : (double?)null;
        var tone = !string.IsNullOrEmpty(Tone) ? Tone!
            : HighIsBad ? (pct is null ? "dim" : pct >= 100 ? "bad" : pct >= 80 ? "warn" : "good")
            : ToneFor(pct);
        var brush = ToneBrush(tone);
        var text = !string.IsNullOrEmpty(ValueText) ? ValueText! : pct is { } p ? $"{p:0}%" : "—";

        if (!Vertical)
        {
            var label = Text(Label.ToUpperInvariant(), fontSize * 0.8, Res("Brush.TextDim"));
            var val = Text(text, fontSize, Value is null ? Res("Brush.TextDim") : brush, mono: true, bold: true);
            dc.DrawText(label, new Point(0, 0));
            dc.DrawText(val, new Point(w - val.Width, Math.Max(0, label.Height - val.Height)));
            var barTop = Math.Max(label.Height, val.Height) + 3;
            var barH = Math.Max(4, h - barTop);
            var rect = new Rect(0, barTop, w, barH);
            dc.DrawRectangle(Faded(Res("Brush.Border"), 0xB0), null, rect);
            if (pct is { } pp)
                dc.DrawRectangle(brush, null, new Rect(0, barTop, w * Math.Clamp(pp / 100, 0, 1), barH));
            if (Marker is { } m)
            {
                var x = w * Math.Clamp(m / max, 0, 1);
                dc.DrawLine(new Pen(Res("Brush.Text"), 2), new Point(x, barTop - 2), new Point(x, barTop + barH + 2));
            }
        }
        else
        {
            var label = Text(Label.ToUpperInvariant(), fontSize * 0.8, Res("Brush.TextDim"));
            var val = Text(text, fontSize * 0.95, Value is null ? Res("Brush.TextDim") : brush, mono: true, bold: true);
            var barW = Math.Min(28, w * 0.5);
            var top = val.Height + 4;
            var bottom = h - label.Height - 4;
            var rect = new Rect((w - barW) / 2, top, barW, Math.Max(4, bottom - top));
            dc.DrawText(val, new Point((w - val.Width) / 2, 0));
            dc.DrawRectangle(Faded(Res("Brush.Border"), 0xB0), null, rect);
            if (pct is { } pp)
            {
                var fh = rect.Height * Math.Clamp(pp / 100, 0, 1);
                dc.DrawRectangle(brush, null, new Rect(rect.X, rect.Bottom - fh, rect.Width, fh));
            }
            // quarter ticks
            var tick = new Pen(Res("Brush.Bg"), 1);
            for (var i = 1; i < 4; i++)
            {
                var y = rect.Bottom - rect.Height * i / 4;
                dc.DrawLine(tick, new Point(rect.X, y), new Point(rect.Right, y));
            }
            dc.DrawText(label, new Point((w - label.Width) / 2, h - label.Height));
        }
    }
}

/// <summary>
/// Top-down ship outline with the four shield faces as arcs around it and hull in the middle.
/// Missing faces (ships without a face split) show the overall shield level on every side.
/// </summary>
public sealed class ShieldDisplay : Instrument
{
    public static readonly DependencyProperty FrontProperty = DependencyProperty.Register(nameof(Front), typeof(double?), typeof(ShieldDisplay), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty BackProperty = DependencyProperty.Register(nameof(Back), typeof(double?), typeof(ShieldDisplay), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty LeftProperty = DependencyProperty.Register(nameof(Left), typeof(double?), typeof(ShieldDisplay), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty RightProperty = DependencyProperty.Register(nameof(Right), typeof(double?), typeof(ShieldDisplay), new FrameworkPropertyMetadata(null, Render));
    public static readonly DependencyProperty HullProperty = DependencyProperty.Register(nameof(Hull), typeof(double?), typeof(ShieldDisplay), new FrameworkPropertyMetadata(null, Render));

    public ShieldDisplay() { Width = 220; Height = 230; }

    public double? Front { get => (double?)GetValue(FrontProperty); set => SetValue(FrontProperty, value); }
    public double? Back { get => (double?)GetValue(BackProperty); set => SetValue(BackProperty, value); }
    public double? Left { get => (double?)GetValue(LeftProperty); set => SetValue(LeftProperty, value); }
    public double? Right { get => (double?)GetValue(RightProperty); set => SetValue(RightProperty, value); }
    public double? Hull { get => (double?)GetValue(HullProperty); set => SetValue(HullProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var fontSize = ResDouble("Font.Size", 13);
        var c = new Point(w / 2, h / 2);
        var r = Math.Min(w, h) / 2 - 18;
        if (r < 20) return;
        var thick = Math.Max(6, r * 0.11);

        // Faces: front at the top. Each covers 80° with a gap.
        void Face(double? pct, double centreDeg, string name)
        {
            var track = new Pen(Res("Brush.Border"), thick);
            dc.DrawGeometry(null, track, Arc(c, r, centreDeg - 40, 80));
            if (pct is { } p)
            {
                var brush = ToneBrush(ToneFor(p, 50, 20));
                // Brightness shows the level: a full face is solid, a weak one faint.
                var alpha = (byte)Math.Clamp(70 + p / 100 * 185, 70, 255);
                if (p > 0.5) dc.DrawGeometry(null, new Pen(Faded(brush, alpha), thick), Arc(c, r, centreDeg - 40, 80));
                var lbl = Text($"{p:0}", fontSize * 0.9, brush, mono: true, bold: true);
                var a = centreDeg * Math.PI / 180;
                var lr = r + thick / 2 + 9;
                DrawCentered(dc, lbl, new Point(c.X + lr * Math.Cos(a), c.Y + lr * Math.Sin(a)));
            }
        }
        Face(Front, -90, "F");
        Face(Right, 0, "R");
        Face(Back, 90, "B");
        Face(Left, 180, "L");

        // Ship silhouette: a pointed hull with swept wings, filled by hull integrity.
        var s = r * 0.62;
        var hull = new StreamGeometry();
        using (var g = hull.Open())
        {
            g.BeginFigure(new Point(c.X, c.Y - s), true, true);
            g.LineTo(new Point(c.X + s * 0.18, c.Y - s * 0.35), true, false);
            g.LineTo(new Point(c.X + s * 0.75, c.Y + s * 0.35), true, false);
            g.LineTo(new Point(c.X + s * 0.75, c.Y + s * 0.55), true, false);
            g.LineTo(new Point(c.X + s * 0.22, c.Y + s * 0.45), true, false);
            g.LineTo(new Point(c.X + s * 0.28, c.Y + s * 0.85), true, false);
            g.LineTo(new Point(c.X - s * 0.28, c.Y + s * 0.85), true, false);
            g.LineTo(new Point(c.X - s * 0.22, c.Y + s * 0.45), true, false);
            g.LineTo(new Point(c.X - s * 0.75, c.Y + s * 0.55), true, false);
            g.LineTo(new Point(c.X - s * 0.75, c.Y + s * 0.35), true, false);
            g.LineTo(new Point(c.X - s * 0.18, c.Y - s * 0.35), true, false);
        }
        hull.Freeze();
        var hullTone = Hull is null ? "dim" : ToneFor(Hull, 60, 25);
        dc.DrawGeometry(Faded(ToneBrush(hullTone), 0x40), new Pen(ToneBrush(hullTone), 1.5), hull);

        var ht = Text(Hull is { } hv ? $"{hv:0}%" : "—", fontSize * 1.25, Hull is null ? Res("Brush.TextDim") : ToneBrush(hullTone), mono: true, bold: true);
        DrawCentered(dc, ht, new Point(c.X, c.Y + s * 0.12));
        var hl = Text("HULL", fontSize * 0.7, Res("Brush.TextDim"));
        DrawCentered(dc, hl, new Point(c.X, c.Y + s * 0.12 + ht.Height * 0.75));
    }
}

/// <summary>An annunciator lamp: label in a box that lights up by state.</summary>
public sealed class Lamp : Instrument
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(Lamp), new FrameworkPropertyMetadata("", Render));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State), typeof(string), typeof(Lamp), new FrameworkPropertyMetadata("off", Render));

    public Lamp() { Height = 30; MinWidth = 86; Margin = new Thickness(0, 0, 6, 6); }

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    /// <summary>off (dark), on (lit neutral), good, info, warn (amber), bad (red, master caution).</summary>
    public string State { get => (string)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        var t = Text(Label.ToUpperInvariant(), ResDouble("Font.Size", 13) * 0.8, Brushes.Black, bold: true);
        return new Size(Math.Max(MinWidth, t.Width + 20), Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1);
        var state = (State ?? "off").ToLowerInvariant();
        Brush fill, text, border;
        switch (state)
        {
            case "bad" or "warn" or "good" or "info":
                var tb = ToneBrush(state);
                var solid = state is "bad" or "warn";
                fill = solid ? tb : Faded(tb, 0x38);
                text = solid ? Res("Brush.Bg") : tb;
                border = tb;
                break;
            case "on":
                fill = Res("Brush.PanelAlt");
                text = Res("Brush.Text");
                border = Res("Brush.TextDim");
                break;
            default:
                fill = Res("Brush.Bg");
                text = Faded(Res("Brush.TextDim"), 0x80);
                border = Res("Brush.Border");
                break;
        }
        dc.DrawRoundedRectangle(fill, new Pen(border, 1), rect, 2, 2);
        var t = Text(Label.ToUpperInvariant(), ResDouble("Font.Size", 13) * 0.8, text, bold: true);
        DrawCentered(dc, t, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
    }
}

/// <summary>A compass strip with the heading in the middle.</summary>
public sealed class HeadingTape : Instrument
{
    public static readonly DependencyProperty HeadingProperty = DependencyProperty.Register(nameof(Heading), typeof(double?), typeof(HeadingTape), new FrameworkPropertyMetadata(null, Render));

    public HeadingTape() { Height = 46; MinWidth = 200; }

    public double? Heading { get => (double?)GetValue(HeadingProperty); set => SetValue(HeadingProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var fontSize = ResDouble("Font.Size", 13);
        dc.DrawRectangle(Res("Brush.Bg"), new Pen(Res("Brush.Border"), 1), new Rect(0.5, 0.5, w - 1, h - 1));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        var hdg = Heading ?? 0;
        const double span = 120; // degrees across the strip
        var pxPerDeg = w / span;
        var dim = Res("Brush.TextDim");
        var pen = new Pen(dim, 1);
        var start = Math.Floor((hdg - span / 2) / 5) * 5;
        for (var d = start; d <= hdg + span / 2; d += 5)
        {
            var x = w / 2 + (d - hdg) * pxPerDeg;
            var norm = ((d % 360) + 360) % 360;
            var major = norm % 30 == 0;
            dc.DrawLine(pen, new Point(x, h - 1), new Point(x, h - (major ? 12 : 6)));
            if (major)
            {
                var label = norm switch { 0 => "N", 90 => "E", 180 => "S", 270 => "W", _ => (norm / 10).ToString("00") };
                var t = Text(label, fontSize * 0.8, norm % 90 == 0 ? Res("Brush.Text") : dim, mono: true);
                dc.DrawText(t, new Point(x - t.Width / 2, h - 14 - t.Height));
            }
        }
        dc.Pop();
        var accent = Res("Brush.Accent");
        var box = Text(Heading is null ? "—" : $"{hdg:000}°", fontSize, accent, mono: true, bold: true);
        var br = new Rect(w / 2 - box.Width / 2 - 6, 2, box.Width + 12, box.Height + 2);
        dc.DrawRectangle(Res("Brush.Panel"), new Pen(accent, 1), br);
        dc.DrawText(box, new Point(br.X + 6, br.Y + 1));
        var tri = new StreamGeometry();
        using (var g = tri.Open())
        {
            g.BeginFigure(new Point(w / 2 - 5, br.Bottom), true, true);
            g.LineTo(new Point(w / 2 + 5, br.Bottom), true, false);
            g.LineTo(new Point(w / 2, br.Bottom + 6), true, false);
        }
        tri.Freeze();
        dc.DrawGeometry(accent, null, tri);
    }
}

/// <summary>A row of stars/pips, e.g. CrimeStat 0–5.</summary>
public sealed class PipBar : Instrument
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(PipBar), new FrameworkPropertyMetadata(0, Render));
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(nameof(Count), typeof(int), typeof(PipBar), new FrameworkPropertyMetadata(5, Render));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(string), typeof(PipBar), new FrameworkPropertyMetadata("bad", Render));

    public PipBar() { Height = 16; Width = 100; }

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public string Tone { get => (string)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var n = Math.Max(1, Count);
        var size = Math.Min(ActualHeight, ActualWidth / n - 4);
        for (var i = 0; i < n; i++)
        {
            var rect = new Rect(i * (size + 4) + 0.5, (ActualHeight - size) / 2 + 0.5, size - 1, size - 1);
            var lit = i < Value;
            dc.DrawRectangle(lit ? ToneBrush(Tone) : Res("Brush.Bg"), new Pen(lit ? ToneBrush(Tone) : Res("Brush.Border"), 1), rect);
        }
    }
}

/// <summary>A horizontal bar split into coloured segments (e.g. rock composition).</summary>
public sealed class StackedBar : Instrument
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(nameof(Segments), typeof(System.Collections.IEnumerable), typeof(StackedBar), new FrameworkPropertyMetadata(null, Render));

    public StackedBar() { Height = 18; }

    /// <summary>Items with Percent (double) and Tone or Color (string) properties.</summary>
    public System.Collections.IEnumerable? Segments { get => (System.Collections.IEnumerable?)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }

    public static readonly string[] Palette = { "accent", "info", "good", "warn", "bad" };

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRectangle(Res("Brush.Bg"), new Pen(Res("Brush.Border"), 1), new Rect(0.5, 0.5, w - 1, h - 1));
        if (Segments is null) return;
        var items = Segments.Cast<object>().Select(o => (Pct: Prop<double>(o, "Percent"), Tone: Prop<string>(o, "Tone") ?? "dim")).ToList();
        var total = Math.Max(100, items.Sum(i => i.Pct));
        double x = 1;
        foreach (var (pct, tone) in items)
        {
            var sw = (w - 2) * pct / total;
            if (sw <= 0) continue;
            dc.DrawRectangle(tone == "dim" ? Res("Brush.Border") : Faded(ToneBrush(tone), 0xD0), null, new Rect(x, 1, sw, h - 2));
            x += sw;
            dc.DrawLine(new Pen(Res("Brush.Bg"), 1), new Point(x, 1), new Point(x, h - 1));
        }
    }

    private static T? Prop<T>(object o, string name) =>
        o.GetType().GetProperty(name)?.GetValue(o) is T t ? t : default;
}
