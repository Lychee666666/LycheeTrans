using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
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
    public bool RecordUseCountdown { get; set; } = true;
}

internal enum InlineDrawTool
{
    None,
    Rect,
    Ellipse,
    Arrow,
    Pen,
    Highlight,
    Mosaic,
    Text,
    Number
}

internal enum SelectionDragMode
{
    None,
    CreateNew,
    MoveSelection,
    ResizeN, ResizeS, ResizeW, ResizeE,
    ResizeNW, ResizeNE, ResizeSW, ResizeSE,
    Drawing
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

    private SelectionDragMode _dragMode = SelectionDragMode.None;
    private bool _dragStartedWithRightButton;
    private bool _hasDragged;
    private bool _windowSnapMode;
    private bool _inEditState;      // Inline annotation & resize mode
    private bool _inRecordPrepState; // Windows 11 style record prep mode

    private System.Windows.Point _startPoint;
    private Rect _originRectBeforeDrag;
    private Rect _currentRect;
    private Rect _hoverWindowDipRect = Rect.Empty;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private string _hoverHex = "#000000";
    private long _lastLoupeTickMs;

    // Inline annotation state
    private InlineDrawTool _activeTool = InlineDrawTool.None;
    private readonly Stack<UIElement> _annotationHistory = new();
    private UIElement? _activeElement;
    private Polyline? _activePolyline;
    private System.Windows.Point _drawStartLocal;
    private Rect _activeMosaicLocalRect;
    private long _lastMosaicTickMs;
    private int _stepCounter = 1;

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

        ChkMicPrep.IsChecked = _settings.RecordMicEnabled;
        ChkCountdownPrep.IsChecked = _settings.RecordCountdownEnabled;
        LoadMicDevices();

        if (_showModeSwitcher)
        {
            ModeSwitcherPanel.Visibility = Visibility.Visible;
            UpdateHintForMode();
        }
        else
        {
            HintText.Text = "左键拖框松手即极速翻译 · 右键拖框进入原地标注与微调 · Esc 取消";
        }

