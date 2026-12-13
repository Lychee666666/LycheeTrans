using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapTrans.Helpers;
using SnapTrans.Models;

namespace SnapTrans.Windows;

public partial class AnnotateWindow : Window
{
    private readonly Bitmap _sourceBitmap;
    private readonly ToolbarShortcuts _keys;
    private readonly Action<Bitmap>? _onPin;
    private readonly Action<Bitmap>? _onSavedOrCopied;
    private readonly Stack<UIElement> _history = new();

    private System.Windows.Point _startPt;
    private UIElement? _activeShape;
    private Polyline? _activePolyline;
    private Rect _activeMosaicRect;
    private long _lastMosaicTickMs;
    private bool _drawing;
    private int _stepCounter = 1;

    public AnnotateWindow(
        Bitmap bitmap,
        ToolbarShortcuts keys,
        Action<Bitmap>? onPin = null,
        Action<Bitmap>? onSavedOrCopied = null)
    {
        InitializeComponent();
        _sourceBitmap = (Bitmap)bitmap.Clone();
        _keys = keys;
        _onPin = onPin;
        _onSavedOrCopied = onSavedOrCopied;

        var src = BitmapHelper.ToBitmapSource(_sourceBitmap);
        BgImage.Source = src;
        DrawCanvas.Width = src.Width;
        DrawCanvas.Height = src.Height;

        StatusText.Text = $"快捷键：矩形[{_keys.Rectangle}] 椭圆[{_keys.Ellipse}] 箭头[{_keys.Arrow}] 画笔[{_keys.Brush}] 马赛克[{_keys.Mosaic}] 文字[{_keys.Text}] 荧光笔[{_keys.Highlight}] 序号[{_keys.NumberStep}] 取色[{_keys.ColorPicker}] · 复制[{_keys.CopyClipboard}] 另存[{_keys.SaveAs}] 贴图[{_keys.Pin}]";
    }

    private System.Windows.Media.Color CurrentColor()
    {
        var hex = (ColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "#EF4444";
        return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)!;
    }

    private System.Windows.Media.Brush CurrentBrush() => new SolidColorBrush(CurrentColor());

    private void DrawCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
        {
            Keyboard.ClearFocus();
            return;
        }

        _startPt = e.GetPosition(DrawCanvas);

        if (ToolColorPick.IsChecked == true)
        {
            int px = Math.Clamp((int)(_startPt.X * _sourceBitmap.Width / Math.Max(1, DrawCanvas.Width)), 0, _sourceBitmap.Width - 1);
            int py = Math.Clamp((int)(_startPt.Y * _sourceBitmap.Height / Math.Max(1, DrawCanvas.Height)), 0, _sourceBitmap.Height - 1);
            var c = _sourceBitmap.GetPixel(px, py);
            var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            BitmapHelper.SafeSetClipboardText(hex);
            StatusText.Text = $"💧 已取色并复制 HEX：{hex}  (RGB: {c.R}, {c.G}, {c.B})";
            return;
        }

