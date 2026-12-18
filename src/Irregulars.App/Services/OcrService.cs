using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Irregulars.Core.Infrastructure;
using Irregulars.Core.Settings;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Irregulars.App.Services;

/// <summary>
/// Text recognition with the OCR engine built into Windows (offline, no extra install).
/// Uses the first installed language from the user's Windows profile, which is English on most systems.
/// </summary>
public sealed class OcrService
{
    private readonly OcrEngine? _engine;

    public OcrService()
    {
        _engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"))
                  ?? OcrEngine.TryCreateFromUserProfileLanguages();
        if (_engine is null) Log.Warn("No Windows OCR language pack available; OCR features disabled.");
    }

    public bool Available => _engine is not null;
    public string Language => _engine?.RecognizerLanguage.DisplayName ?? "none";

    public async Task<string> ReadAsync(Bitmap bitmap)
    {
        if (_engine is null) return "";
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        using var ras = ms.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(ras);
        using var soft = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await _engine.RecognizeAsync(soft);
        return string.Join('\n', result.Lines.Select(l => l.Text));
    }

    /// <summary>Capture a region, preprocess it, and OCR it. Returns the text and the processed image (for preview).</summary>
    public async Task<(string Text, Bitmap Processed)> ReadRegionAsync(OcrRegion region)
    {
        using var raw = ScreenCapture.Capture(new Rectangle(region.X, region.Y, region.Width, region.Height));
        var processed = ScreenCapture.Preprocess(raw, region.Scale, region.Invert, region.Threshold);
        var text = await ReadAsync(processed);
        return (text, processed);
    }
}
