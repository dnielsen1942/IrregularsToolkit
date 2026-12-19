using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Irregulars.Core.Settings;

namespace Irregulars.App.Services;

/// <summary>
/// Guided screen-reading setup for one feature: explain what to box, let the user drag the box
/// over the game, then show what was read so they can keep it or try again. Used by the
/// "Set up" buttons in Settings and by any feature's read button when nothing is set up yet.
/// </summary>
public sealed class OcrSetup
{
    private readonly SettingsStore _settings;
    private readonly OcrService _ocr;
    private readonly OcrScheduler _scheduler;

    public OcrSetup(SettingsStore settings, OcrService ocr, OcrScheduler scheduler)
    {
        _settings = settings;
        _ocr = ocr;
        _scheduler = scheduler;
        scheduler.SetupNeeded = purpose => Application.Current.Dispatcher.InvokeAsync(() => SetUpAsync(purpose)).Task.Unwrap();
    }

    /// <summary>Raised after a region was saved, so lists showing regions can refresh.</summary>
    public event Action? Changed;

    public bool IsSetUp(string purpose) => OcrFeatures.IsSetUp(purpose, _settings.Current.OcrRegions);

    /// <summary>Run the setup. Returns true when a region was saved.</summary>
    public async Task<bool> SetUpAsync(string purpose)
    {
        var owner = Application.Current.MainWindow!;
        var feature = OcrFeatures.Find(purpose) ?? new OcrFeature(purpose, purpose, "");
        if (!_ocr.Available)
        {
            MessageBox.Show(owner,
                "Windows OCR isn't available on this PC. Add an English language pack with OCR in Windows Settings › Time & language › Language & region, then try again.",
                "Screen reading", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        var intro = $"Set up screen reading for: {feature.Title}\n\n" +
                    $"1. Have the game open on screen showing {feature.Hint}. Run it in Borderless or Windowed mode.\n" +
                    "2. Press OK. The toolkit hides and freezes a picture of your screen.\n" +
                    "3. Drag a tight box around that text. Esc cancels.\n\n" +
                    "You'll then see what was read and can keep it or try again.";
        if (MessageBox.Show(owner, intro, "Screen reading setup", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            return false;

        while (true)
        {
            var rect = RegionPicker.Pick(owner, $"Drag a box around {feature.Hint}");
            if (rect is not { } r) return false;

            var region = new OcrRegion
            {
                Name = feature.Title,
                Purpose = purpose,
                X = r.X, Y = r.Y, Width = r.Width, Height = r.Height,
                IntervalMs = feature.AutoMs
            };
            string text;
            ImageSource? preview = null;
            try
            {
                var (t, img) = await _ocr.ReadRegionAsync(region);
                using (img) preview = RegionPicker.ToSource(img);
                text = t;
            }
            catch (Exception ex)
            {
                text = $"(capture failed: {ex.Message})";
            }

            switch (Confirm(owner, feature, preview, text))
            {
                case true:
                    Save(region);
                    _ = _scheduler.RunAsync(region); // hand the first reading to the feature page
                    return true;
                case false:
                    continue; // try again
                default:
                    return false;
            }
        }
    }

    /// <summary>Replace the feature's first region (keeping its hotkey and tuning) or add a new one.</summary>
    private void Save(OcrRegion fresh)
    {
        var regions = _settings.Current.OcrRegions;
        var existing = regions.FirstOrDefault(x => x.Purpose == fresh.Purpose);
        if (existing is null) regions.Add(fresh);
        else
        {
            existing.X = fresh.X;
            existing.Y = fresh.Y;
            existing.Width = fresh.Width;
            existing.Height = fresh.Height;
            existing.Enabled = true;
            if (existing.IntervalMs == 0) existing.IntervalMs = fresh.IntervalMs;
        }
        _settings.Update("ocr");
        Changed?.Invoke();
    }

    /// <summary>Shows the captured box and the text read. True = keep, false = try again, null = cancel.</summary>
    private static bool? Confirm(Window owner, OcrFeature feature, ImageSource? preview, string text)
    {
        bool? answer = null;
        var win = new Window
        {
            Title = "Check the reading",
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)Application.Current.Resources["Brush.Bg"],
            Foreground = (Brush)Application.Current.Resources["Brush.Text"],
            MaxWidth = 720
        };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = feature.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBlock { Text = "What the toolkit sees", Opacity = 0.7, Margin = new Thickness(0, 0, 0, 4) });
        if (preview is not null)
            panel.Children.Add(new Border
            {
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["Brush.Border"],
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new Image { Source = preview, MaxHeight = 220, MaxWidth = 660, Stretch = Stretch.Uniform }
            });
        panel.Children.Add(new TextBlock { Text = "Text read", Opacity = 0.7, Margin = new Thickness(0, 10, 0, 4) });
        panel.Children.Add(new TextBox
        {
            Text = string.IsNullOrWhiteSpace(text) ? "(nothing recognised: make the box tighter, or tune it later in Settings › Screen reading)" : text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = (FontFamily)Application.Current.Resources["Font.Mono"]
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        Button Btn(string label, bool? result, bool accent = false)
        {
            var b = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0), MinWidth = 90 };
            if (accent && Application.Current.TryFindResource("AccentButton") is Style s) b.Style = s;
            b.Click += (_, _) => { answer = result; win.Close(); };
            return b;
        }
        buttons.Children.Add(Btn("Try again", false));
        buttons.Children.Add(Btn("Cancel", null));
        buttons.Children.Add(Btn("Keep this", true, accent: true));
        panel.Children.Add(buttons);
        win.Content = panel;
        win.ShowDialog();
        return answer;
    }
}