        Loaded += CaptureOverlayWindow_Loaded;
    }

    private void LoadMicDevices()
    {
        // Populate saved mic immediately so overlay opens in <50ms, then refresh full list in background!
        if (!string.IsNullOrWhiteSpace(_settings.RecordMicDevice))
        {
            CmbMicPrep.ItemsSource = new List<string> { _settings.RecordMicDevice };
            CmbMicPrep.SelectedIndex = 0;
        }

        _ = System.Threading.Tasks.Task.Run(ScreenRecorderService.ListMicrophoneDevices).ContinueWith(t =>
        {
            if (t.IsFaulted || t.Result == null) return;
            var mics = t.Result;
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsLoaded) return;
                CmbMicPrep.ItemsSource = mics;
                if (mics.Count > 0)
                {
                    var idx = mics.FindIndex(m => m.Equals(_settings.RecordMicDevice, StringComparison.OrdinalIgnoreCase));
                    CmbMicPrep.SelectedIndex = idx >= 0 ? idx : 0;
                }
            });
        });
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (HintText == null) return;
        _inEditState = false;
        _inRecordPrepState = false;
        InlineToolbarContainer.Visibility = Visibility.Collapsed;
        RecordPrepBar.Visibility = Visibility.Collapsed;
        HandlesLayer.Visibility = Visibility.Collapsed;
        CornerBracketsLayer.Visibility = Visibility.Collapsed;
        AnnotationCanvas.Visibility = Visibility.Collapsed;
        SelectionBorder.Visibility = Visibility.Collapsed;
        SizeBadge.Visibility = Visibility.Collapsed;
        UpdateOverlayGeometry(Rect.Empty);
        UpdateHintForMode();
        CenterTopModeBar();
    }

    private void UpdateHintForMode()
    {
        if (HintText == null) return;
        if (ModeLong.IsChecked == true)
            HintText.Text = "左键拖拽框选滚动区域，松手即开始自动拼接长图";
        else if (ModeRecord.IsChecked == true)
            HintText.Text = "左键拖拽框选录屏区域，可微调边框与麦克风，确认后 3 秒倒计时开录";
        else if (_windowSnapMode)
            HintText.Text = "悬停吸附窗口，左键单击即截整窗，右键单击进入标注 · Esc 取消";
        else
            HintText.Text = "左键拖框松手即复制并保存 · 右键拖框进入原地标注与微调 · Esc 取消";
    }

    private void BtnSnapWindow_Click(object sender, RoutedEventArgs e)
    {
        _windowSnapMode = !_windowSnapMode;
        BtnSnapWindow.Background = new SolidColorBrush(_windowSnapMode
            ? System.Windows.Media.Color.FromRgb(10, 132, 255)
            : System.Windows.Media.Color.FromArgb(0, 0, 0, 0));
        if (!_windowSnapMode && !_inEditState && !_inRecordPrepState)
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

    private void SyncSelectionVisuals()
    {
        if (_currentRect.Width < 2 || _currentRect.Height < 2) return;

        SelectionBorder.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionBorder, _currentRect.X);
        Canvas.SetTop(SelectionBorder, _currentRect.Y);
        SelectionBorder.Width = _currentRect.Width;
        SelectionBorder.Height = _currentRect.Height;
        if (_inRecordPrepState)
        {
            SelectionBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 69, 58));
        }
        else
        {
            SelectionBorder.BorderBrush = new LinearGradientBrush(
                System.Windows.Media.Color.FromRgb(100, 210, 255),
                System.Windows.Media.Color.FromRgb(129, 140, 248),
                new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
        }

        Canvas.SetLeft(AnnotationCanvas, _currentRect.X);
        Canvas.SetTop(AnnotationCanvas, _currentRect.Y);
        AnnotationCanvas.Width = _currentRect.Width;
        AnnotationCanvas.Height = _currentRect.Height;

        UpdateOverlayGeometry(_currentRect);

        int pxW = (int)Math.Round(_currentRect.Width * _dpiScaleX);
        int pxH = (int)Math.Round(_currentRect.Height * _dpiScaleY);
        SizeBadge.Visibility = Visibility.Visible;
        SizeText.Text = _inRecordPrepState
            ? $"🎬 录屏区域 {pxW} × {pxH}（可拖边角微调）"
            : $"{pxW} × {pxH}  ·  {_hoverHex}";
        Canvas.SetLeft(SizeBadge, _currentRect.X);
        Canvas.SetTop(SizeBadge, Math.Max(6, _currentRect.Y - 32));

        if (_inEditState || _inRecordPrepState)
        {
            CornerBracketsLayer.Visibility = Visibility.Collapsed;
            MagnifierLoupe.Visibility = Visibility.Collapsed;
            RenderResizeHandles();
            if (_inEditState) PositionFloatingBar(InlineToolbarContainer, preferAbove: false);
            if (_inRecordPrepState) PositionFloatingBar(RecordPrepBar, preferAbove: true);
        }
        else
        {
            RenderCornerBrackets();
        }
    }

    private void RenderCornerBrackets()
    {
        CornerBracketsLayer.Children.Clear();
        if (_currentRect.Width < 24 || _currentRect.Height < 24)
        {
            CornerBracketsLayer.Visibility = Visibility.Collapsed;
            return;
        }
        CornerBracketsLayer.Visibility = Visibility.Visible;
        var r = _currentRect;
        double arm = Math.Min(16, Math.Min(r.Width, r.Height) * 0.25);
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 210, 255));

        void AddBracket(System.Windows.Point p1, System.Windows.Point corner, System.Windows.Point p2)
        {
            var pl = new Polyline
            {
                Stroke = brush,
                StrokeThickness = 3.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            pl.Points.Add(p1);
            pl.Points.Add(corner);
            pl.Points.Add(p2);
            CornerBracketsLayer.Children.Add(pl);
        }

        AddBracket(new System.Windows.Point(r.Left, r.Top + arm), new System.Windows.Point(r.Left, r.Top), new System.Windows.Point(r.Left + arm, r.Top));
        AddBracket(new System.Windows.Point(r.Right - arm, r.Top), new System.Windows.Point(r.Right, r.Top), new System.Windows.Point(r.Right, r.Top + arm));
        AddBracket(new System.Windows.Point(r.Right, r.Bottom - arm), new System.Windows.Point(r.Right, r.Bottom), new System.Windows.Point(r.Right - arm, r.Bottom));
        AddBracket(new System.Windows.Point(r.Left + arm, r.Bottom), new System.Windows.Point(r.Left, r.Bottom), new System.Windows.Point(r.Left, r.Bottom - arm));
    }

    private void UpdateMagnifierLoupe(System.Windows.Point dipPt, int px, int py, System.Drawing.Color col)
    {
        if (_inEditState || _inRecordPrepState || IsOverUiChrome())
        {
            MagnifierLoupe.Visibility = Visibility.Collapsed;
            return;
        }

        MagnifierLoupe.Visibility = Visibility.Visible;
        double lx = dipPt.X + 22;
        double ly = dipPt.Y + 22;
        if (lx + 148 > Width) lx = dipPt.X - 156;
        if (ly + 168 > Height) ly = dipPt.Y - 168;
        Canvas.SetLeft(MagnifierLoupe, Math.Max(8, lx));
        Canvas.SetTop(MagnifierLoupe, Math.Max(8, ly));

        var mediaCol = System.Windows.Media.Color.FromRgb(col.R, col.G, col.B);
        var dotBrush = new SolidColorBrush(mediaCol);
        LoupeColorDot.Fill = dotBrush;
        SizeColorDot.Fill = dotBrush;
        LoupeHexText.Text = _hoverHex;
        LoupeCoordText.Text = $"{px}, {py}";

        long now = Environment.TickCount64;
        if (now - _lastLoupeTickMs < 20) return;
        _lastLoupeTickMs = now;

        const int patchW = 21;
        const int patchH = 16;
        int sx = Math.Clamp(px - patchW / 2, 0, Math.Max(0, _screenBitmap.Width - patchW));
        int sy = Math.Clamp(py - patchH / 2, 0, Math.Max(0, _screenBitmap.Height - patchH));
        using var patch = BitmapHelper.CropBitmap(_screenBitmap, new System.Drawing.Rectangle(sx, sy, patchW, patchH));
        LoupeImage.Source = BitmapHelper.ToBitmapSource(patch);
    }

    private void RenderResizeHandles()
    {
        HandlesLayer.Children.Clear();
        HandlesLayer.Visibility = Visibility.Visible;
        var r = _currentRect;
        var pts = new[]
        {
            new System.Windows.Point(r.Left, r.Top),
            new System.Windows.Point((r.Left + r.Right) / 2, r.Top),
            new System.Windows.Point(r.Right, r.Top),
            new System.Windows.Point(r.Right, (r.Top + r.Bottom) / 2),
            new System.Windows.Point(r.Right, r.Bottom),
            new System.Windows.Point((r.Left + r.Right) / 2, r.Bottom),
            new System.Windows.Point(r.Left, r.Bottom),
            new System.Windows.Point(r.Left, (r.Top + r.Bottom) / 2),
        };
        var accent = _inRecordPrepState
            ? System.Windows.Media.Color.FromRgb(255, 69, 58)
            : System.Windows.Media.Color.FromRgb(56, 189, 248);

        foreach (var p in pts)
        {
            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = System.Windows.Media.Brushes.White,
                Stroke = new SolidColorBrush(accent),
                StrokeThickness = 2
            };
            Canvas.SetLeft(dot, p.X - 4.5);
            Canvas.SetTop(dot, p.Y - 4.5);
            HandlesLayer.Children.Add(dot);
        }
    }

    private void PositionFloatingBar(FrameworkElement bar, bool preferAbove)
    {
        bar.Visibility = Visibility.Visible;
        bar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double bw = bar.DesiredSize.Width;
        double bh = bar.DesiredSize.Height;

        double left = Math.Clamp(_currentRect.Right - bw, 10, Math.Max(10, Width - bw - 10));
        if (preferAbove)
            left = Math.Clamp(_currentRect.Left + (_currentRect.Width - bw) / 2, 10, Math.Max(10, Width - bw - 10));

        double top = preferAbove ? _currentRect.Top - bh - 12 : _currentRect.Bottom + 10;
        if (top < 64) top = _currentRect.Bottom + 10;
        if (top + bh > Height - 10) top = Math.Max(64, _currentRect.Top - bh - 12);

        Canvas.SetLeft(bar, left);
        Canvas.SetTop(bar, top);
    }

    private SelectionDragMode HitTestSelection(System.Windows.Point pt)
    {
        if (!_inEditState && !_inRecordPrepState) return SelectionDragMode.CreateNew;

        const double edge = 10;
        var r = _currentRect;
        bool nearL = Math.Abs(pt.X - r.Left) <= edge && pt.Y >= r.Top - edge && pt.Y <= r.Bottom + edge;
        bool nearR = Math.Abs(pt.X - r.Right) <= edge && pt.Y >= r.Top - edge && pt.Y <= r.Bottom + edge;
        bool nearT = Math.Abs(pt.Y - r.Top) <= edge && pt.X >= r.Left - edge && pt.X <= r.Right + edge;
        bool nearB = Math.Abs(pt.Y - r.Bottom) <= edge && pt.X >= r.Left - edge && pt.X <= r.Right + edge;

        if (nearL && nearT) return SelectionDragMode.ResizeNW;
        if (nearR && nearT) return SelectionDragMode.ResizeNE;
        if (nearL && nearB) return SelectionDragMode.ResizeSW;
        if (nearR && nearB) return SelectionDragMode.ResizeSE;
        if (nearT) return SelectionDragMode.ResizeN;
        if (nearB) return SelectionDragMode.ResizeS;
        if (nearL) return SelectionDragMode.ResizeW;
        if (nearR) return SelectionDragMode.ResizeE;

        if (r.Contains(pt))
            return (_inEditState && _activeTool != InlineDrawTool.None) ? SelectionDragMode.Drawing : SelectionDragMode.MoveSelection;

        return SelectionDragMode.None;
    }

    private void UpdateHoverCursor(System.Windows.Point pt)
    {
        if (!_inEditState && !_inRecordPrepState)
        {
            Cursor = System.Windows.Input.Cursors.Cross;
            return;
        }
        Cursor = HitTestSelection(pt) switch
        {
            SelectionDragMode.ResizeNW or SelectionDragMode.ResizeSE => System.Windows.Input.Cursors.SizeNWSE,
            SelectionDragMode.ResizeNE or SelectionDragMode.ResizeSW => System.Windows.Input.Cursors.SizeNESW,
            SelectionDragMode.ResizeN or SelectionDragMode.ResizeS => System.Windows.Input.Cursors.SizeNS,
            SelectionDragMode.ResizeW or SelectionDragMode.ResizeE => System.Windows.Input.Cursors.SizeWE,
            SelectionDragMode.MoveSelection => System.Windows.Input.Cursors.SizeAll,
            SelectionDragMode.Drawing => System.Windows.Input.Cursors.Cross,
            _ => System.Windows.Input.Cursors.Arrow
        };
    }

    private bool IsOverUiChrome() =>
        TopModeBar.IsMouseOver || InlineToolbarContainer.IsMouseOver || RecordPrepBar.IsMouseOver;

    // ===== Left Mouse =====
    private void RootCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsOverUiChrome()) return;

        // Double click inside selection during inline edit -> finish & copy!
        if (_inEditState && _activeTool == InlineDrawTool.None && e.ClickCount == 2 && _currentRect.Contains(e.GetPosition(RootCanvas)))
        {
            Complete(CaptureAction.Copy);
            return;
        }

        var pt = e.GetPosition(RootCanvas);
        _startPoint = pt;
        _hasDragged = false;
        _dragStartedWithRightButton = false;

        if (_inEditState || _inRecordPrepState)
        {
            // If user is currently editing an inline TextBox, clicking outside commits it cleanly
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            {
                Keyboard.ClearFocus();
                return;
            }

            var mode = HitTestSelection(pt);
            if (mode == SelectionDragMode.None) return;

            _dragMode = mode;
            _originRectBeforeDrag = _currentRect;
            if (mode == SelectionDragMode.Drawing)
            {
                BeginInlineDraw(new System.Windows.Point(pt.X - _currentRect.X, pt.Y - _currentRect.Y));
            }
            if (_dragMode != SelectionDragMode.None)
                RootCanvas.CaptureMouse();
            return;
        }

        BeginNewSelectionDrag(pt, isRightButton: false);
    }

    // ===== Right Mouse: Drag to enter WeChat-style inline annotation; click to cancel! =====
    private void RootCanvas_RightMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsOverUiChrome()) return;

        if (_inEditState || _inRecordPrepState)
        {
            Complete(CaptureAction.Cancel);
            return;
        }

        BeginNewSelectionDrag(e.GetPosition(RootCanvas), isRightButton: true);
    }

    private void BeginNewSelectionDrag(System.Windows.Point pt, bool isRightButton)
    {
        _dragMode = SelectionDragMode.CreateNew;
        _dragStartedWithRightButton = isRightButton;
        _hasDragged = false;
        _startPoint = pt;
        _currentRect = new Rect(pt, new System.Windows.Size(0, 0));
        InlineToolbarContainer.Visibility = Visibility.Collapsed;
        RecordPrepBar.Visibility = Visibility.Collapsed;
        HandlesLayer.Visibility = Visibility.Collapsed;
        RootCanvas.CaptureMouse();
    }

    private void RootCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pt = e.GetPosition(RootCanvas);
        int px = Math.Clamp((int)Math.Round(pt.X * _dpiScaleX), 0, _screenBitmap.Width - 1);
        int py = Math.Clamp((int)Math.Round(pt.Y * _dpiScaleY), 0, _screenBitmap.Height - 1);
        var col = _screenBitmap.GetPixel(px, py);
        _hoverHex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        UpdateMagnifierLoupe(pt, px, py, col);

        if (_dragMode == SelectionDragMode.None)
        {
            UpdateHoverCursor(pt);
            if (_windowSnapMode && !_inEditState && !_inRecordPrepState)
            {
                int spx = _virtualBounds.Left + px;
                int spy = _virtualBounds.Top + py;
                var hit = _windowRects.FirstOrDefault(r => r.Contains(spx, spy));
                if (hit.Width > 0 && hit.Height > 0)
                {
                    double rx = Math.Max(0, (hit.Left - _virtualBounds.Left) / _dpiScaleX);
                    double ry = Math.Max(0, (hit.Top - _virtualBounds.Top) / _dpiScaleY);
                    double rw = Math.Min(Width - rx, hit.Width / _dpiScaleX);
                    double rh = Math.Min(Height - ry, hit.Height / _dpiScaleY);
                    _hoverWindowDipRect = new Rect(rx, ry, rw, rh);
                    _currentRect = _hoverWindowDipRect;
                    SyncSelectionVisuals();
                }
            }
            return;
        }

        if (_dragMode == SelectionDragMode.CreateNew)
        {
            double x = Math.Min(_startPoint.X, pt.X);
            double y = Math.Min(_startPoint.Y, pt.Y);
            double w = Math.Abs(pt.X - _startPoint.X);
            double h = Math.Abs(pt.Y - _startPoint.Y);
            if (w >= 8 || h >= 8) _hasDragged = true;
            _currentRect = new Rect(x, y, w, h);
            SyncSelectionVisuals();
        }
        else if (_dragMode == SelectionDragMode.MoveSelection)
        {
            double dx = pt.X - _startPoint.X;
            double dy = pt.Y - _startPoint.Y;
            double nx = Math.Clamp(_originRectBeforeDrag.X + dx, 0, Math.Max(0, Width - _originRectBeforeDrag.Width));
            double ny = Math.Clamp(_originRectBeforeDrag.Y + dy, 0, Math.Max(0, Height - _originRectBeforeDrag.Height));
            _currentRect = new Rect(nx, ny, _originRectBeforeDrag.Width, _originRectBeforeDrag.Height);
            SyncSelectionVisuals();
        }
        else if (_dragMode == SelectionDragMode.Drawing)
        {
            ContinueInlineDraw(new System.Windows.Point(
                Math.Clamp(pt.X - _currentRect.X, 0, _currentRect.Width),
                Math.Clamp(pt.Y - _currentRect.Y, 0, _currentRect.Height)));
        }
        else
        {
            // Resizing selection via 8 handles
            double l = _originRectBeforeDrag.Left, t = _originRectBeforeDrag.Top;
            double r = _originRectBeforeDrag.Right, b = _originRectBeforeDrag.Bottom;
            double dx = pt.X - _startPoint.X, dy = pt.Y - _startPoint.Y;

            if (_dragMode is SelectionDragMode.ResizeW or SelectionDragMode.ResizeNW or SelectionDragMode.ResizeSW)
                l = Math.Clamp(l + dx, 0, r - 20);
            if (_dragMode is SelectionDragMode.ResizeE or SelectionDragMode.ResizeNE or SelectionDragMode.ResizeSE)
                r = Math.Clamp(r + dx, l + 20, Width);
            if (_dragMode is SelectionDragMode.ResizeN or SelectionDragMode.ResizeNW or SelectionDragMode.ResizeNE)
                t = Math.Clamp(t + dy, 0, b - 20);
            if (_dragMode is SelectionDragMode.ResizeS or SelectionDragMode.ResizeSW or SelectionDragMode.ResizeSE)
                b = Math.Clamp(b + dy, t + 20, Height);

            _currentRect = new Rect(l, t, r - l, b - t);
            SyncSelectionVisuals();
        }
    }

    private void RootCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode == SelectionDragMode.None || _dragStartedWithRightButton) return;
        FinishDrag(wasRightButton: false);
    }

    private void RootCanvas_RightMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode == SelectionDragMode.None || !_dragStartedWithRightButton) return;
        FinishDrag(wasRightButton: true);
    }

    private void FinishDrag(bool wasRightButton)
    {
        var finishedMode = _dragMode;
        _dragMode = SelectionDragMode.None;
        RootCanvas.ReleaseMouseCapture();

        if (finishedMode == SelectionDragMode.Drawing)
        {
            if (_activeElement is System.Windows.Controls.Image mosaicImg && _activeMosaicLocalRect.Width >= 4 && _activeMosaicLocalRect.Height >= 4)
            {
                mosaicImg.Source = CreateRealMosaicTile(_activeMosaicLocalRect.X, _activeMosaicLocalRect.Y, _activeMosaicLocalRect.Width, _activeMosaicLocalRect.Height);
            }
            _activeElement = null;
            _activePolyline = null;
            _activeMosaicLocalRect = Rect.Empty;
            return;
        }
        if (finishedMode != SelectionDragMode.CreateNew) return;

        // Right-click without drag = cancel screenshot (classic intuitive exit!)
        if (wasRightButton && !_hasDragged && !_windowSnapMode)
        {
            Complete(CaptureAction.Cancel);
            return;
        }

        if (!_hasDragged && _windowSnapMode && !_hoverWindowDipRect.IsEmpty && _hoverWindowDipRect.Width >= 20)
            _currentRect = _hoverWindowDipRect;

        if (_currentRect.Width < 12 || _currentRect.Height < 12)
        {
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            UpdateOverlayGeometry(Rect.Empty);
            return;
        }

        // 1. Record Mode -> Enter Windows 11 style Record Prep state (adjust bounds + mic + countdown -> click Start!)
        if (_showModeSwitcher && ModeRecord.IsChecked == true)
        {
            _inRecordPrepState = true;
            TopModeBar.Visibility = Visibility.Collapsed;
            SyncSelectionVisuals();
            return;
        }

        // 2. Long Screenshot Mode -> trigger immediately
        if (_showModeSwitcher && ModeLong.IsChecked == true)
        {
            Complete(CaptureAction.LongScreenshot);
            return;
        }

        // 3. Right-drag (or Ctrl+Left-drag) -> Enter WeChat-style inline annotation & resize mode right on screen!
        bool holdCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (wasRightButton || holdCtrl || (!_showModeSwitcher && !_autoTranslateOnRelease))
        {
            EnterInlineAnnotationState();
            return;
        }

        // 4. Left-drag -> Instant zero-click completion!
        if (_showModeSwitcher)
            Complete(CaptureAction.Copy);
        else
            Complete(CaptureAction.Translate);
    }

    private void EnterInlineAnnotationState()
    {
        _inEditState = true;
        AnnotationCanvas.Visibility = Visibility.Visible;
        TopModeBar.Visibility = Visibility.Collapsed;
        SyncSelectionVisuals();
    }

    // ===== Inline Annotation Tools (Rect, Ellipse, True Filled Arrow, Pen, Highlight, Real Pixel Mosaic, Text, Number) =====
    private void InlineTool_Click(object sender, RoutedEventArgs e)
    {
        var clicked = sender switch
        {
            var s when ReferenceEquals(s, InlineToolRect) => InlineDrawTool.Rect,
            var s when ReferenceEquals(s, InlineToolEllipse) => InlineDrawTool.Ellipse,
            var s when ReferenceEquals(s, InlineToolArrow) => InlineDrawTool.Arrow,
            var s when ReferenceEquals(s, InlineToolPen) => InlineDrawTool.Pen,
            var s when ReferenceEquals(s, InlineToolHighlight) => InlineDrawTool.Highlight,
            var s when ReferenceEquals(s, InlineToolMosaic) => InlineDrawTool.Mosaic,
            var s when ReferenceEquals(s, InlineToolText) => InlineDrawTool.Text,
            var s when ReferenceEquals(s, InlineToolNumber) => InlineDrawTool.Number,
            _ => InlineDrawTool.None
        };

        // Clicking active tool again toggles it off (returns to move/resize mode)
        if (_activeTool == clicked && sender is System.Windows.Controls.RadioButton rb)
        {
            rb.IsChecked = false;
            _activeTool = InlineDrawTool.None;
            SubStyleBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            _activeTool = clicked;
            SubStyleBar.Visibility = Visibility.Visible;
        }
        PositionFloatingBar(InlineToolbarContainer, preferAbove: false);
    }

    private System.Windows.Media.Color ActiveColor()
    {
        foreach (var rb in new[] { ColRed, ColAmber, ColBlue, ColGreen, ColWhite, ColBlack })
        {
            if (rb.IsChecked == true && rb.Tag is string hex)
                return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)!;
        }
        return System.Windows.Media.Color.FromRgb(255, 69, 58);
    }

    private double ActiveStrokeWidth()
    {
        if (SizeSmall.IsChecked == true) return 2.2;
        if (SizeLarge.IsChecked == true) return 5.5;
        return 3.4;
    }

    private void BeginInlineDraw(System.Windows.Point pt)
    {
        _drawStartLocal = pt;
        var col = ActiveColor();
        var brush = new SolidColorBrush(col);
        double sw = ActiveStrokeWidth();

        if (_activeTool == InlineDrawTool.Number)
        {
            var badge = new Border
            {
                Tag = "StepNumber",
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = brush,
                Child = new TextBlock
                {
                    Text = (_stepCounter++).ToString(),
                    Foreground = col.R > 220 && col.G > 220 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White,
                    FontWeight = FontWeights.Bold,
                    FontSize = 13,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(badge, pt.X - 13);
            Canvas.SetTop(badge, pt.Y - 13);
            AnnotationCanvas.Children.Add(badge);
            _annotationHistory.Push(badge);
            _dragMode = SelectionDragMode.None;
            return;
        }

        if (_activeTool == InlineDrawTool.Text)
        {
            AnnotationCanvas.IsHitTestVisible = true;
            var tb = new System.Windows.Controls.TextBox
            {
                Foreground = brush,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(145, 15, 23, 42)),
                BorderBrush = brush,
                BorderThickness = new Thickness(1),
                FontSize = sw > 4 ? 20 : (sw < 3 ? 13 : 16),
                FontWeight = FontWeights.SemiBold,
                MinWidth = 80,
                Padding = new Thickness(4, 2, 4, 2),
                CaretBrush = System.Windows.Media.Brushes.White
            };
            tb.PreviewKeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter || ke.Key == Key.Escape)
                {
                    ke.Handled = true;
                    if (ke.Key == Key.Escape) tb.Text = "";
                    Keyboard.ClearFocus();
                }
            };
            tb.LostFocus += (_, _) =>
            {
                tb.BorderThickness = new Thickness(0);
                tb.Background = System.Windows.Media.Brushes.Transparent;
                tb.IsHitTestVisible = false;
                AnnotationCanvas.IsHitTestVisible = false;
                if (string.IsNullOrWhiteSpace(tb.Text)) AnnotationCanvas.Children.Remove(tb);
            };
            Canvas.SetLeft(tb, pt.X);
            Canvas.SetTop(tb, pt.Y - 12);
            AnnotationCanvas.Children.Add(tb);
            _annotationHistory.Push(tb);
            tb.Focus();
            _dragMode = SelectionDragMode.None;
            return;
        }

        if (_activeTool == InlineDrawTool.Rect)
        {
            var rect = new System.Windows.Shapes.Rectangle { Stroke = brush, StrokeThickness = sw, Fill = System.Windows.Media.Brushes.Transparent };
            Canvas.SetLeft(rect, pt.X); Canvas.SetTop(rect, pt.Y);
            AnnotationCanvas.Children.Add(rect);
            _activeElement = rect;
            _annotationHistory.Push(rect);
        }
        else if (_activeTool == InlineDrawTool.Ellipse)
        {
            var ell = new Ellipse { Stroke = brush, StrokeThickness = sw, Fill = System.Windows.Media.Brushes.Transparent };
            Canvas.SetLeft(ell, pt.X); Canvas.SetTop(ell, pt.Y);
            AnnotationCanvas.Children.Add(ell);
            _activeElement = ell;
            _annotationHistory.Push(ell);
        }
        else if (_activeTool == InlineDrawTool.Arrow)
        {
            var path = new System.Windows.Shapes.Path { Fill = brush, Stroke = brush, StrokeThickness = 1 };
            AnnotationCanvas.Children.Add(path);
            _activeElement = path;
            _annotationHistory.Push(path);
        }
        else if (_activeTool == InlineDrawTool.Pen || _activeTool == InlineDrawTool.Highlight)
        {
            bool hi = _activeTool == InlineDrawTool.Highlight;
            var pBrush = hi ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(100, col.R, col.G, col.B)) : brush;
            var pl = new Polyline
            {
                Stroke = pBrush,
                StrokeThickness = hi ? sw * 5 : sw,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            pl.Points.Add(pt);
            AnnotationCanvas.Children.Add(pl);
            _activePolyline = pl;
            _annotationHistory.Push(pl);
        }
        else if (_activeTool == InlineDrawTool.Mosaic)
        {
            // Real pixel-block mosaic image container
            var img = new System.Windows.Controls.Image { Stretch = Stretch.Fill };
            Canvas.SetLeft(img, pt.X); Canvas.SetTop(img, pt.Y);
            AnnotationCanvas.Children.Add(img);
            _activeElement = img;
            _annotationHistory.Push(img);
        }
    }

    private void ContinueInlineDraw(System.Windows.Point pt)
    {
        if (_activeElement is System.Windows.Shapes.Rectangle rect)
        {
            Canvas.SetLeft(rect, Math.Min(_drawStartLocal.X, pt.X));
            Canvas.SetTop(rect, Math.Min(_drawStartLocal.Y, pt.Y));
            rect.Width = Math.Abs(pt.X - _drawStartLocal.X);
            rect.Height = Math.Abs(pt.Y - _drawStartLocal.Y);
        }
        else if (_activeElement is Ellipse ell)
        {
            Canvas.SetLeft(ell, Math.Min(_drawStartLocal.X, pt.X));
            Canvas.SetTop(ell, Math.Min(_drawStartLocal.Y, pt.Y));
            ell.Width = Math.Abs(pt.X - _drawStartLocal.X);
            ell.Height = Math.Abs(pt.Y - _drawStartLocal.Y);
        }
        else if (_activeElement is System.Windows.Shapes.Path arrowPath)
        {
            arrowPath.Data = BuildCleanArrowGeometry(_drawStartLocal, pt, ActiveStrokeWidth());
        }
        else if (_activePolyline != null)
        {
            _activePolyline.Points.Add(pt);
        }
        else if (_activeElement is System.Windows.Controls.Image mosaicImg)
        {
            double x = Math.Min(_drawStartLocal.X, pt.X);
            double y = Math.Min(_drawStartLocal.Y, pt.Y);
            double w = Math.Max(4, Math.Abs(pt.X - _drawStartLocal.X));
            double h = Math.Max(4, Math.Abs(pt.Y - _drawStartLocal.Y));
            Canvas.SetLeft(mosaicImg, x);
            Canvas.SetTop(mosaicImg, y);
            mosaicImg.Width = w;
            mosaicImg.Height = h;
            _activeMosaicLocalRect = new Rect(x, y, w, h);

            long now = Environment.TickCount64;
            if (now - _lastMosaicTickMs >= 24)
            {
                _lastMosaicTickMs = now;
                mosaicImg.Source = CreateRealMosaicTile(x, y, w, h);
            }
        }
    }

    private static Geometry BuildCleanArrowGeometry(System.Windows.Point p1, System.Windows.Point p2, double thickness)
    {
        var vec = p2 - p1;
        double len = vec.Length;
        if (len < 4) return Geometry.Empty;

        vec.Normalize();
        var perp = new Vector(-vec.Y, vec.X);

        double headLen = Math.Min(len * 0.55, 11 + thickness * 2.5);
        double headHalfW = 5 + thickness * 1.4;
        double tailHalfW = Math.Max(1.0, thickness * 0.35);
        double neckHalfW = Math.Max(1.8, thickness * 0.65);

        var neckPt = p2 - vec * headLen;
        var fig = new PathFigure { StartPoint = p1 + perp * tailHalfW, IsClosed = true, IsFilled = true };
        fig.Segments.Add(new LineSegment(neckPt + perp * neckHalfW, true));
        fig.Segments.Add(new LineSegment(neckPt + perp * headHalfW, true));
        fig.Segments.Add(new LineSegment(p2, true));
        fig.Segments.Add(new LineSegment(neckPt - perp * headHalfW, true));
        fig.Segments.Add(new LineSegment(neckPt - perp * neckHalfW, true));
        fig.Segments.Add(new LineSegment(p1 - perp * tailHalfW, true));

        return new PathGeometry(new[] { fig });
    }

    private BitmapSource CreateRealMosaicTile(double localX, double localY, double localW, double localH)
    {
        int px = Math.Clamp((int)Math.Round((_currentRect.X + localX) * _dpiScaleX), 0, _screenBitmap.Width - 1);
        int py = Math.Clamp((int)Math.Round((_currentRect.Y + localY) * _dpiScaleY), 0, _screenBitmap.Height - 1);
        int pw = Math.Clamp((int)Math.Round(localW * _dpiScaleX), 2, _screenBitmap.Width - px);
        int ph = Math.Clamp((int)Math.Round(localH * _dpiScaleY), 2, _screenBitmap.Height - py);

        int blockSize = SizeLarge.IsChecked == true ? 18 : (SizeSmall.IsChecked == true ? 8 : 12);
        int smallW = Math.Max(1, pw / blockSize);
        int smallH = Math.Max(1, ph / blockSize);

        using var crop = BitmapHelper.CropBitmap(_screenBitmap, new System.Drawing.Rectangle(px, py, pw, ph));
        using var tiny = new Bitmap(smallW, smallH);
        using (var g1 = Graphics.FromImage(tiny))
        {
            g1.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g1.DrawImage(crop, 0, 0, smallW, smallH);
        }
        using var pixelated = new Bitmap(pw, ph);
        using (var g2 = Graphics.FromImage(pixelated))
        {
            g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g2.DrawImage(tiny, 0, 0, pw, ph);
        }
        return BitmapHelper.ToBitmapSource(pixelated);
    }

    private void BtnInlineUndo_Click(object sender, RoutedEventArgs e)
    {
        while (_annotationHistory.Count > 0)
        {
            var el = _annotationHistory.Pop();
            if (el is Border b && Equals(b.Tag, "StepNumber") && _stepCounter > 1)
                _stepCounter--;
            if (AnnotationCanvas.Children.Contains(el))
            {
                AnnotationCanvas.Children.Remove(el);
                break;
            }
        }
    }

    // ===== Export final selection (compositing inline annotations if any!) =====
    private System.Drawing.Rectangle GetCurrentPixelRect()
    {
        return new System.Drawing.Rectangle(
            _virtualBounds.Left + (int)Math.Round(_currentRect.X * _dpiScaleX),
            _virtualBounds.Top + (int)Math.Round(_currentRect.Y * _dpiScaleY),
            Math.Max(1, (int)Math.Round(_currentRect.Width * _dpiScaleX)),
            Math.Max(1, (int)Math.Round(_currentRect.Height * _dpiScaleY)));
    }

    private Bitmap BuildFinalSelectionBitmap()
    {
        Keyboard.ClearFocus();
        AnnotationCanvas.UpdateLayout();
        var localPxRect = new System.Drawing.Rectangle(
            (int)Math.Round(_currentRect.X * _dpiScaleX),
            (int)Math.Round(_currentRect.Y * _dpiScaleY),
            Math.Max(1, (int)Math.Round(_currentRect.Width * _dpiScaleX)),
            Math.Max(1, (int)Math.Round(_currentRect.Height * _dpiScaleY)));

        var baseCrop = BitmapHelper.CropBitmap(_screenBitmap, localPxRect);
        if (AnnotationCanvas.Children.Count == 0) return baseCrop;

        // Render vector annotations at exact native DPI and composite onto cropped bitmap
        double dpiX = 96.0 * _dpiScaleX;
        double dpiY = 96.0 * _dpiScaleY;
        var rtb = new RenderTargetBitmap(baseCrop.Width, baseCrop.Height, dpiX, dpiY, PixelFormats.Pbgra32);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var vb = new VisualBrush(AnnotationCanvas) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            dc.DrawRectangle(vb, null, new Rect(0, 0, _currentRect.Width, _currentRect.Height));
        }
        rtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        ms.Position = 0;
        using var overlayBmp = new Bitmap(ms);

        using (var g = Graphics.FromImage(baseCrop))
        {
            g.DrawImage(overlayBmp, 0, 0, baseCrop.Width, baseCrop.Height);
        }
        return baseCrop;
    }

    private void Complete(CaptureAction action)
    {
        Bitmap? cropped = (action == CaptureAction.Cancel || action == CaptureAction.LongScreenshot || action == CaptureAction.ScreenRecord || action == CaptureAction.DelayedCapture)
            ? null
            : BuildFinalSelectionBitmap();

        var screenRect = new Rect(
            Left + _currentRect.X,
            Top + _currentRect.Y,
            _currentRect.Width,
            _currentRect.Height);

        var pixelRect = GetCurrentPixelRect();
        bool micEnabled = ChkMicPrep.IsChecked == true;
        string micDev = CmbMicPrep.SelectedItem?.ToString() ?? _settings.RecordMicDevice;
        bool useCountdown = ChkCountdownPrep.IsChecked == true;

        Hide();
        CaptureCompleted?.Invoke(this, new CaptureCompletedEventArgs
        {
            Action = action,
            CroppedBitmap = cropped,
            SelectionDipRect = screenRect,
            SelectionPixelRect = pixelRect,
            RecordMicEnabled = micEnabled,
            RecordMicDevice = micDev,
            RecordUseCountdown = useCountdown
        });
        Close();
    }

    private void BtnStartRecordNow_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.ScreenRecord);
    private void BtnTranslate_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Translate);
    private void BtnOcrOnly_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.OcrOnly);
    private void BtnPin_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Pin);
    private void BtnCopy_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Copy);
    private void BtnSave_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Save);
    private void BtnFullscreen_Click(object sender, RoutedEventArgs e)
    {
        _currentRect = new Rect(0, 0, Width, Height);
        if (_showModeSwitcher && ModeRecord.IsChecked == true)
        {
            _inRecordPrepState = true;
            TopModeBar.Visibility = Visibility.Collapsed;
            SyncSelectionVisuals();
            return;
        }
        Complete(_showModeSwitcher ? CaptureAction.Copy : (_autoTranslateOnRelease ? CaptureAction.Translate : CaptureAction.Copy));
    }
    private void BtnDelay3s_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.DelayedCapture);
    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Complete(CaptureAction.Cancel);

    private static bool MatchKey(Key pressed, string configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return false;
        var s = configured.Trim().ToUpperInvariant();
        if (s is "ENTER" or "RETURN")
            return pressed == Key.Return || pressed == Key.Enter;
        if (s.Length == 1 && char.IsDigit(s[0]))
            return pressed.ToString() == "D" + s || pressed.ToString() == "NumPad" + s;
        return pressed.ToString().Equals(s, StringComparison.OrdinalIgnoreCase);
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var actualKey = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : (e.Key == Key.System ? e.SystemKey : e.Key);

        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
        {
            if (actualKey == Key.Escape) Keyboard.ClearFocus();
            return;
        }

        if (actualKey == Key.Escape) { Complete(CaptureAction.Cancel); return; }

        if (actualKey == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && _inEditState)
        {
            BtnInlineUndo_Click(sender, e);
            return;
        }

        if (actualKey == Key.C && _currentRect.Width < 8)
        {
            BitmapHelper.SafeSetClipboardText(_hoverHex);
            HintText.Text = $"💧 已复制颜色 {_hoverHex}！继续框选或按 Esc 退出";
            return;
        }

        if (_inRecordPrepState && (actualKey == Key.Enter || actualKey == Key.Return))
        {
            Complete(CaptureAction.ScreenRecord);
            return;
        }

        if (_inEditState)
        {
            if (MatchKey(actualKey, _keys.Rectangle)) { InlineToolRect.IsChecked = true; InlineTool_Click(InlineToolRect, e); }
            else if (MatchKey(actualKey, _keys.Ellipse)) { InlineToolEllipse.IsChecked = true; InlineTool_Click(InlineToolEllipse, e); }
            else if (MatchKey(actualKey, _keys.Arrow)) { InlineToolArrow.IsChecked = true; InlineTool_Click(InlineToolArrow, e); }
            else if (MatchKey(actualKey, _keys.Brush)) { InlineToolPen.IsChecked = true; InlineTool_Click(InlineToolPen, e); }
            else if (MatchKey(actualKey, _keys.Mosaic)) { InlineToolMosaic.IsChecked = true; InlineTool_Click(InlineToolMosaic, e); }
            else if (MatchKey(actualKey, _keys.Text)) { InlineToolText.IsChecked = true; InlineTool_Click(InlineToolText, e); }
            else if (MatchKey(actualKey, _keys.Highlight)) { InlineToolHighlight.IsChecked = true; InlineTool_Click(InlineToolHighlight, e); }
            else if (MatchKey(actualKey, _keys.NumberStep)) { InlineToolNumber.IsChecked = true; InlineTool_Click(InlineToolNumber, e); }
            else if (MatchKey(actualKey, _keys.CopyClipboard)) Complete(CaptureAction.Copy);
            else if (MatchKey(actualKey, _keys.Translate)) Complete(CaptureAction.Translate);
            else if (MatchKey(actualKey, _keys.ExtractText)) Complete(CaptureAction.OcrOnly);
            else if (MatchKey(actualKey, _keys.Pin)) Complete(CaptureAction.Pin);
            else if (MatchKey(actualKey, _keys.SaveAs)) Complete(CaptureAction.Save);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _screenBitmap.Dispose();
        base.OnClosed(e);
    }
}
