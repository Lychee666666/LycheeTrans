using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class RecordingBarWindow : Window
{
    private readonly ScreenRecorderService _recorder;
    private readonly RecordingBorderWindow _borderWindow;
    private readonly Rectangle _pixelRect;
    private readonly bool _micEnabled;
    private readonly string _micName;
    private readonly string _saveDir;
    private readonly bool _useCountdown;

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _sw = new();
    private readonly CancellationTokenSource _countdownCts = new();
    private bool _stopping;
    private bool _recordingStarted;

    public event Action<string>? RecordingSaved;

    public RecordingBarWindow(
        ScreenRecorderService recorder,
        Rectangle pixelRect,
        Rect dipRect,
        bool micEnabled,
        string micName,
        string saveDir,
        bool useCountdown)
    {
        InitializeComponent();
        _recorder = recorder;
        _pixelRect = pixelRect;
        _micEnabled = micEnabled;
        _micName = micName;
        _saveDir = saveDir;
        _useCountdown = useCountdown;

        _borderWindow = new RecordingBorderWindow(dipRect);

        MicBadge.Text = micEnabled && !string.IsNullOrWhiteSpace(micName)
            ? $"🎙️ {(micName.Length > 15 ? micName[..15] + "…" : micName)}"
            : "🔇 仅画面";

        // Place bar safely OUTSIDE the capture area (prefer above; if too close to top, place below)
        var workArea = SystemParameters.WorkArea;
        double barTop = dipRect.Top - 58;
        if (barTop < workArea.Top + 6)
            barTop = dipRect.Bottom + 10;
        if (barTop + 52 > workArea.Bottom)
            barTop = workArea.Top + 10;

        Left = Math.Clamp(dipRect.Left + (dipRect.Width - 420) / 2, workArea.Left + 10, Math.Max(workArea.Left + 10, workArea.Right - 460));
        Top = barTop;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) =>
        {
            TimerText.Text = _sw.Elapsed.ToString(@"mm\:ss");
            if (!_recorder.IsPaused)
                RecDot.Opacity = RecDot.Opacity > 0.5 ? 0.25 : 1.0;
        };

        Loaded += async (_, _) => await BeginSequenceAsync();
    }

    private async Task BeginSequenceAsync()
    {
        _borderWindow.Show();

        if (_useCountdown)
        {
            RecDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 210, 255));
            for (int n = 3; n >= 1; n--)
            {
                if (_countdownCts.IsCancellationRequested || _stopping) return;
                TimerText.Text = $"准备 {n}s";
                _borderWindow.ShowCountdown(n);
                try
                {
                    await Task.Delay(1000, _countdownCts.Token);
                }
                catch (TaskCanceledException)
                {
                    return;
                }
            }
        }

        if (_stopping) return;
        _borderWindow.HideCountdownAndSetRecording();

        // Brief yield so countdown disc vanishes completely before first captured frame!
        await Task.Delay(120);

        var (started, msg) = await _recorder.StartRecordingAsync(_pixelRect, _micEnabled, _micName, _saveDir);
        if (!started)
        {
            _borderWindow.Close();
            Close();
            System.Windows.MessageBox.Show(msg, "录屏启动失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_recorder.MicFellBackToMuted)
            MicBadge.Text = "🔇 麦克风不可用(仅画面)";

        _recordingStarted = true;
        RecDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 69, 58));
        BtnPause.IsEnabled = true;
        BtnStop.IsEnabled = true;
        _sw.Restart();
        TimerText.Text = "00:00";
        _timer.Start();
    }

    private async void BtnPause_Click(object sender, RoutedEventArgs e)
    {
        if (!_recordingStarted || _stopping) return;
        BtnPause.IsEnabled = false;

        if (!_recorder.IsPaused)
        {
            _sw.Stop();
            await _recorder.PauseAsync();
            RecDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));
            RecDot.Opacity = 1.0;
            BtnPause.Content = "▶ 继续";
            _borderWindow.SetPausedVisual(true);
        }
        else
        {
            if (await _recorder.ResumeAsync())
            {
                _sw.Start();
                RecDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 69, 58));
                BtnPause.Content = "⏸ 暂停";
                _borderWindow.SetPausedVisual(false);
            }
        }

        BtnPause.IsEnabled = true;
    }

    private async void BtnDiscard_Click(object sender, RoutedEventArgs e)
    {
        if (_stopping) return;
        _stopping = true;
        _countdownCts.Cancel();
        _timer.Stop();
        _sw.Stop();
        BtnPause.IsEnabled = false;
        BtnStop.IsEnabled = false;
        BtnDiscard.IsEnabled = false;

        if (_recordingStarted)
            await _recorder.DiscardAsync();

        _borderWindow.Close();
        Close();
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        if (_stopping || !_recordingStarted) return;
        _stopping = true;
        _timer.Stop();
        _sw.Stop();
        BtnPause.IsEnabled = false;
        BtnDiscard.IsEnabled = false;
        BtnStop.IsEnabled = false;
        BtnStop.Content = "正在保存 MP4...";

        var outPath = await _recorder.StopAndSaveAsync();
        _borderWindow.Close();
        Close();

        if (!string.IsNullOrWhiteSpace(outPath) && File.Exists(outPath))
            RecordingSaved?.Invoke(outPath);
        else
            System.Windows.MessageBox.Show("录屏视频合成或保存失败（可能录制时长过短或保存目录无写入权限）。", "录屏保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!_recordingStarted) BtnDiscard_Click(sender, e);
            else BtnStop_Click(sender, e);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _countdownCts.Cancel();
        try { if (_borderWindow.IsLoaded) _borderWindow.Close(); } catch { }
        base.OnClosed(e);
    }
}
