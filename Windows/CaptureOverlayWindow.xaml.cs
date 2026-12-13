using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapTrans.Helpers;
using SnapTrans.Models;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public enum CaptureAction
{
    Cancel,
    Translate,
    OcrOnly,
    Pin,
    Annotate,
    Copy,
    Save,
    LongScreenshot,
    ScreenRecord,
    DelayedCapture
}

public class CaptureCompletedEventArgs : EventArgs
{
    public CaptureAction Action { get; set; }
    public Bitmap? CroppedBitmap { get; set; }
    public Rect SelectionDipRect { get; set; }
    public System.Drawing.Rectangle SelectionPixelRect { get; set; }
    public bool RecordMicEnabled { get; set; }
    public string RecordMicDevice { get; set; } = "";
}

public partial class CaptureOverlayWindow : Window
{
    private readonly Bitmap _screenBitmap;
    private readonly System.Drawing.Rectangle _virtualBounds;
    private readonly bool _autoTranslateOnRelease;
    private readonly bool _showModeSwitcher;
    private readonly ToolbarShortcuts _keys;
    private readonly AppSettings _settings;
    private readonly List<System.Drawing.Rectangle> _windowRects;

    private bool _isDragging;
    private bool _hasDragged;
    private bool _windowSnapMode;
    private System.Windows.Point _startPoint;
    private Rect _currentRect;
    private Rect _hoverWindowDipRect = Rect.Empty;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private string _hoverHex = "#000000";

    public event EventHandler<CaptureCompletedEventArgs>? CaptureCompleted;

    public CaptureOverlayWindow(bool autoTranslateOnRelease, bool showModeSwitcher, AppSettings settings)
    {
        InitializeComponent();
        _autoTranslateOnRelease = autoTranslateOnRelease;
        _showModeSwitcher = showModeSwitcher;
        _settings = settings;
        _keys = settings.ToolbarKeys;

        (_screenBitmap, _virtualBounds) = BitmapHelper.CaptureVirtualScreen();
        _windowRects = NativeMethods.GetVisibleTopLevelWindowRects(IntPtr.Zero);
        ScreenImage.Source = BitmapHelper.ToBitmapSource(_screenBitmap);

        if (_showModeSwitcher)
        {
            ModeSwitcherPanel.Visibility = Visibility.Visible;
            ChkMicOverlay.IsChecked = _settings.RecordMicEnabled;
            LoadMicDevices();
            UpdateHintForMode();
        }
        else
        {
            HintText.Text = autoTranslateOnRelease
                ? "拖拽框选 · 松手即翻并自动复制截图 | 按住 Ctrl 弹工具栏 | 按 C 取色 | Esc 取消"
                : $"拖拽框选弹出工具栏 · 复制[{_keys.CopyClipboard}] 翻译[{_keys.Translate}] 提取[{_keys.ExtractText}] 贴图[{_keys.Pin}] 保存[{_keys.SaveAs}]";
        }

        Loaded += CaptureOverlayWindow_Loaded;
    }

    private void LoadMicDevices()
    {
        var mics = ScreenRecorderService.ListMicrophoneDevices();
        CmbMicOverlay.ItemsSource = mics;
        if (mics.Count > 0)
        {
            var idx = mics.FindIndex(m => m.Equals(_settings.RecordMicDevice, StringComparison.OrdinalIgnoreCase));
            CmbMicOverlay.SelectedIndex = idx >= 0 ? idx : 0;
        }
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (MicOptionPanel == null) return;
        MicOptionPanel.Visibility = ModeRecord.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateHintForMode();
        CenterTopModeBar();
    }

    private void UpdateHintForMode()
    {
        if (HintText == null) return;
        if (ModeLong.IsChecked == true)
            HintText.Text = "拖拽框选需要滚动截屏的区域，松手即开始自动拼接";
        else if (ModeRecord.IsChecked == true)
            HintText.Text = "拖拽框选录屏区域，松手即开始录制 MP4";
        else if (_windowSnapMode)
            HintText.Text = "悬停吸附窗口，单击即可截取整个应用窗口 · Esc 取消";
        else
            HintText.Text = "按住左键拖拽框选 · 松手直接完成复制并保存（按住 Ctrl 框选弹工具栏）";
    }

