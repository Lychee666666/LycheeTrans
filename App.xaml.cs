using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using SnapTrans.Helpers;
using SnapTrans.Services;
using SnapTrans.Windows;

namespace SnapTrans;

public partial class App : System.Windows.Application
{
    private const int HOTKEY_SCREENSHOT = 9001;
    private const int HOTKEY_TOOLBAR = 9002;
    private const int HOTKEY_SELECTION = 9003;
    private const int HOTKEY_MAIN = 9004;

    private Mutex? _singleInstanceMutex;
    private SettingsService _settings = null!;
    private DictionaryService _dict = null!;
    private GalleryService _gallery = null!;
    private OcrService _ocr = null!;
    private TranslateService _translate = null!;
    private ScreenRecorderService _recorder = null!;

    private MainWindow _mainWindow = null!;
    private readonly System.Collections.Generic.List<TranslatePopupWindow> _openPopups = new();
    private NotifyIcon _trayIcon = null!;
    private HwndSource? _hotkeyHost;
    private bool _isCapturing;
    private readonly System.Collections.Generic.List<PinWindow> _pinWindows = new();
    private System.Windows.Threading.DispatcherTimer? _clipTimer;
    private string _lastClipboardText = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        InstallGlobalExceptionGuards();

        _singleInstanceMutex = new Mutex(true, "SnapTrans_SingleInstance_Mutex", out bool isNew);
        if (!isNew)
        {
            System.Windows.MessageBox.Show("LycheeTrans 已经在后台运行（查看右下角系统托盘图标）。", "LycheeTrans");
            Shutdown();
            return;
        }

        _settings = new SettingsService();
        _dict = new DictionaryService();
        _gallery = new GalleryService(_settings);
        _ocr = new OcrService();
        _translate = new TranslateService(_settings, _dict);
        _recorder = new ScreenRecorderService();

        _mainWindow = new MainWindow(
            _settings,
            _dict,
            _gallery,
            _translate,
            startCapture: (autoTrans, showModeBar) => StartScreenshotCapture(autoTrans, showModeBar),
            translateBitmap: bmp => _ = RunOcrAndTranslateAsync(bmp, new Rect(180, 140, 300, 120), saveToGallery: false),
            pinBitmap: bmp => OpenPinWindow(bmp, 160, 160),
            reloadHotkeys: RegisterAllHotkeys);

