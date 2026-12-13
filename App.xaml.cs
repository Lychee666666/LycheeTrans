using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using SnapTrans.Helpers;
using SnapTrans.Models;
using SnapTrans.Services;
using SnapTrans.Windows;

namespace SnapTrans;

public partial class App : System.Windows.Application
{
    private const int HOTKEY_SCREENSHOT = 9001;
    private const int HOTKEY_TOOLBAR = 9002;
    private const int HOTKEY_SELECTION = 9003;
    private const int HOTKEY_MAIN = 9004;

    private const string SingleInstanceMutexName = "SnapTrans_SingleInstance_Mutex";
    private const string ActivateMainEventName = "LycheeTrans_ActivateMain_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private volatile bool _exiting;
    private SettingsService _settings = null!;
    private DictionaryService _dict = null!;
    private GalleryService _gallery = null!;
    private OcrService _ocr = null!;
    private TranslateService _translate = null!;
    private ScreenRecorderService _recorder = null!;

    private MainWindow _mainWindow = null!;
    private readonly List<TranslatePopupWindow> _openPopups = new();
    private NotifyIcon _trayIcon = null!;
    private ToolStripItem? _trayScreenshotItem;
    private ToolStripItem? _trayToolbarItem;
    private HwndSource? _hotkeyHost;
    private bool _isCapturing;
    private readonly List<PinWindow> _pinWindows = new();
    private System.Windows.Threading.DispatcherTimer? _clipTimer;
    private string _lastClipboardText = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        InstallGlobalExceptionGuards();

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool isNew);
        if (!isNew)
        {
            // Directly wake and bring the running instance to the foreground — no annoying popup!
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ActivateMainEventName);
                ev.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        StartSingleInstanceWakeListener();

        _settings = new SettingsService();
        ThemeService.ApplyTheme(_settings.Current);
        _dict = new DictionaryService();
        _gallery = new GalleryService(_settings);
        _ocr = new OcrService();
        _translate = new TranslateService(_settings, _dict);
        _recorder = new ScreenRecorderService();

        InitHotkeyHost();

        _mainWindow = new MainWindow(
            _settings,
            _dict,
            _gallery,
            _translate,
            startCapture: (autoTrans, showModeBar) => StartScreenshotCapture(autoTrans, showModeBar),
            translateBitmap: bmp => _ = RunOcrAndTranslateAndDisposeAsync(bmp, new Rect(180, 140, 300, 120), saveToGallery: false),
            pinBitmap: bmp => OpenPinWindowAndDispose(bmp, 160, 160),
            reloadHotkeys: RegisterAllHotkeys,
            pauseHotkeys: UnregisterAllHotkeys);

        var hotkeyReport = RegisterAllHotkeys();
        _mainWindow.ApplyHotkeyReport(hotkeyReport);
        InitTrayIcon(hotkeyReport);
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

    private void UnregisterAllHotkeys()
    {
        if (_hotkeyHost == null) return;
        var hwnd = _hotkeyHost.Handle;
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_SCREENSHOT);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_TOOLBAR);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_SELECTION);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_MAIN);
    }

    private HotkeyRegistrationReport RegisterAllHotkeys()
    {
        var report = new HotkeyRegistrationReport();
        if (_hotkeyHost == null)
        {
            report.Summary = "⚠️ 热键宿主尚未初始化";
            return report;
        }

        var hwnd = _hotkeyHost.Handle;
        UnregisterAllHotkeys();

        var usedCanonicals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();

        HotkeySlotResult TryReg(int id, string slotKey, string label, string rawHk, Action<string> writeCanonical)
        {
            var trimmed = (rawHk ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return new HotkeySlotResult
                {
                    SlotKey = slotKey,
                    Label = label,
                    Hotkey = "",
                    State = HotkeyState.Disabled,
                    Message = "未设置"
                };
            }

            if (!NativeMethods.TryParseHotkey(trimmed, out var mods, out var vk, out var canonical))
            {
                problems.Add($"{label}({trimmed} 格式无效)");
                return new HotkeySlotResult
                {
                    SlotKey = slotKey,
                    Label = label,
                    Hotkey = trimmed,
                    State = HotkeyState.InvalidFormat,
                    Message = "格式无效，请重新录制"
                };
            }

            writeCanonical(canonical);

            if (!usedCanonicals.Add(canonical))
            {
                problems.Add($"{label}({canonical} 重复)");
                return new HotkeySlotResult
                {
                    SlotKey = slotKey,
                    Label = label,
                    Hotkey = canonical,
                    State = HotkeyState.Duplicate,
                    Message = $"与本软件其他快捷键重复 ({canonical})"
                };
            }

            if (!NativeMethods.RegisterHotKey(hwnd, id, mods, vk))
            {
                int err = Marshal.GetLastWin32Error();
                problems.Add($"{label}({canonical} 被占用)");
                string hint = err == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED
                    ? $"已被系统或其他软件占用 ({canonical})"
                    : $"注册失败 (错误码 {err})";
                return new HotkeySlotResult
                {
                    SlotKey = slotKey,
                    Label = label,
                    Hotkey = canonical,
                    State = HotkeyState.Conflict,
                    Win32Error = err,
                    Message = hint
                };
            }

            return new HotkeySlotResult
            {
                SlotKey = slotKey,
                Label = label,
                Hotkey = canonical,
                State = HotkeyState.Registered,
                Message = $"已生效 ({canonical})"
            };
        }

        var cur = _settings.Current;
        report.Screenshot = TryReg(HOTKEY_SCREENSHOT, "screenshot", "极速截图翻译", cur.ScreenshotHotkey, c => cur.ScreenshotHotkey = c);
        report.ToolbarCapture = TryReg(HOTKEY_TOOLBAR, "toolbar", "截屏/长截屏/录屏", cur.ToolbarCaptureHotkey, c => cur.ToolbarCaptureHotkey = c);
        report.Selection = TryReg(HOTKEY_SELECTION, "selection", "划词翻译", cur.SelectionHotkey, c => cur.SelectionHotkey = c);
        report.MainWindow = TryReg(HOTKEY_MAIN, "main", "呼出主界面", cur.MainWindowHotkey, c => cur.MainWindowHotkey = c);

        UpdateTrayHotkeyLabels();

        report.Summary = problems.Count == 0
            ? "✅ 所有全局快捷键已注册并生效"
            : $"⚠️ 部分快捷键未生效：{string.Join("；", problems)}";
        return report;
    }

    private static string SafeTrayTooltip(string text)
    {
        if (string.IsNullOrEmpty(text)) return "LycheeTrans";
        return text.Length <= 63 ? text : text[..60] + "...";
    }

    private void UpdateTrayHotkeyLabels()
    {
        var shotHk = string.IsNullOrWhiteSpace(_settings.Current.ScreenshotHotkey) ? "未设置" : _settings.Current.ScreenshotHotkey;
        var barHk = string.IsNullOrWhiteSpace(_settings.Current.ToolbarCaptureHotkey) ? "未设置" : _settings.Current.ToolbarCaptureHotkey;

        if (_trayIcon != null)
            _trayIcon.Text = SafeTrayTooltip($"LycheeTrans ({shotHk})");
        if (_trayScreenshotItem != null)
            _trayScreenshotItem.Text = $"📸 极速截图翻译 ({shotHk})";
        if (_trayToolbarItem != null)
            _trayToolbarItem.Text = $"🎬 截屏 / 长截屏 / 录屏 ({barHk})";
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
                _mainWindow.BringToFront();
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

    private void InitTrayIcon(HotkeyRegistrationReport report)
    {
        var shotHk = string.IsNullOrWhiteSpace(_settings.Current.ScreenshotHotkey) ? "未设置" : _settings.Current.ScreenshotHotkey;
        var barHk = string.IsNullOrWhiteSpace(_settings.Current.ToolbarCaptureHotkey) ? "未设置" : _settings.Current.ToolbarCaptureHotkey;

        _trayIcon = new NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Visible = true,
            Text = SafeTrayTooltip($"LycheeTrans ({shotHk})")
        };

        var menu = new ContextMenuStrip();
        _trayScreenshotItem = menu.Items.Add($"📸 极速截图翻译 ({shotHk})", null, (_, _) => Dispatcher.Invoke(() => StartScreenshotCapture(_settings.Current.AutoTranslateOnRelease, false)));
        _trayToolbarItem = menu.Items.Add($"🎬 截屏 / 长截屏 / 录屏 ({barHk})", null, (_, _) => Dispatcher.Invoke(() => StartScreenshotCapture(false, true)));
        menu.Items.Add("🖼 打开截图图库", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("gallery")));
        menu.Items.Add("📚 打开生词本 & 打印", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("vocab")));
        menu.Items.Add("👻 恢复所有穿透贴图", null, (_, _) => Dispatcher.Invoke(() =>
        {
            foreach (var p in _pinWindows.ToList()) p.DisableClickThrough();
        }));
        menu.Items.Add("⌨️ 快捷键设置", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("hotkeys")));
        menu.Items.Add("⚙️ 设置", null, (_, _) => Dispatcher.Invoke(() => _mainWindow.SwitchToPage("settings")));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("✕ 退出 LycheeTrans", null, (_, _) => Dispatcher.Invoke(ExitApp));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(() => _mainWindow.BringToFront());
        _trayIcon.ShowBalloonTip(2500, "LycheeTrans 已就绪", $"{report.Summary}\n翻译：{shotHk} | 截屏/长截屏/录屏：{barHk}", ToolTipIcon.Info);
    }

    private void StartSingleInstanceWakeListener()
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateMainEventName);
            var t = new Thread(() =>
            {
                while (!_exiting)
                {
                    try
                    {
                        if (_activateEvent.WaitOne(500) && !_exiting)
                        {
                            Dispatcher.BeginInvoke(() => _mainWindow?.BringToFront());
                        }
                    }
                    catch { break; }
                }
            })
            {
                IsBackground = true,
                Name = "LycheeTrans_WakeListener"
            };
            t.Start();
        }
        catch { }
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
            onPin: bmp => OpenPinWindowAndDispose(bmp, (popup?.Left ?? 120) + 20, (popup?.Top ?? 120) + 20),
            onAnnotate: bmp => OpenAnnotateWindowAndDispose(bmp));

        _openPopups.Add(popup);
        popup.Closed += (_, _) => _openPopups.Remove(popup);
        popup.PositionNear(anchorRect);
        return popup;
    }

    private void StartScreenshotCapture(bool autoTranslate, bool showModeSwitcher)
    {
        if (_isCapturing || _recorder.IsActive) return;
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
                _gallery.SaveScreenshot(stitched, "长截屏", $"长图 {stitched.Width}×{stitched.Height}");
                _trayIcon.ShowBalloonTip(3000, "📜 长截屏已完成", $"尺寸 {stitched.Width}×{stitched.Height}，已复制到剪贴板（可直接 Ctrl+V）并存入图库！", ToolTipIcon.Info);
            }
        };
        win.Show();
    }

    private void StartScreenRecording(CaptureCompletedEventArgs args)
    {
        _settings.Current.RecordMicEnabled = args.RecordMicEnabled;
        _settings.Current.RecordCountdownEnabled = args.RecordUseCountdown;
        if (!string.IsNullOrWhiteSpace(args.RecordMicDevice))
            _settings.Current.RecordMicDevice = args.RecordMicDevice;
        _settings.Save();

        var saveDir = string.IsNullOrWhiteSpace(_settings.Current.RecordSavePath)
            ? SettingsService.DefaultRecordDir
            : _settings.Current.RecordSavePath;

        var bar = new RecordingBarWindow(
            _recorder,
            args.SelectionPixelRect,
            args.SelectionDipRect,
            args.RecordMicEnabled,
            args.RecordMicDevice,
            saveDir,
            args.RecordUseCountdown);

        bar.RecordingSaved += outPath =>
        {
            _trayIcon.ShowBalloonTip(3500, "🎬 录屏已保存", $"已保存高清 MP4：{Path.GetFileName(outPath)}", ToolTipIcon.Info);
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{outPath}\"") { UseShellExecute = true });
            }
            catch { }
        };
        bar.Show();
    }

    private async Task RunOcrAndTranslateAndDisposeAsync(Bitmap ownedBitmap, Rect anchorRect, bool saveToGallery)
    {
        using (ownedBitmap)
        {
            await RunOcrAndTranslateAsync(ownedBitmap, anchorRect, saveToGallery);
        }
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
            BitmapHelper.SafeSetClipboardText(ocrText);

        var popup = CreateNewPopup(anchorRect);
        popup.SetLoading($"📝 OCR 完成 ({ocrMs}ms)", copy);
        popup.ShowResult(new TranslationResult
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

    private Rect GetCursorAnchorDipRect()
    {
        NativeMethods.GetCursorPos(out var pt);
        double dpi = NativeMethods.GetSystemDpiScale();
        return new Rect(pt.X / dpi, pt.Y / dpi, 10, 10);
    }

    private async Task TranslateSelectionAsync()
    {
        string prevClip = "";
        try { if (System.Windows.Clipboard.ContainsText()) prevClip = System.Windows.Clipboard.GetText(); } catch { }

        // Brief wait so user begins lifting Alt/Shift/Win, then release modifiers & send Ctrl+C
        await Task.Delay(70);
        try { System.Windows.Clipboard.Clear(); } catch { }
        NativeMethods.SendCtrlC();
        await Task.Delay(140);

        string selected = "";
        try { if (System.Windows.Clipboard.ContainsText()) selected = System.Windows.Clipboard.GetText().Trim(); } catch { }

        if (string.IsNullOrWhiteSpace(selected))
        {
            if (!string.IsNullOrEmpty(prevClip))
                BitmapHelper.SafeSetClipboardText(prevClip);
            return;
        }

        // Prevent Clipboard Monitor from firing a second duplicate popup
        _lastClipboardText = selected;
        BitmapHelper.MarkInternalClipboardText(selected);

        var anchor = GetCursorAnchorDipRect();
        var popup = CreateNewPopup(anchor);
        popup.SetLoading("⚡ 正在极速翻译划词...");
        popup.Show();
        popup.Activate();

        var result = await _translate.TranslateAsync(selected, 0, popup.SelectedSourceLang, popup.SelectedTargetLang);
        if (popup.IsLoaded)
            popup.ShowResult(result);
    }

    private void InitClipboardMonitor()
    {
        try { if (System.Windows.Clipboard.ContainsText()) _lastClipboardText = System.Windows.Clipboard.GetText().Trim(); } catch { }
        _clipTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _clipTimer.Tick += async (_, _) =>
        {
            if (!_settings.Current.ClipboardMonitorEnabled || _isCapturing) return;
            try
            {
                if (!System.Windows.Clipboard.ContainsText()) return;
                var txt = System.Windows.Clipboard.GetText().Trim();
                if (string.IsNullOrWhiteSpace(txt) || txt == _lastClipboardText || txt == BitmapHelper.LastInternalClipboardText || txt.Length > 800) return;
                _lastClipboardText = txt;

                // Only auto-popup when copied text contains English letters
                if (!txt.Any(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return;

                var anchor = GetCursorAnchorDipRect();
                var popup = CreateNewPopup(anchor);
                popup.SetLoading("📋 剪贴板监听 · 正在翻译...");
                popup.Show();
                popup.Activate();

                var result = await _translate.TranslateAsync(txt, 0, popup.SelectedSourceLang, popup.SelectedTargetLang);
                if (popup.IsLoaded)
                    popup.ShowResult(result);
            }
            catch { }
        };
        _clipTimer.Start();
    }

    private void OpenPinWindowAndDispose(Bitmap ownedBitmap, double left, double top)
    {
        using (ownedBitmap)
        {
            OpenPinWindow(ownedBitmap, left, top);
        }
    }

    private void OpenPinWindow(Bitmap bitmap, double left, double top)
    {
        var pin = new PinWindow(
            bitmap, left, top,
            onTranslate: bmp => _ = RunOcrAndTranslateAndDisposeAsync(bmp, new Rect(left, top, 200, 100), saveToGallery: false),
            onAnnotate: bmp => OpenAnnotateWindowAndDispose(bmp));
        _pinWindows.Add(pin);
        pin.Closed += (_, _) => _pinWindows.Remove(pin);
        pin.Show();
    }

    private void OpenAnnotateWindowAndDispose(Bitmap ownedBitmap)
    {
        using (ownedBitmap)
        {
            OpenAnnotateWindow(ownedBitmap);
        }
    }

    private void OpenAnnotateWindow(Bitmap bitmap)
    {
        var win = new AnnotateWindow(
            bitmap,
            _settings.Current.ToolbarKeys,
            onPin: bmp => OpenPinWindowAndDispose(bmp, 120, 120),
            onSavedOrCopied: bmp =>
            {
                if (_settings.Current.CopyAutoSave) _gallery.SaveScreenshot(bmp);
                bmp.Dispose();
            });
        win.Show();
    }

    private void ExitApp()
    {
        _exiting = true;
        try { _activateEvent?.Set(); _activateEvent?.Dispose(); } catch { }

        if (_recorder.IsActive)
            _ = _recorder.StopAndSaveAsync();

        UnregisterAllHotkeys();
        _hotkeyHost?.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _mainWindow.AllowClose = true;
        _mainWindow.Close();
        foreach (var p in _openPopups.ToList()) { p.SafeClose(); }
        _singleInstanceMutex?.ReleaseMutex();
        Shutdown();
    }
}