    private void BtnSnapWindow_Click(object sender, RoutedEventArgs e)
    {
        _windowSnapMode = !_windowSnapMode;
        BtnSnapWindow.Background = new SolidColorBrush(_windowSnapMode
            ? System.Windows.Media.Color.FromRgb(10, 132, 255)
            : System.Windows.Media.Color.FromRgb(30, 41, 59));
        if (!_windowSnapMode)
        {
            _hoverWindowDipRect = Rect.Empty;
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            UpdateOverlayGeometry(Rect.Empty);
        }
        UpdateHintForMode();
    }

    private void CenterTopModeBar()
    {
        if (Width <= 0) return;
        TopModeBar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = TopModeBar.DesiredSize.Width;
        Canvas.SetLeft(TopModeBar, Math.Max(16, (Width - w) / 2));
        Canvas.SetTop(TopModeBar, 16);
    }

    private void CaptureOverlayWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiScaleX = dpi.DpiScaleX;
        _dpiScaleY = dpi.DpiScaleY;

        Left = _virtualBounds.Left / _dpiScaleX;
        Top = _virtualBounds.Top / _dpiScaleY;
        Width = _virtualBounds.Width / _dpiScaleX;
        Height = _virtualBounds.Height / _dpiScaleY;

        ScreenImage.Width = Width;
        ScreenImage.Height = Height;

        UpdateOverlayGeometry(Rect.Empty);
        CenterTopModeBar();