        if (ToolNumber.IsChecked == true)
        {
            var col = CurrentColor();
            var badge = new Border
            {
                Tag = "StepNumber",
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(col),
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
            Canvas.SetLeft(badge, _startPt.X - 13);
            Canvas.SetTop(badge, _startPt.Y - 13);
            DrawCanvas.Children.Add(badge);
            _history.Push(badge);
            return;
        }

        if (ToolText.IsChecked == true)
        {
            var tb = new System.Windows.Controls.TextBox
            {
                Foreground = CurrentBrush(),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 15, 23, 42)),
                BorderBrush = CurrentBrush(),
                BorderThickness = new Thickness(1),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                MinWidth = 90,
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
                if (string.IsNullOrWhiteSpace(tb.Text)) DrawCanvas.Children.Remove(tb);
            };
            Canvas.SetLeft(tb, _startPt.X);
            Canvas.SetTop(tb, _startPt.Y - 12);
            DrawCanvas.Children.Add(tb);
            _history.Push(tb);
            tb.Focus();
            return;
        }

        _drawing = true;
        DrawCanvas.CaptureMouse();

        if (ToolRect.IsChecked == true)
        {
            var rect = new System.Windows.Shapes.Rectangle
            {
                Stroke = CurrentBrush(),
                StrokeThickness = 3,
                Fill = System.Windows.Media.Brushes.Transparent
            };
            Canvas.SetLeft(rect, _startPt.X);
            Canvas.SetTop(rect, _startPt.Y);
            DrawCanvas.Children.Add(rect);
            _activeShape = rect;
            _history.Push(rect);
        }
        else if (ToolEllipse.IsChecked == true)
        {
            var ell = new Ellipse
            {
                Stroke = CurrentBrush(),
                StrokeThickness = 3,
                Fill = System.Windows.Media.Brushes.Transparent
            };
            Canvas.SetLeft(ell, _startPt.X);
            Canvas.SetTop(ell, _startPt.Y);
            DrawCanvas.Children.Add(ell);
            _activeShape = ell;
            _history.Push(ell);
        }
        else if (ToolArrow.IsChecked == true)
        {
            var brush = CurrentBrush();
            var path = new System.Windows.Shapes.Path
            {
                Fill = brush,
                Stroke = brush,
                StrokeThickness = 1
            };
            DrawCanvas.Children.Add(path);
            _activeShape = path;
            _history.Push(path);
        }
        else if (ToolPen.IsChecked == true || ToolHighlight.IsChecked == true)
        {
            bool isHi = ToolHighlight.IsChecked == true;
            var col = CurrentColor();
            var brush = isHi
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(105, col.R, col.G, col.B))
                : new SolidColorBrush(col);
            var pl = new Polyline
            {
                Stroke = brush,
                StrokeThickness = isHi ? 16 : 3,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            pl.Points.Add(_startPt);
            DrawCanvas.Children.Add(pl);
            _activePolyline = pl;
            _history.Push(pl);
        }
        else if (ToolMosaic.IsChecked == true)
        {
            var img = new System.Windows.Controls.Image { Stretch = Stretch.Fill };
            Canvas.SetLeft(img, _startPt.X);
            Canvas.SetTop(img, _startPt.Y);
            DrawCanvas.Children.Add(img);
            _activeShape = img;
            _history.Push(img);
        }
    }

    private void DrawCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_drawing) return;
        var pt = e.GetPosition(DrawCanvas);
        pt.X = Math.Clamp(pt.X, 0, DrawCanvas.Width);
        pt.Y = Math.Clamp(pt.Y, 0, DrawCanvas.Height);

        if (_activeShape is System.Windows.Shapes.Rectangle rect)
        {
            Canvas.SetLeft(rect, Math.Min(_startPt.X, pt.X));
            Canvas.SetTop(rect, Math.Min(_startPt.Y, pt.Y));
            rect.Width = Math.Abs(pt.X - _startPt.X);
            rect.Height = Math.Abs(pt.Y - _startPt.Y);
        }
        else if (_activeShape is Ellipse ell)
        {
            Canvas.SetLeft(ell, Math.Min(_startPt.X, pt.X));
            Canvas.SetTop(ell, Math.Min(_startPt.Y, pt.Y));
            ell.Width = Math.Abs(pt.X - _startPt.X);
            ell.Height = Math.Abs(pt.Y - _startPt.Y);
        }
        else if (_activeShape is System.Windows.Shapes.Path arrowPath)
        {
            arrowPath.Data = BuildCleanArrowGeometry(_startPt, pt, 3.4);
        }
        else if (_activePolyline != null)
        {
            _activePolyline.Points.Add(pt);
        }
        else if (_activeShape is System.Windows.Controls.Image mosaicImg)
        {
            double x = Math.Min(_startPt.X, pt.X);
            double y = Math.Min(_startPt.Y, pt.Y);
            double w = Math.Max(4, Math.Abs(pt.X - _startPt.X));
            double h = Math.Max(4, Math.Abs(pt.Y - _startPt.Y));
            Canvas.SetLeft(mosaicImg, x);
            Canvas.SetTop(mosaicImg, y);
            mosaicImg.Width = w;
            mosaicImg.Height = h;
            _activeMosaicRect = new Rect(x, y, w, h);

            long now = Environment.TickCount64;
            if (now - _lastMosaicTickMs >= 24)
            {
                _lastMosaicTickMs = now;
                mosaicImg.Source = CreateRealMosaicTile(x, y, w, h);
            }
        }
    }

    private void DrawCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_drawing) return;
        _drawing = false;
        DrawCanvas.ReleaseMouseCapture();

        if (_activeShape is System.Windows.Controls.Image mosaicImg && _activeMosaicRect.Width >= 4 && _activeMosaicRect.Height >= 4)
        {
            mosaicImg.Source = CreateRealMosaicTile(_activeMosaicRect.X, _activeMosaicRect.Y, _activeMosaicRect.Width, _activeMosaicRect.Height);
        }
        _activeShape = null;
        _activePolyline = null;
        _activeMosaicRect = Rect.Empty;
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

    private BitmapSource CreateRealMosaicTile(double canvasX, double canvasY, double canvasW, double canvasH)
    {
        double sx = _sourceBitmap.Width / Math.Max(1.0, DrawCanvas.Width);
        double sy = _sourceBitmap.Height / Math.Max(1.0, DrawCanvas.Height);
        int px = Math.Clamp((int)Math.Round(canvasX * sx), 0, _sourceBitmap.Width - 1);
        int py = Math.Clamp((int)Math.Round(canvasY * sy), 0, _sourceBitmap.Height - 1);
        int pw = Math.Clamp((int)Math.Round(canvasW * sx), 2, _sourceBitmap.Width - px);
        int ph = Math.Clamp((int)Math.Round(canvasH * sy), 2, _sourceBitmap.Height - py);

        int blockSize = 12;
        int smallW = Math.Max(1, pw / blockSize);
        int smallH = Math.Max(1, ph / blockSize);

        using var crop = BitmapHelper.CropBitmap(_sourceBitmap, new System.Drawing.Rectangle(px, py, pw, ph));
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

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        while (_history.Count > 0)
        {
            var el = _history.Pop();
            if (el is Border b && Equals(b.Tag, "StepNumber") && _stepCounter > 1)
                _stepCounter--;
            if (DrawCanvas.Children.Contains(el))
            {
                DrawCanvas.Children.Remove(el);
                break;
            }
        }
    }

    private Bitmap RenderAnnotatedBitmap()
    {
        Keyboard.ClearFocus();
        DrawCanvas.UpdateLayout();
        var size = new System.Windows.Size(DrawCanvas.Width, DrawCanvas.Height);
        DrawCanvas.Measure(size);
        DrawCanvas.Arrange(new Rect(size));

        var rtb = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(size.Width)), Math.Max(1, (int)Math.Round(size.Height)), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(DrawCanvas);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        ms.Position = 0;
        return new Bitmap(ms);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        using var bmp = RenderAnnotatedBitmap();
        BitmapHelper.CopyBitmapToClipboard(bmp);
        _onSavedOrCopied?.Invoke((Bitmap)bmp.Clone());
        Close();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        using var bmp = RenderAnnotatedBitmap();
        if (BitmapHelper.SaveBitmapWithDialog(bmp) != null)
            _onSavedOrCopied?.Invoke((Bitmap)bmp.Clone());
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        var bmp = RenderAnnotatedBitmap();
        _onPin?.Invoke(bmp);
        Close();
    }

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
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;

        var actualKey = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : (e.Key == Key.System ? e.SystemKey : e.Key);

        if (actualKey == Key.Escape) { Close(); return; }
        if (actualKey == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { Undo_Click(sender, e); return; }

        if (MatchKey(actualKey, _keys.Rectangle)) ToolRect.IsChecked = true;
        else if (MatchKey(actualKey, _keys.Ellipse)) ToolEllipse.IsChecked = true;
        else if (MatchKey(actualKey, _keys.Arrow)) ToolArrow.IsChecked = true;
        else if (MatchKey(actualKey, _keys.Brush)) ToolPen.IsChecked = true;
        else if (MatchKey(actualKey, _keys.Mosaic)) ToolMosaic.IsChecked = true;
        else if (MatchKey(actualKey, _keys.Text)) ToolText.IsChecked = true;
        else if (MatchKey(actualKey, _keys.Highlight)) ToolHighlight.IsChecked = true;
        else if (MatchKey(actualKey, _keys.NumberStep)) ToolNumber.IsChecked = true;
        else if (MatchKey(actualKey, _keys.ColorPicker)) ToolColorPick.IsChecked = true;
        else if (MatchKey(actualKey, _keys.CopyClipboard)) Copy_Click(sender, e);
        else if (MatchKey(actualKey, _keys.SaveAs)) Save_Click(sender, e);
        else if (MatchKey(actualKey, _keys.Pin)) Pin_Click(sender, e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _sourceBitmap.Dispose();
        base.OnClosed(e);
    }
}
