using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace SnapTrans.Helpers;

public static class BitmapHelper
{
    /// <summary>
    /// Tracks the last text written to clipboard by LycheeTrans itself,
    /// so Clipboard Monitor never pops up a duplicate translation for our own copies.
    /// </summary>
    public static string LastInternalClipboardText { get; private set; } = "";

    public static void MarkInternalClipboardText(string text)
    {
        LastInternalClipboardText = (text ?? "").Trim();
    }

    public static bool SafeSetClipboardText(string text, bool markInternal = true)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (markInternal) LastInternalClipboardText = text.Trim();

        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch
            {
                Thread.Sleep(25);
            }
        }
        return false;
    }

    public static (Bitmap Bitmap, Rectangle VirtualBounds) CaptureVirtualScreen()
    {
        var bounds = SystemInformation.VirtualScreen;
        var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }
        return (bmp, bounds);
    }

    public static Bitmap CropBitmap(Bitmap source, Rectangle rect)
    {
        int x = Math.Max(0, Math.Min(rect.X, source.Width - 1));
        int y = Math.Max(0, Math.Min(rect.Y, source.Height - 1));
        int w = Math.Max(1, Math.Min(rect.Width, source.Width - x));
        int h = Math.Max(1, Math.Min(rect.Height, source.Height - y));
        return source.Clone(new Rectangle(x, y, w, h), source.PixelFormat);
    }

    public static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        ms.Position = 0;

        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    public static bool CopyBitmapToClipboard(Bitmap bitmap)
    {
        var src = ToBitmapSource(bitmap);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetImage(src);
                return true;
            }
            catch
            {
                Thread.Sleep(25);
            }
        }
        return false;
    }

    public static string? SaveBitmapWithDialog(Bitmap bitmap)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FileName = $"LycheeTrans_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };
        if (dlg.ShowDialog() == true)
        {
            var format = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                ? ImageFormat.Jpeg
                : ImageFormat.Png;
            bitmap.Save(dlg.FileName, format);
            return dlg.FileName;
        }
        return null;
    }
}
