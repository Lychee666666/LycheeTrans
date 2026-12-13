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
        _startPt = e.GetPosition(DrawCanvas);

        if (ToolColorPick.IsChecked == true)
        {
            int px = Math.Clamp((int)(_startPt.X * _sourceBitmap.Width / Math.Max(1, DrawCanvas.Width)), 0, _sourceBitmap.Width - 1);
            int py = Math.Clamp((int)(_startPt.Y * _sourceBitmap.Height / Math.Max(1, DrawCanvas.Height)), 0, _sourceBitmap.Height - 1);
            var c = _sourceBitmap.GetPixel(px, py);
            var hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            System.Windows.Clipboard.SetText(hex);
            StatusText.Text = $"💧 已取色并复制 HEX：{hex}  (RGB: {c.R}, {c.G}, {c.B})";
            return;
        }

        if (ToolNumber.IsChecked == true)
        {
            var badge = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = CurrentBrush(),
                Child = new TextBlock
                {
                    Text = (_stepCounter++).ToString(),
                    Foreground = System.Windows.Media.Brushes.White,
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
            tb.LostFocus += (_, _) =>
            {
                tb.BorderThickness = new Thickness(0);
                tb.Background = System.Windows.Media.Brushes.Transparent;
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
            var line = new Line
            {
                Stroke = CurrentBrush(),
                StrokeThickness = 3.5,
                StrokeEndLineCap = PenLineCap.Triangle,
                X1 = _startPt.X,
                Y1 = _startPt.Y,
                X2 = _startPt.X,
                Y2 = _startPt.Y
            };
            DrawCanvas.Children.Add(line);
            _activeShape = line;
            _history.Push(line);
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
            var rect = new System.Windows.Shapes.Rectangle
            {
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(245, 30, 41, 59)),
                Stroke = System.Windows.Media.Brushes.Transparent
            };
            Canvas.SetLeft(rect, _startPt.X);
            Canvas.SetTop(rect, _startPt.Y);
            DrawCanvas.Children.Add(rect);
            _activeShape = rect;
            _history.Push(rect);
        }
    }

    private void DrawCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_drawing) return;
        var pt = e.GetPosition(DrawCanvas);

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
        else if (_activeShape is Line line)
        {
            line.X2 = pt.X;
            line.Y2 = pt.Y;
        }
        else if (_activePolyline != null)
        {
            _activePolyline.Points.Add(pt);
        }
    }

    private void DrawCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_drawing) return;
        _drawing = false;
        DrawCanvas.ReleaseMouseCapture();
        _activeShape = null;
        _activePolyline = null;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_history.Count > 0)
        {
            var el = _history.Pop();
            DrawCanvas.Children.Remove(el);
        }
    }

    private Bitmap RenderAnnotatedBitmap()
    {
        Keyboard.ClearFocus();
        var size = new System.Windows.Size(DrawCanvas.Width, DrawCanvas.Height);
        DrawCanvas.Measure(size);
        DrawCanvas.Arrange(new Rect(size));

        var rtb = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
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
        if (s.Length == 1 && char.IsDigit(s[0]))
            return pressed.ToString() == "D" + s || pressed.ToString() == "NumPad" + s;
        if (s.Length == 1 && char.IsLetter(s[0]))
            return pressed.ToString().Equals(s, StringComparison.OrdinalIgnoreCase);
        return pressed.ToString().Equals(s, StringComparison.OrdinalIgnoreCase);
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;

        if (e.Key == Key.Escape) { Close(); return; }
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { Undo_Click(sender, e); return; }

        if (MatchKey(e.Key, _keys.Rectangle)) ToolRect.IsChecked = true;
        else if (MatchKey(e.Key, _keys.Ellipse)) ToolEllipse.IsChecked = true;
        else if (MatchKey(e.Key, _keys.Arrow)) ToolArrow.IsChecked = true;
        else if (MatchKey(e.Key, _keys.Brush)) ToolPen.IsChecked = true;
        else if (MatchKey(e.Key, _keys.Mosaic)) ToolMosaic.IsChecked = true;
        else if (MatchKey(e.Key, _keys.Text)) ToolText.IsChecked = true;
        else if (MatchKey(e.Key, _keys.Highlight)) ToolHighlight.IsChecked = true;
        else if (MatchKey(e.Key, _keys.NumberStep)) ToolNumber.IsChecked = true;
        else if (MatchKey(e.Key, _keys.ColorPicker)) ToolColorPick.IsChecked = true;
        else if (MatchKey(e.Key, _keys.CopyClipboard)) Copy_Click(sender, e);
        else if (MatchKey(e.Key, _keys.SaveAs)) Save_Click(sender, e);
        else if (MatchKey(e.Key, _keys.Pin)) Pin_Click(sender, e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _sourceBitmap.Dispose();
        base.OnClosed(e);
    }
}
