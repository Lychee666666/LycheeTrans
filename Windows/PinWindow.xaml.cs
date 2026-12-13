using System;
using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnapTrans.Helpers;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class PinWindow : Window
{
    private readonly Bitmap _bitmap;
    private readonly Action<Bitmap>? _onTranslate;
    private readonly Action<Bitmap>? _onAnnotate;
    private readonly double _baseWidth;
    private readonly double _baseHeight;
    private double _scale = 1.0;

    public PinWindow(
        Bitmap bitmap,
        double left,
        double top,
        Action<Bitmap>? onTranslate = null,
        Action<Bitmap>? onAnnotate = null)
    {
        InitializeComponent();
        _bitmap = (Bitmap)bitmap.Clone();
        _onTranslate = onTranslate;
        _onAnnotate = onAnnotate;

        PinImage.Source = BitmapHelper.ToBitmapSource(_bitmap);
        double dpi = NativeMethods.GetSystemDpiScale();
        _baseWidth = Math.Max(80, Math.Min(1200, _bitmap.Width / dpi));
        _baseHeight = Math.Max(40, Math.Min(800, _bitmap.Height / dpi));
        Width = _baseWidth + 4;
        Height = _baseHeight + 4;
        Left = left;
        Top = top;
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { Close(); return; }
        try { DragMove(); } catch { }
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            Opacity = Math.Clamp(Opacity + (e.Delta > 0 ? 0.1 : -0.1), 0.25, 1.0);
            return;
        }
        _scale = Math.Clamp(_scale + (e.Delta > 0 ? 0.1 : -0.1), 0.3, 3.0);
        Width = _baseWidth * _scale + 4;
        Height = _baseHeight * _scale + 4;
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) BitmapHelper.CopyBitmapToClipboard(_bitmap);
    }

    private void Translate_Click(object sender, RoutedEventArgs e) => _onTranslate?.Invoke((Bitmap)_bitmap.Clone());
    private void Annotate_Click(object sender, RoutedEventArgs e) => _onAnnotate?.Invoke((Bitmap)_bitmap.Clone());
    private void Copy_Click(object sender, RoutedEventArgs e) => BitmapHelper.CopyBitmapToClipboard(_bitmap);
    private void Save_Click(object sender, RoutedEventArgs e) => BitmapHelper.SaveBitmapWithDialog(_bitmap);
    private void ClickThrough_Click(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowClickThrough(hwnd, true);
        Opacity = Math.Min(Opacity, 0.72);
    }

    public void DisableClickThrough()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowClickThrough(hwnd, false);
        Opacity = 1.0;
    }
    private void ResetSize_Click(object sender, RoutedEventArgs e)
    {
        _scale = 1.0;
        Opacity = 1.0;
        Width = _baseWidth + 4;
        Height = _baseHeight + 4;
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _bitmap.Dispose();
        base.OnClosed(e);
    }
}
