using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Irregulars.App.Services;

/// <summary>
/// Grabs screen pixels. Works with Star Citizen in Borderless or Windowed mode;
/// exclusive fullscreen may return black frames.
/// </summary>
public static class ScreenCapture
{
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    /// <summary>Bounds of all monitors together, in physical pixels.</summary>
    public static Rectangle VirtualScreen => new(
        GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    public static Bitmap Capture(Rectangle area)
    {
        var bmp = new Bitmap(Math.Max(1, area.Width), Math.Max(1, area.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    /// <summary>
    /// Prepare HUD text for OCR: upscale, greyscale, optional invert and threshold.
    /// Star Citizen's HUD is light text on busy backgrounds, which OCR handles poorly as-is.
    /// </summary>
    public static Bitmap Preprocess(Bitmap src, double scale, bool invert, int threshold)
    {
        scale = Math.Clamp(scale, 1, 5);
        var w = (int)(src.Width * scale);
        var h = (int)(src.Height * scale);
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, w, h);
        }

        var data = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * h];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            for (var i = 0; i < bytes.Length; i += 4)
            {
                var lum = (int)(bytes[i] * 0.114 + bytes[i + 1] * 0.587 + bytes[i + 2] * 0.299);
                if (invert) lum = 255 - lum;
                if (threshold > 0) lum = lum >= threshold ? 255 : 0;
                bytes[i] = bytes[i + 1] = bytes[i + 2] = (byte)lum;
                bytes[i + 3] = 255;
            }
            Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally
        {
            dst.UnlockBits(data);
        }
        return dst;
    }
}
