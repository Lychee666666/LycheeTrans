using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class LongScreenshotWindow : Window
{
    private readonly Rectangle _capturePixelRect;
    private readonly DispatcherTimer _timer;
    private readonly List<(Bitmap Frame, int OverlapPx)> _stitchedFrames = new();
    private bool _autoScrolling = true;
    private bool _tickBusy;
    private bool _closed;
    private int _unchangedTicks;
    private const int MaxFrames = 25;

    public event Action<Bitmap?>? Completed;

    public LongScreenshotWindow(Rectangle capturePixelRect, double barLeft, double barTop)
    {
        InitializeComponent();
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        int x = Math.Clamp(capturePixelRect.X, vs.Left, vs.Right - 16);
        int y = Math.Clamp(capturePixelRect.Y, vs.Top, vs.Bottom - 16);
        int w = Math.Clamp(capturePixelRect.Width, 16, vs.Right - x);
        int h = Math.Clamp(capturePixelRect.Height, 16, vs.Bottom - y);
        _capturePixelRect = new Rectangle(x, y, w, h);

        Left = Math.Max(20, barLeft);
        Top = Math.Max(10, barTop);

        // Capture initial frame immediately
        var first = CaptureRegion();
        _stitchedFrames.Add((first, 0));
        UpdateStatus();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(480) };
        _timer.Tick += Timer_Tick;
        _timer.Start();
    }

    private Bitmap CaptureRegion()
    {
        var bmp = new Bitmap(_capturePixelRect.Width, _capturePixelRect.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(_capturePixelRect.Location, System.Drawing.Point.Empty, _capturePixelRect.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    private async void Timer_Tick(object? sender, EventArgs e)
    {
        if (_tickBusy || _closed) return;
        _tickBusy = true;
        try
        {
            if (_stitchedFrames.Count >= MaxFrames)
            {
                Finish();
                return;
            }

            if (_autoScrolling)
            {
                int cx = _capturePixelRect.Left + _capturePixelRect.Width / 2;
                int cy = _capturePixelRect.Top + _capturePixelRect.Height / 2;
                NativeMethods.ScrollWheelDownAt(cx, cy, 4);
                // Wait for target window/browser smooth scroll and repaint to settle before capturing!
                await System.Threading.Tasks.Task.Delay(280);
                if (_closed) return;
            }

            var next = CaptureRegion();
            var prev = _stitchedFrames[^1].Frame;

            int overlap = FindVerticalOverlap(prev, next);
            if (overlap >= next.Height - 4)
            {
                next.Dispose();
                _unchangedTicks++;
                if (_autoScrolling && _unchangedTicks >= 3)
                {
                    Finish();
                }
                return;
            }

            _unchangedTicks = 0;
            _stitchedFrames.Add((next, overlap));
            UpdateStatus();
        }
        finally
        {
            _tickBusy = false;
        }
    }

    private void UpdateStatus()
    {
        int totalH = 0;
        foreach (var (f, ov) in _stitchedFrames) totalH += Math.Max(0, f.Height - ov);
        StatusText.Text = $"📜 长截屏 · 已拼接 {_stitchedFrames.Count} 屏 ({_capturePixelRect.Width}×{totalH})";
    }

    /// <summary>
    /// Fast row-hash overlap detector between bottom of prev and top of next.
    /// </summary>
    private static int FindVerticalOverlap(Bitmap prev, Bitmap next)
    {
        int w = Math.Min(prev.Width, next.Width);
        int h = Math.Min(prev.Height, next.Height);
        if (w < 10 || h < 20) return 0;

        long[] prevHashes = ComputeRowSignatures(prev, w);
        long[] nextHashes = ComputeRowSignatures(next, w);

        // Check if completely identical
        int sameCount = 0;
        for (int y = 0; y < h; y += 2)
            if (Math.Abs(prevHashes[y] - nextHashes[y]) < w * 3) sameCount++;
        if (sameCount >= (h / 2) * 0.96) return h;

        // Ignore fixed top/bottom chrome margin (10%) and match a 24px strip from prev's lower area in next
        int stripH = Math.Min(24, h / 4);
        int anchorY = Math.Max(0, prev.Height - stripH - Math.Min(16, h / 10));

        int bestOverlap = 0;
        long bestDiff = long.MaxValue;
        long threshold = (long)w * stripH * 10;

        for (int candidateY = 0; candidateY <= h - stripH; candidateY++)
        {
            long diff = 0;
            for (int k = 0; k < stripH; k++)
            {
                diff += Math.Abs(prevHashes[anchorY + k] - nextHashes[candidateY + k]);
                if (diff > bestDiff) break;
            }
            if (diff < bestDiff)
            {
                bestDiff = diff;
                // prev[anchorY] aligns with next[candidateY] -> overlap = candidateY + (prev.Height - anchorY)
                bestOverlap = candidateY + (prev.Height - anchorY);
            }
        }

        if (bestDiff <= threshold && bestOverlap > 4 && bestOverlap < h)
            return bestOverlap;

        return 0;
    }

    private static long[] ComputeRowSignatures(Bitmap bmp, int width)
    {
        int h = bmp.Height;
        var sig = new long[h];
        var rect = new Rectangle(0, 0, bmp.Width, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            byte[] buf = new byte[stride * h];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            int stepX = Math.Max(1, width / 64);
            for (int y = 0; y < h; y++)
            {
                long sum = 0;
                int rowOff = y * stride;
                for (int x = 0; x < width; x += stepX)
                {
                    int i = rowOff + x * 4;
                    sum += buf[i] + buf[i + 1] + buf[i + 2];
                }
                sig[y] = sum;
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return sig;
    }

    private Bitmap BuildStitchedBitmap()
    {
        int w = _capturePixelRect.Width;
        int totalH = 0;
        foreach (var (f, ov) in _stitchedFrames)
            totalH += Math.Max(0, f.Height - ov);
        totalH = Math.Max(1, Math.Min(20000, totalH));

        var result = new Bitmap(w, totalH, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        int curY = 0;
        foreach (var (f, ov) in _stitchedFrames)
        {
            int sliceH = f.Height - ov;
            if (sliceH <= 0 || curY >= totalH) continue;
            int drawH = Math.Min(sliceH, totalH - curY);
            g.DrawImage(f, new Rectangle(0, curY, w, drawH), new Rectangle(0, ov, w, drawH), GraphicsUnit.Pixel);
            curY += drawH;
        }
        return result;
    }

    private void Finish()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        var stitched = BuildStitchedBitmap();
        CleanupFrames();
        Close();
        Completed?.Invoke(stitched);
    }

    private void CleanupFrames()
    {
        foreach (var (f, _) in _stitchedFrames) f.Dispose();
        _stitchedFrames.Clear();
    }

    private void BtnToggleAuto_Click(object sender, RoutedEventArgs e)
    {
        _autoScrolling = !_autoScrolling;
        BtnToggleAuto.Content = _autoScrolling ? "⏸ 暂停自动滚动" : "▶ 继续自动滚动";
    }

    private void BtnFinish_Click(object sender, RoutedEventArgs e) => Finish();

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        CleanupFrames();
        Close();
        Completed?.Invoke(null);
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) BtnCancel_Click(sender, e);
        else if (e.Key == Key.Enter) BtnFinish_Click(sender, e);
    }
}
