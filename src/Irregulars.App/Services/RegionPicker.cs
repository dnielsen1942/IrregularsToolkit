using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Rect = System.Drawing.Rectangle;

namespace Irregulars.App.Services;

/// <summary>
/// Full-screen overlay showing a frozen screenshot; drag a box to choose an OCR region.
/// Works in physical pixels regardless of Windows display scaling.
/// </summary>
public sealed class RegionPicker : Window
{
    private readonly Rect _virtual;
    private readonly Canvas _canvas = new();
    private readonly System.Windows.Shapes.Rectangle _box;
    private readonly TextBlock _hint;
    private Point? _start;

    private RegionPicker(BitmapSource shot, Rect virtualScreen, string? hint)
    {
        _virtual = virtualScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        Cursor = Cursors.Cross;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        var img = new Image { Source = shot, Stretch = Stretch.Fill, Width = Width, Height = Height };
        var dim = new System.Windows.Shapes.Rectangle { Width = Width, Height = Height, Fill = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)) };
        _box = new System.Windows.Shapes.Rectangle
        {
            Stroke = (Brush)Application.Current.Resources["Brush.Accent"],
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            Visibility = Visibility.Collapsed
        };
        _hint = new TextBlock
        {
            Text = (hint ?? "Drag a box around the text to read.") + "   ·   Esc to cancel",
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(200, 20, 20, 20)),
            Padding = new Thickness(10, 6, 10, 6),
            FontSize = 16
        };
        Canvas.SetLeft(_hint, 24);
        Canvas.SetTop(_hint, 24);
        _canvas.Children.Add(img);
        _canvas.Children.Add(dim);
        _canvas.Children.Add(_box);
        _canvas.Children.Add(_hint);
        Content = _canvas;

        MouseLeftButtonDown += (_, e) =>
        {
            _start = e.GetPosition(_canvas);
            _box.Visibility = Visibility.Visible;
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (_start is null) return;
            var p = e.GetPosition(_canvas);
            var r = new System.Windows.Rect(_start.Value, p);
            Canvas.SetLeft(_box, r.X);
            Canvas.SetTop(_box, r.Y);
            _box.Width = r.Width;
            _box.Height = r.Height;
        };
        MouseLeftButtonUp += (_, e) =>
        {
            ReleaseMouseCapture();
            if (_start is null) return;
            var r = new System.Windows.Rect(_start.Value, e.GetPosition(_canvas));
            _start = null;
            if (r.Width < 4 || r.Height < 4) return;
            // Convert from window units to physical pixels proportionally.
            var sx = _virtual.Width / ActualWidth;
            var sy = _virtual.Height / ActualHeight;
            Result = new Rect(_virtual.X + (int)(r.X * sx), _virtual.Y + (int)(r.Y * sy),
                (int)(r.Width * sx), (int)(r.Height * sy));
            DialogResult = true;
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
    }

    public Rect? Result { get; private set; }

    /// <summary>Hide the app, snapshot the screen, and let the user drag out a region.</summary>
    public static Rect? Pick(Window owner, string? hint = null)
    {
        var prev = owner.WindowState;
        owner.WindowState = WindowState.Minimized;
        try
        {
            Thread.Sleep(350); // let the minimize animation finish so we don't capture ourselves
            var vs = ScreenCapture.VirtualScreen;
            using var bmp = ScreenCapture.Capture(vs);
            var picker = new RegionPicker(ToSource(bmp), vs, hint);
            return picker.ShowDialog() == true ? picker.Result : null;
        }
        finally
        {
            owner.WindowState = prev;
            owner.Activate();
        }
    }

    public static BitmapSource ToSource(System.Drawing.Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
