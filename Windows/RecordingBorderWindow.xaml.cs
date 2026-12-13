using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class RecordingBorderWindow : Window
{
    public RecordingBorderWindow(Rect selectionDipRect)
    {
        InitializeComponent();
        // Position 3px OUTSIDE the recorded area so the red dashed border is NEVER captured in the video!
        const double pad = 3.0;
        Left = selectionDipRect.Left - pad;
        Top = selectionDipRect.Top - pad;
        Width = selectionDipRect.Width + pad * 2;
        Height = selectionDipRect.Height + pad * 2;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetWindowClickThrough(hwnd, true);
        };
    }

    public void ShowCountdown(int number)
    {
        CountdownDisc.Visibility = Visibility.Visible;
        CountdownNumber.Text = number.ToString();
        BorderRect.Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 210, 255));
    }

    public void HideCountdownAndSetRecording()
    {
        CountdownDisc.Visibility = Visibility.Collapsed;
        BorderRect.Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
        BorderRect.StrokeDashArray = new DoubleCollection { 6, 3 };
    }

    public void SetPausedVisual(bool paused)
    {
        BorderRect.Stroke = new SolidColorBrush(paused
            ? System.Windows.Media.Color.FromRgb(245, 158, 11)
            : System.Windows.Media.Color.FromRgb(239, 68, 68));
    }
}