        Activate();
        Focus();
    }

    private void UpdateOverlayGeometry(Rect cutout)
    {
        var full = new RectangleGeometry(new Rect(0, 0, Width, Height));
        if (cutout.IsEmpty || cutout.Width < 2 || cutout.Height < 2)
        {
            DimOverlay.Data = full;
            return;
        }
        var hole = new RectangleGeometry(cutout);
        DimOverlay.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, hole);
    }

    private void RootCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ActionToolbar.IsMouseOver || TopModeBar.IsMouseOver) return;

        _isDragging = true;
        _hasDragged = false;
        ActionToolbar.Visibility = Visibility.Collapsed;
        _startPoint = e.GetPosition(RootCanvas);
        _currentRect = new Rect(_startPoint, new System.Windows.Size(0, 0));
        SelectionBorder.Visibility = Visibility.Visible;
        SizeBadge.Visibility = Visibility.Visible;
        RootCanvas.CaptureMouse();
    }

    private void RootCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pt = e.GetPosition(RootCanvas);
        int px = Math.Clamp((int)Math.Round(pt.X * _dpiScaleX), 0, _screenBitmap.Width - 1);
        int py = Math.Clamp((int)Math.Round(pt.Y * _dpiScaleY), 0, _screenBitmap.Height - 1);
        var col = _screenBitmap.GetPixel(px, py);
        _hoverHex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";

        // Only highlight hovered window when user explicitly toggled "🪟 选窗口" mode
        if (!_isDragging && ActionToolbar.Visibility != Visibility.Visible)
        {
            if (!_windowSnapMode) return;
            int screenPx = _virtualBounds.Left + px;
            int screenPy = _virtualBounds.Top + py;
            var hit = _windowRects.FirstOrDefault(r => r.Contains(screenPx, screenPy));
            if (hit.Width > 0 && hit.Height > 0)
            {
                double rx = Math.Max(0, (hit.Left - _virtualBounds.Left) / _dpiScaleX);
                double ry = Math.Max(0, (hit.Top - _virtualBounds.Top) / _dpiScaleY);
                double rw = Math.Min(Width - rx, hit.Width / _dpiScaleX);
                double rh = Math.Min(Height - ry, hit.Height / _dpiScaleY);
                _hoverWindowDipRect = new Rect(rx, ry, rw, rh);

                SelectionBorder.Visibility = Visibility.Visible;
                Canvas.SetLeft(SelectionBorder, rx);
                Canvas.SetTop(SelectionBorder, ry);
                SelectionBorder.Width = rw;
                SelectionBorder.Height = rh;
                UpdateOverlayGeometry(_hoverWindowDipRect);

                SizeBadge.Visibility = Visibility.Visible;
                SizeText.Text = $"窗口 {hit.Width} × {hit.Height}  ·  {_hoverHex}";
                Canvas.SetLeft(SizeBadge, rx);
                Canvas.SetTop(SizeBadge, Math.Max(4, ry - 28));
            }
            return;
        }

        if (!_isDragging) return;

        double x = Math.Min(_startPoint.X, pt.X);
        double y = Math.Min(_startPoint.Y, pt.Y);
        double w = Math.Abs(pt.X - _startPoint.X);
        double h = Math.Abs(pt.Y - _startPoint.Y);
        if (w >= 6 || h >= 6) _hasDragged = true;

        _currentRect = new Rect(x, y, w, h);
        Canvas.SetLeft(SelectionBorder, x);
        Canvas.SetTop(SelectionBorder, y);
        SelectionBorder.Width = w;
        SelectionBorder.Height = h;

        UpdateOverlayGeometry(_currentRect);

        int pxW = (int)Math.Round(w * _dpiScaleX);
        int pxH = (int)Math.Round(h * _dpiScaleY);
        SizeText.Text = $"{pxW} × {pxH}  ·  {_hoverHex}";
        Canvas.SetLeft(SizeBadge, x);
        Canvas.SetTop(SizeBadge, Math.Max(4, y - 28));
    }

    private void RootCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        RootCanvas.ReleaseMouseCapture();

        // Single click without drag -> only snap to hovered window when window-snap mode is ON
        if (!_hasDragged && _windowSnapMode && !_hoverWindowDipRect.IsEmpty && _hoverWindowDipRect.Width >= 20 && _hoverWindowDipRect.Height >= 20)
        {
            _currentRect = _hoverWindowDipRect;
        }

        if (_currentRect.Width < 12 || _currentRect.Height < 12)
        {
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            UpdateOverlayGeometry(Rect.Empty);
            return;
        }

        // In 3-mode switcher (Win+Shift+D):
        // - Long Screenshot -> start scrolling immediately
        // - Screen Record -> start recording immediately
        // - Normal Screenshot -> behave just like native Windows Win+Shift+S:
        //   release immediately closes overlay, copies selection to clipboard & auto-saves to gallery!
        //   (Hold Ctrl while releasing if you want the floating Pin/Annotate toolbar.)
        bool holdCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (_showModeSwitcher)
        {
            if (ModeLong.IsChecked == true) { Complete(CaptureAction.LongScreenshot); return; }
            if (ModeRecord.IsChecked == true) { Complete(CaptureAction.ScreenRecord); return; }
            if (!holdCtrl) { Complete(CaptureAction.Copy); return; }
        }
        else if (_autoTranslateOnRelease && !holdCtrl)
        {
            Complete(CaptureAction.Translate);
            return;
        }

        // Show floating action toolbar
        ActionToolbar.Visibility = Visibility.Visible;
        ActionToolbar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double tbW = ActionToolbar.DesiredSize.Width;
        double tbH = ActionToolbar.DesiredSize.Height;

        double tbLeft = Math.Clamp(_currentRect.Right - tbW, 10, Math.Max(10, Width - tbW - 10));
        double tbTop = _currentRect.Bottom + 8;
        if (tbTop + tbH > Height - 10)
            tbTop = Math.Max(10, _currentRect.Top - tbH - 8);

        Canvas.SetLeft(ActionToolbar, tbLeft);
        Canvas.SetTop(ActionToolbar, tbTop);
    }

    private System.Drawing.Rectangle GetCurrentPixelRect()
    {
        return new System.Drawing.Rectangle(
            _virtualBounds.Left + (int)Math.Round(_currentRect.X * _dpiScaleX),
            _virtualBounds.Top + (int)Math.Round(_currentRect.Y * _dpiScaleY),
            Math.Max(1, (int)Math.Round(_currentRect.Width * _dpiScaleX)),
            Math.Max(1, (int)Math.Round(_currentRect.Height * _dpiScaleY)));
    }

    private Bitmap CropCurrentSelection()
    {
        var localRect = new System.Drawing.Rectangle(
            (int)Math.Round(_currentRect.X * _dpiScaleX),
            (int)Math.Round(_currentRect.Y * _dpiScaleY),
            Math.Max(1, (int)Math.Round(_currentRect.Width * _dpiScaleX)),
            Math.Max(1, (int)Math.Round(_currentRect.Height * _dpiScaleY)));
        return BitmapHelper.CropBitmap(_screenBitmap, localRect);
    }

    private void Complete(CaptureAction action)
    {
        Bitmap? cropped = (action == CaptureAction.Cancel || action == CaptureAction.LongScreenshot || action == CaptureAction.ScreenRecord || action == CaptureAction.DelayedCapture)
            ? null
            : CropCurrentSelection();

        var screenRect = new Rect(
            Left + _currentRect.X,
            Top + _currentRect.Y,
            _currentRect.Width,
            _currentRect.Height);

        var pixelRect = GetCurrentPixelRect();
        bool micEnabled = _showModeSwitcher ? (ChkMicOverlay.IsChecked == true) : _settings.RecordMicEnabled;
        string micDev = (_showModeSwitcher ? CmbMicOverlay.SelectedItem?.ToString() : _settings.RecordMicDevice) ?? "";

        Hide();
        CaptureCompleted?.Invoke(this, new CaptureCompletedEventArgs
        {
            Action = action,
            CroppedBitmap = cropped,
            SelectionDipRect = screenRect,
            SelectionPixelRect = pixelRect,
            RecordMicEnabled = micEnabled,
            RecordMicDevice = micDev
        });
        Close();
    }

    private void BtnTranslate_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Translate);
    private void BtnOcrOnly_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.OcrOnly);
    private void BtnPin_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Pin);
    private void BtnAnnotate_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Annotate);
    private void BtnCopy_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Copy);
    private void BtnSave_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Save);
    private void BtnFullscreen_Click(object sender, RoutedEventArgs e)
    {
        _currentRect = new Rect(0, 0, Width, Height);
        Complete(_showModeSwitcher ? CaptureAction.Copy : (_autoTranslateOnRelease ? CaptureAction.Translate : CaptureAction.Copy));
    }
    private void BtnDelay3s_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.DelayedCapture);
    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Cancel);

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e) => Complete(CaptureAction.Cancel);

    private static bool MatchKey(Key pressed, string configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return false;
        var s = configured.Trim().ToUpperInvariant();
        if (s.Length == 1 && char.IsDigit(s[0]))
            return pressed.ToString() == "D" + s || pressed.ToString() == "NumPad" + s;
        return pressed.ToString().Equals(s, StringComparison.OrdinalIgnoreCase);
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Complete(CaptureAction.Cancel); return; }

        if (e.Key == Key.C && _currentRect.Width < 8)
        {
            System.Windows.Clipboard.SetText(_hoverHex);
            HintText.Text = $"💧 已复制颜色 {_hoverHex}！继续框选或按 Esc 退出";
            return;
        }

        if (_currentRect.Width >= 12)
        {
            if (MatchKey(e.Key, _keys.CopyClipboard)) Complete(CaptureAction.Copy);
            else if (MatchKey(e.Key, _keys.Translate)) Complete(CaptureAction.Translate);
            else if (MatchKey(e.Key, _keys.ExtractText)) Complete(CaptureAction.OcrOnly);
            else if (MatchKey(e.Key, _keys.Pin)) Complete(CaptureAction.Pin);
            else if (MatchKey(e.Key, _keys.SaveAs)) Complete(CaptureAction.Save);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _screenBitmap.Dispose();
        base.OnClosed(e);
    }
}