        InitHotkeyHost();
        var hotkeyResult = RegisterAllHotkeys();
        InitTrayIcon(hotkeyResult);
        InitClipboardMonitor();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
            _mainWindow.Show();
    }

    private void InitHotkeyHost()
    {
        var parameters = new HwndSourceParameters("SnapTransHotkeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hotkeyHost = new HwndSource(parameters);
        _hotkeyHost.AddHook(WndProc);
    }

    private string RegisterAllHotkeys()
    {
        if (_hotkeyHost == null) return "热键宿主未就绪";
        var hwnd = _hotkeyHost.Handle;

        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_SCREENSHOT);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_TOOLBAR);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_SELECTION);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_MAIN);

        var failed = new System.Collections.Generic.List<string>();

        void TryReg(int id, string hk, string label)
        {
            if (string.IsNullOrWhiteSpace(hk)) return;
            if (NativeMethods.TryParseHotkey(hk, out var m, out var vk))
            {
                if (!NativeMethods.RegisterHotKey(hwnd, id, m, vk))
                    failed.Add($"{label}({hk})");
            }
        }

        TryReg(HOTKEY_SCREENSHOT, _settings.Current.ScreenshotHotkey, "截图翻译");
        TryReg(HOTKEY_TOOLBAR, _settings.Current.ToolbarCaptureHotkey, "截屏/长截屏/录屏");
        TryReg(HOTKEY_SELECTION, _settings.Current.SelectionHotkey, "划词翻译");
        TryReg(HOTKEY_MAIN, _settings.Current.MainWindowHotkey, "主界面");

        if (_trayIcon != null)
            _trayIcon.Text = $"LycheeTrans ({_settings.Current.ScreenshotHotkey})";

        return failed.Count == 0
            ? "✅ 所有全局热键已注册"
            : $"⚠️ 热键被占用：{string.Join("、", failed)}";
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HOTKEY_SCREENSHOT)
            {
                handled = true;
                StartScreenshotCapture(_settings.Current.AutoTranslateOnRelease, showModeSwitcher: false);
            }
            else if (id == HOTKEY_TOOLBAR)
            {
                handled = true;
                StartScreenshotCapture(autoTranslate: false, showModeSwitcher: true);
            }
            else if (id == HOTKEY_SELECTION)
            {
                handled = true;
                _ = TranslateSelectionAsync();
            }
            else if (id == HOTKEY_MAIN)
            {
                handled = true;
                _mainWindow.SwitchToPage("lookup");
            }
        }
        return IntPtr.Zero;
    }

    private Icon LoadTrayIcon()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app_icon.ico");
            if (File.Exists(icoPath)) return new Icon(icoPath);
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/app_icon.ico"));
            if (streamInfo != null) return new Icon(streamInfo.Stream);
        }
        catch { }
        return SystemIcons.Application;
    }

    private void InitTrayIcon(string hotkeyStatus)
    {
        _trayIcon = new NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Visible = true,
            Text = $"LycheeTrans ({_settings.Current.ScreenshotHotkey})"
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add($"📸 极速截图翻译 ({_settings.Current.ScreenshotHotkey})", null, (_, _) => Dispatcher.Invoke(() => StartScreenshotCapture(_settings.Current.AutoTranslateOnRelease, false)));
        menu.Items.Add($"🎬 截屏 / 长截屏 / 录屏 ({_settings.Current.ToolbarCaptureHotkey})", null, (_, _) => Dispatcher.Invoke(() => StartScreenshotCapture(false, true)));
        menu.Items.Add("🖼 打开截图图库", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("gallery")));
        menu.Items.Add("📚 打开生词本 & 打印", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("vocab")));
        menu.Items.Add("👻 恢复所有穿透贴图", null, (_, _) => Dispatcher.Invoke(() =>
        {
            foreach (var p in _pinWindows.ToList()) p.DisableClickThrough();
        }));
        menu.Items.Add("⚙️ 设置", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("settings")));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("✕ 退出 LycheeTrans", null, (_, _) => Dispatcher.Invoke(ExitApp));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("lookup"));
        _trayIcon.ShowBalloonTip(2500, "LycheeTrans 已就绪", $"{hotkeyStatus}\n翻译：{_settings.Current.ScreenshotHotkey} | 截屏/长截屏/录屏：{_settings.Current.ToolbarCaptureHotkey}", ToolTipIcon.Info);
    }

    private void InstallGlobalExceptionGuards()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("UI", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash("Domain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash("Task", args.Exception);
            args.SetObserved();
        };
    }

    private static void LogCrash(string scope, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(SettingsService.DataDir);
            var logFile = Path.Combine(SettingsService.DataDir, "crash.log");
            File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{scope}] {ex}\n\n");
        }
        catch { }
    }

    private void CloseUnkeptPopups()
    {
        foreach (var p in _openPopups.ToList())
        {
            if (!p.IsKeptOnDesktop)
            {
                p.SafeClose();
            }
        }
    }

    private TranslatePopupWindow CreateNewPopup(Rect anchorRect)
    {
        CloseUnkeptPopups();
        TranslatePopupWindow? popup = null;
        popup = new TranslatePopupWindow(
            _translate,
            _ocr,
            _dict,
            _settings,
            openMainAction: () => _mainWindow.SwitchToPage("vocab"),
            onPin: bmp => OpenPinWindow(bmp, (popup?.Left ?? 120) + 20, (popup?.Top ?? 120) + 20),
            onAnnotate: bmp => OpenAnnotateWindow(bmp));

        _openPopups.Add(popup);
        popup.Closed += (_, _) => _openPopups.Remove(popup);
        popup.PositionNear(anchorRect);
        return popup;
    }

    private void StartScreenshotCapture(bool autoTranslate, bool showModeSwitcher)
    {
        if (_isCapturing || _recorder.IsRecording) return;
        _isCapturing = true;
        CloseUnkeptPopups();

        var overlay = new CaptureOverlayWindow(autoTranslate, showModeSwitcher, _settings.Current);
        overlay.CaptureCompleted += async (_, args) =>
        {
            _isCapturing = false;
            if (args.Action == CaptureAction.Cancel) return;

            if (args.Action == CaptureAction.DelayedCapture)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3000);
                    Dispatcher.Invoke(() => StartScreenshotCapture(autoTranslate, showModeSwitcher));
                });
                return;
            }

            if (args.Action == CaptureAction.LongScreenshot)
            {
                StartLongScreenshot(args.SelectionPixelRect, args.SelectionDipRect);
                return;
            }

            if (args.Action == CaptureAction.ScreenRecord)
            {
                StartScreenRecording(args);
                return;
            }

            if (args.CroppedBitmap == null) return;
            using var bmp = args.CroppedBitmap;

            if (_settings.Current.AutoCopyImageToClipboard && args.Action != CaptureAction.OcrOnly)
                BitmapHelper.CopyBitmapToClipboard(bmp);

            switch (args.Action)
            {
                case CaptureAction.Translate:
                    await RunOcrAndTranslateAsync(bmp, args.SelectionDipRect, saveToGallery: _settings.Current.AutoSaveScreenshots);
                    break;
                case CaptureAction.OcrOnly:
                    await RunOcrOnlyAsync(bmp, args.SelectionDipRect);
                    break;
                case CaptureAction.Pin:
                    if (_settings.Current.AutoSaveScreenshots) _gallery.SaveScreenshot(bmp);
                    OpenPinWindow(bmp, args.SelectionDipRect.Left, args.SelectionDipRect.Top);
                    break;
                case CaptureAction.Annotate:
                    OpenAnnotateWindow(bmp);
                    break;
                case CaptureAction.Copy:
                    BitmapHelper.CopyBitmapToClipboard(bmp);
                    if (_settings.Current.AutoSaveScreenshots || _settings.Current.CopyAutoSave)
                    {
                        var saved = _gallery.SaveScreenshot(bmp, "快捷截屏", $"截图 {bmp.Width}×{bmp.Height}");
                        if (saved != null)
                            _trayIcon.ShowBalloonTip(1800, "📸 截图已复制并保存", $"可直接 Ctrl+V 粘贴，已自动存入图库：{saved.FileName}", ToolTipIcon.Info);
                    }
                    break;
                case CaptureAction.Save:
                    BitmapHelper.SaveBitmapWithDialog(bmp);
                    if (_settings.Current.AutoSaveScreenshots) _gallery.SaveScreenshot(bmp);
                    break;
            }
        };
        overlay.Closed += (_, _) => _isCapturing = false;
        overlay.Show();
    }

    private void StartLongScreenshot(Rectangle pixelRect, Rect dipRect)
    {
        double barTop = Math.Max(10, dipRect.Top - 52);
        var win = new LongScreenshotWindow(pixelRect, dipRect.Left, barTop);
        win.Completed += stitched =>
        {
            if (stitched == null) return;
            using (stitched)
            {
                BitmapHelper.CopyBitmapToClipboard(stitched);
                var saved = _gallery.SaveScreenshot(stitched, "长截屏", $"长图 {stitched.Width}×{stitched.Height}");
                _trayIcon.ShowBalloonTip(3000, "📜 长截屏已完成", $"尺寸 {stitched.Width}×{stitched.Height}，已复制到剪贴板（可直接 Ctrl+V）并存入图库！", ToolTipIcon.Info);
                if (saved != null)
                {
                    // Open Pin preview or keep ready in clipboard
                }
            }
        };
        win.Show();
    }

    private void StartScreenRecording(CaptureCompletedEventArgs args)
    {
        _settings.Current.RecordMicEnabled = args.RecordMicEnabled;
        if (!string.IsNullOrWhiteSpace(args.RecordMicDevice))
            _settings.Current.RecordMicDevice = args.RecordMicDevice;
        _settings.Save();

        var saveDir = string.IsNullOrWhiteSpace(_settings.Current.RecordSavePath)
            ? SettingsService.DefaultRecordDir
            : _settings.Current.RecordSavePath;

        var (started, msg) = _recorder.StartRecording(args.SelectionPixelRect, args.RecordMicEnabled, args.RecordMicDevice, saveDir);
        if (!started)
        {
            System.Windows.MessageBox.Show(msg, "录屏启动失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        double barTop = Math.Max(10, args.SelectionDipRect.Top - 52);
        var bar = new RecordingBarWindow(_recorder, args.RecordMicEnabled, args.RecordMicDevice, args.SelectionDipRect.Left, barTop);
        bar.RecordingSaved += outPath =>
        {
            _trayIcon.ShowBalloonTip(3500, "🎬 录屏已保存", $"已保存至：{outPath}", ToolTipIcon.Info);
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{outPath}\"") { UseShellExecute = true });
            }
            catch { }
        };
        bar.Show();
    }

    private async Task RunOcrAndTranslateAsync(Bitmap bitmap, Rect anchorRect, bool saveToGallery)
    {
        using var copy = (Bitmap)bitmap.Clone();
        var savedItem = saveToGallery ? _gallery.SaveScreenshot(copy) : null;

        var popup = CreateNewPopup(anchorRect);
        popup.SetLoading("⚡ 正在本地 OCR 识别（截图已复制，可 Ctrl+V 粘贴）...", copy);
        popup.Show();
        popup.Activate();

        var ocrOut = await _ocr.RecognizeAsync(copy, popup.SelectedSourceLang);
        var ocrText = ocrOut.Text;
        var ocrMs = ocrOut.ElapsedMs;

        if (!popup.IsLoaded) return;
        popup.SetOriginalTextPreview(ocrText);
        popup.SpeedBadge.Text = $"OCR {ocrMs}ms · 正在翻译...";

        var result = await _translate.TranslateAsync(ocrText, ocrMs, popup.SelectedSourceLang, popup.SelectedTargetLang);
        if (popup.IsLoaded)
            popup.ShowResult(result);

        if (savedItem != null)
            _gallery.UpdatePreview(savedItem.Id, ocrText, result.TranslatedText);
    }

    private async Task RunOcrOnlyAsync(Bitmap bitmap, Rect anchorRect)
    {
        using var copy = (Bitmap)bitmap.Clone();
        var ocrOut = await _ocr.RecognizeAsync(copy);
        var ocrText = ocrOut.Text;
        var ocrMs = ocrOut.ElapsedMs;

        if (!string.IsNullOrWhiteSpace(ocrText))
            System.Windows.Clipboard.SetText(ocrText);

        var popup = CreateNewPopup(anchorRect);
        popup.SetLoading($"📝 OCR 完成 ({ocrMs}ms)", copy);
        popup.ShowResult(new Models.TranslationResult
        {
            OriginalText = ocrText,
            TranslatedText = string.IsNullOrWhiteSpace(ocrText) ? "（未识别到文字）" : "✅ 已自动复制识别到的文字到剪贴板！",
            EngineName = "本地 Windows OCR",
            OcrMs = ocrMs,
            TranslateMs = 0,
            MatchedDictWords = _dict.ExtractMatchedWords(ocrText)
        });
        popup.Show();
        popup.Activate();
    }

    private async Task TranslateSelectionAsync()
    {
        string prevClip = "";
        try { if (System.Windows.Clipboard.ContainsText()) prevClip = System.Windows.Clipboard.GetText(); } catch { }

        try { System.Windows.Clipboard.Clear(); } catch { }
        NativeMethods.SendCtrlC();
        await Task.Delay(120);

        string selected = "";
        try { if (System.Windows.Clipboard.ContainsText()) selected = System.Windows.Clipboard.GetText().Trim(); } catch { }

        if (string.IsNullOrWhiteSpace(selected))
        {
            if (!string.IsNullOrEmpty(prevClip))
                try { System.Windows.Clipboard.SetText(prevClip); } catch { }
            return;
        }

        NativeMethods.GetCursorPos(out var pt);
        var anchor = new Rect(pt.X * 0.75, pt.Y * 0.75, 10, 10);
        var popup = CreateNewPopup(anchor);
        popup.SetLoading("⚡ 正在极速翻译划词...");
        popup.Show();
        popup.Activate();

        var result = await _translate.TranslateAsync(selected, 0);
        if (popup.IsLoaded)
            popup.ShowResult(result);
    }

    private void InitClipboardMonitor()
    {
        try { if (System.Windows.Clipboard.ContainsText()) _lastClipboardText = System.Windows.Clipboard.GetText(); } catch { }
        _clipTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _clipTimer.Tick += async (_, _) =>
        {
            if (!_settings.Current.ClipboardMonitorEnabled || _isCapturing) return;
            try
            {
                if (!System.Windows.Clipboard.ContainsText()) return;
                var txt = System.Windows.Clipboard.GetText().Trim();
                if (string.IsNullOrWhiteSpace(txt) || txt == _lastClipboardText || txt.Length > 800) return;
                _lastClipboardText = txt;

                // Only auto-popup when copied text contains English letters
                if (!txt.Any(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return;

                NativeMethods.GetCursorPos(out var pt);
                var anchor = new Rect(pt.X * 0.75, pt.Y * 0.75, 10, 10);
                var popup = CreateNewPopup(anchor);
                popup.SetLoading("📋 剪贴板监听 · 正在翻译...");
                popup.Show();
                popup.Activate();

                var result = await _translate.TranslateAsync(txt, 0);
                if (popup.IsLoaded)
                    popup.ShowResult(result);
            }
            catch { }
        };
        _clipTimer.Start();
    }

    private void OpenPinWindow(Bitmap bitmap, double left, double top)
    {
        var pin = new PinWindow(
            bitmap, left, top,
            onTranslate: bmp => _ = RunOcrAndTranslateAsync(bmp, new Rect(left, top, 200, 100), saveToGallery: false),
            onAnnotate: bmp => OpenAnnotateWindow(bmp));
        _pinWindows.Add(pin);
        pin.Closed += (_, _) => _pinWindows.Remove(pin);
        pin.Show();
    }

    private void OpenAnnotateWindow(Bitmap bitmap)
    {
        var win = new AnnotateWindow(
            bitmap,
            _settings.Current.ToolbarKeys,
            onPin: bmp => OpenPinWindow(bmp, 120, 120),
            onSavedOrCopied: bmp =>
            {
                if (_settings.Current.CopyAutoSave) _gallery.SaveScreenshot(bmp);
                bmp.Dispose();
            });
        win.Show();
    }

    private void ExitApp()
    {
        if (_recorder.IsRecording)
            _ = _recorder.StopRecordingAsync();

        if (_hotkeyHost != null)
        {
            NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_SCREENSHOT);
            NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_TOOLBAR);
            NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_SELECTION);
            NativeMethods.UnregisterHotKey(_hotkeyHost.Handle, HOTKEY_MAIN);
            _hotkeyHost.Dispose();
        }
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _mainWindow.AllowClose = true;
        _mainWindow.Close();
        foreach (var p in _openPopups.ToList()) { p.SafeClose(); }
        _singleInstanceMutex?.ReleaseMutex();
        Shutdown();
    }
}
