using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class RecordingBarWindow : Window
{
    private readonly ScreenRecorderService _recorder;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _sw = new();
    private bool _stopping;

    public event Action<string>? RecordingSaved;

    public RecordingBarWindow(ScreenRecorderService recorder, bool micEnabled, string micName, double left, double top)
    {
        InitializeComponent();
        _recorder = recorder;
        MicBadge.Text = micEnabled && !string.IsNullOrWhiteSpace(micName)
            ? $"🎙️ {(micName.Length > 16 ? micName[..16] + "…" : micName)}"
            : "🔇 仅画面（无麦克风）";

        Left = Math.Max(20, left);
        Top = Math.Max(10, top);

        _sw.Start();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) =>
        {
            TimerText.Text = _sw.Elapsed.ToString(@"mm\:ss");
            RecDot.Opacity = RecDot.Opacity > 0.5 ? 0.25 : 1.0;
        };
        _timer.Start();
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        if (_stopping) return;
        _stopping = true;
        _timer.Stop();
        BtnStop.IsEnabled = false;
        BtnStop.Content = "正在封装 MP4...";

        var outPath = await _recorder.StopRecordingAsync();
        Close();

        if (!string.IsNullOrWhiteSpace(outPath) && File.Exists(outPath))
        {
            RecordingSaved?.Invoke(outPath);
        }
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) BtnStop_Click(sender, e);
    }
}
