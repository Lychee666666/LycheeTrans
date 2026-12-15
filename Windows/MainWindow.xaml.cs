using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapTrans.Helpers;
using SnapTrans.Models;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public class VocabRowView
{
    public VocabItem Source { get; }
    public string Word => Source.Word;
    public string Phonetic => Source.Phonetic;
    public string Translation => Source.Translation.Replace("\n", "；");
    public string PhrasesSummary => Source.PhrasesSummary;
    public string Tag => Source.Tag;
    public int QueryCount => Source.QueryCount;
    public string StatusText => Source.Mastered ? "✅ 已掌握" : "📌 待背";
    public string Context => Source.Context;

    public VocabRowView(VocabItem source) => Source = source;
}

public class RecentDocRowView
{
    public RecentDocItem Source { get; }
    public string FileName => Source.FileName;
    public string FilePath => Source.FilePath;
    public string FileTypeBadge
    {
        get
        {
            var ext = System.IO.Path.GetExtension(Source.FilePath).ToLowerInvariant();
            return ext switch { ".pdf" => "PDF", ".docx" => "WORD", _ => "TXT" };
        }
    }
    public System.Windows.Media.Brush BadgeBg
    {
        get
        {
            var ext = System.IO.Path.GetExtension(Source.FilePath).ToLowerInvariant();
            var color = ext switch
            {
                ".pdf" => System.Windows.Media.Color.FromRgb(239, 68, 68),
                ".docx" => System.Windows.Media.Color.FromRgb(37, 99, 235),
                _ => System.Windows.Media.Color.FromRgb(16, 185, 129)
            };
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }
    }
    public string PageHint => Source.PageCount > 1
        ? $"上次阅读：第 {Source.LastPageIndex + 1} / {Source.PageCount} 页"
        : (Source.FilePath.Length > 55 ? "..." + Source.FilePath[^52..] : Source.FilePath);
    public string TimeText
    {
        get
        {
            var d = Source.LastOpenedAt;
            if (d.Date == DateTime.Today) return $"今天 {d:HH:mm}";
            if (d.Date == DateTime.Today.AddDays(-1)) return $"昨天 {d:HH:mm}";
            return d.ToString("MM-dd HH:mm");
        }
    }
    public string SizeText
    {
        get
        {
            long b = Source.FileSizeBytes;
            if (b >= 1024 * 1024) return $"{b / (1024.0 * 1024.0):F1}MB";
            if (b >= 1024) return $"{Math.Max(1, b / 1024)}KB";
            return b > 0 ? $"{b}B" : "";
        }
    }
    public RecentDocRowView(RecentDocItem source) => Source = source;
}

public class GalleryCardView : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private double _cardWidth;
    public GalleryItem Source { get; }
    public BitmapImage? Thumbnail { get; }
    public double CardWidth
    {
        get => _cardWidth;
        set
        {
            if (Math.Abs(_cardWidth - value) < 0.5) return;
            _cardWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardWidth)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbHeight)));
        }
    }
    public double ThumbHeight => Math.Round(_cardWidth * 0.56);
    public string TimeAndSize => $"{Source.CreatedAt:MM-dd HH:mm} · {Source.Width}×{Source.Height}";
    public string Summary => !string.IsNullOrWhiteSpace(Source.TranslationPreview)
        ? Source.TranslationPreview
        : (!string.IsNullOrWhiteSpace(Source.OcrPreview) ? Source.OcrPreview : Source.FileName);

    public GalleryCardView(GalleryItem source, double cardWidth = 272)
    {
        Source = source;
        _cardWidth = Math.Clamp(cardWidth, 210, 420);
        try
        {
            if (File.Exists(source.FilePath))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 420;
                bi.UriSource = new Uri(source.FilePath, UriKind.Absolute);
                bi.EndInit();
                bi.Freeze();
                Thumbnail = bi;
            }
        }
        catch { }
    }
}

public partial class MainWindow : Window
{
    private readonly SettingsService _settings;
    private readonly DictionaryService _dict;
    private readonly GalleryService _gallery;
    private readonly TranslateService _translate;
    private readonly Action<bool, bool> _startCapture;
    private readonly Action<Bitmap> _translateBitmap;
    private readonly Action<Bitmap> _pinBitmap;
    private readonly Func<HotkeyRegistrationReport> _reloadHotkeys;
    private readonly Action _pauseHotkeys;

    private readonly HotkeyRecorderHook _recorderHook = new();
    private System.Windows.Controls.TextBox? _recordingBox;
    private string _prevHotkeyText = "";
    private bool _recordingFinishedNormally;

    private TranslationResult? _lastManualResult;
    private readonly DocumentReaderService _docReader = new();
    private readonly AcademicGlossaryService _glossary = new();
    private int _readerPageIndex;
    private double _readerZoom = 1.0;
    private double _readerBaseFitWidth = 760;
    private System.Windows.Threading.DispatcherTimer? _pdfZoomDebounce;
    private bool _sidebarCollapsed;
    private double _savedSidebarWidth = 228;
    private List<GalleryCardView> _galleryCards = new();
    private bool _pdfDragging;
    private bool _pdfPanning;
    private System.Windows.Point _pdfDragStart;
    private PdfPageSlot? _pdfSelectSlot;
    private int _pdfSelectStartWordIdx = -1;
    private int _pdfSelectEndWordIdx = -1;
    private int _pdfSelectStartBlockId = -1;
    private System.Windows.Point _pdfPanStartPt;
    private double _pdfPanStartH;
    private double _pdfPanStartV;
    private string _readerSelectedOrig = "";
    private RichWordDetail? _readerActiveWord;
    private int _readerTranslateSeq;
    public bool AllowClose { get; set; }

    public MainWindow(
        SettingsService settings,
        DictionaryService dict,
        GalleryService gallery,
        TranslateService translate,
        Action<bool, bool> startCapture,
        Action<Bitmap> translateBitmap,
        Action<Bitmap> pinBitmap,
        Func<HotkeyRegistrationReport> reloadHotkeys,
        Action pauseHotkeys)
    {
        InitializeComponent();
        _settings = settings;
        _dict = dict;
        _gallery = gallery;
        _translate = translate;
        _startCapture = startCapture;
        _translateBitmap = translateBitmap;
        _pinBitmap = pinBitmap;
        _reloadHotkeys = reloadHotkeys;
        _pauseHotkeys = pauseHotkeys;

        LoadBrandIcon();
        WireRecorderHookEvents();

        _dict.VocabChanged += () => Dispatcher.Invoke(RefreshVocabGrid);
        _dict.DictionariesChanged += () => Dispatcher.Invoke(RefreshDictGrid);
        _gallery.GalleryChanged += () => Dispatcher.Invoke(RefreshGallery);

        Deactivated += (_, _) => AbortRecordingIfActive();

        LoadSettingsToUi();
        RestoreLayoutFromSettings();
        BuildThemeSwatches();
        BuildCustomColorSwatches();
        InitAnnotColorSwatches();
        RefreshRecentDocs();
        RefreshVocabGrid();
        RefreshDictGrid();
        RefreshGallery();
    }

    private void WireRecorderHookEvents()
    {
        _recorderHook.LivePreviewChanged += preview => Dispatcher.BeginInvoke(() =>
        {
            if (_recordingBox != null)
                _recordingBox.Text = preview;
        });

        _recorderHook.ValidationWarning += msg => Dispatcher.BeginInvoke(() =>
        {
            SetHotkeyBanner(msg, isWarning: true);
        });

        _recorderHook.HotkeyRecorded += canonical => Dispatcher.BeginInvoke(() =>
        {
            CompleteRecording(canonical, cleared: false);
        });

        _recorderHook.HotkeyCleared += () => Dispatcher.BeginInvoke(() =>
        {
            CompleteRecording("", cleared: true);
        });

        _recorderHook.RecordingCancelled += () => Dispatcher.BeginInvoke(AbortRecordingIfActive);
    }

    private void LoadBrandIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/app_icon.png", UriKind.Absolute);
            var bmp = new BitmapImage(uri);
            BrandIconImage.Source = bmp;
            Icon = bmp;
        }
        catch { }
    }

    public void BringToFront()
    {
        AbortRecordingIfActive();
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void SwitchToPage(string page)
    {
        AbortRecordingIfActive();
        if (page == "vocab") NavVocab.IsChecked = true;
        else if (page == "gallery") NavGallery.IsChecked = true;
        else if (page == "reader") NavReader.IsChecked = true;
        else if (page == "hotkeys") NavHotkeys.IsChecked = true;
        else if (page == "settings") NavSettings.IsChecked = true;
        else if (page == "lookup") NavLookup.IsChecked = true;
        else NavGallery.IsChecked = true;

        BringToFront();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageLookup == null || PageGallery == null || PageReader == null) return;
        AbortRecordingIfActive();
        PageGallery.Visibility = NavGallery.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageReader.Visibility = NavReader.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageLookup.Visibility = NavLookup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageVocab.Visibility = NavVocab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDict.Visibility = NavDict.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageHotkeys.Visibility = NavHotkeys.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavHotkeys.IsChecked == true)
            RefreshWinShiftSStatus();
    }

    private void RefreshSidebarStats()
    {
        var shotHk = string.IsNullOrWhiteSpace(_settings.Current.ScreenshotHotkey) ? "未设热键" : _settings.Current.ScreenshotHotkey;
        SidebarStatsLine1.Text = $"词典：{_dict.TotalIndexedWords} 词 · 生词：{_dict.Vocab.Count} 词";
        SidebarStatsLine2.Text = $"图库：{_gallery.Items.Count} 张 · {shotHk}";
    }

    private void LoadSettingsToUi()
    {
        var s = _settings.Current;
        TxtScreenshotHotkey.Text = s.ScreenshotHotkey;
        TxtToolbarCaptureHotkey.Text = s.ToolbarCaptureHotkey;
        TxtSelectionHotkey.Text = s.SelectionHotkey;
        TxtMainHotkey.Text = s.MainWindowHotkey;

        var k = s.ToolbarKeys;
        KeyRect.Text = k.Rectangle;
        KeyEllipse.Text = k.Ellipse;
        KeyArrow.Text = k.Arrow;
        KeyBrush.Text = k.Brush;
        KeyMosaic.Text = k.Mosaic;
        KeyText.Text = k.Text;
        KeyHighlight.Text = k.Highlight;
        KeyNumber.Text = k.NumberStep;
        KeyColor.Text = k.ColorPicker;
        KeyOcr.Text = k.ExtractText;
        KeyTrans.Text = k.Translate;
        KeyPin.Text = k.Pin;
        KeySave.Text = k.SaveAs;
        KeyCopy.Text = k.CopyClipboard;

        ChkAutoCopyClipboard.IsChecked = s.AutoCopyImageToClipboard;
        ChkKeepPopupOpen.IsChecked = s.KeepPopupOpenOnBlur;
        ChkAutoTranslate.IsChecked = s.AutoTranslateOnRelease;
        ChkAutoSaveWord.IsChecked = s.AutoSaveLookedUpWords;
        ChkClipboardMonitor.IsChecked = s.ClipboardMonitorEnabled;
        ChkLaunchAtStartup.IsChecked = s.LaunchAtStartup;

        ChkRecordCountdown.IsChecked = s.RecordCountdownEnabled;
        ChkRecordMic.IsChecked = s.RecordMicEnabled;
        TxtRecordPath.Text = s.RecordSavePath;
        RefreshMicList();

        ChkAutoSaveGallery.IsChecked = s.AutoSaveScreenshots;
        ChkCopyAutoSave.IsChecked = s.CopyAutoSave;
        TxtGalleryPath.Text = s.GalleryPath;

        RetentionCombo.SelectedIndex = s.RetentionPolicy switch
        {
            "7d" => 1,
            "30d" => 2,
            "90d" => 3,
            _ => 0
        };
        ImageFormatCombo.SelectedIndex = string.Equals(s.SaveImageFormat, "JPG", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        EngineCombo.SelectedIndex = s.PreferredEngine == "OpenAI" ? 1 : 0;
        TxtApiBase.Text = s.OpenAiBaseUrl;
        TxtApiKey.Text = s.OpenAiApiKey;
        TxtApiModel.Text = s.OpenAiModel;
        RefreshWinShiftSStatus();
        RefreshSidebarStats();
    }

    private void SetHotkeyBanner(string message, bool isWarning = false, bool isRecording = false)
    {
        HotkeyStatusText.Text = message;
        if (isRecording)
        {
            HotkeyStatusBanner.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(36, 10, 132, 255));
            HotkeyStatusBanner.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 10, 132, 255));
            HotkeyStatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 210, 255));
        }
        else if (isWarning)
        {
            HotkeyStatusBanner.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(36, 255, 69, 58));
            HotkeyStatusBanner.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 255, 69, 58));
            HotkeyStatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 105, 97));
        }
        else
        {
            HotkeyStatusBanner.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(26, 48, 209, 88));
            HotkeyStatusBanner.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(64, 48, 209, 88));
            HotkeyStatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(48, 209, 88));
        }
    }

    public void ApplyHotkeyReport(HotkeyRegistrationReport report)
    {
        UpdateSlotStatus(StatusScreenshotHotkey, report.Screenshot);
        UpdateSlotStatus(StatusToolbarHotkey, report.ToolbarCapture);
        UpdateSlotStatus(StatusSelectionHotkey, report.Selection);
        UpdateSlotStatus(StatusMainHotkey, report.MainWindow);

        // Reflect canonical formatting back to UI boxes when not actively recording
        if (_recordingBox == null)
        {
            TxtScreenshotHotkey.Text = _settings.Current.ScreenshotHotkey;
            TxtToolbarCaptureHotkey.Text = _settings.Current.ToolbarCaptureHotkey;
            TxtSelectionHotkey.Text = _settings.Current.SelectionHotkey;
            TxtMainHotkey.Text = _settings.Current.MainWindowHotkey;
        }

        SetHotkeyBanner(report.Summary, isWarning: !report.AllSucceeded);
        RefreshSidebarStats();
    }

    private static void UpdateSlotStatus(TextBlock tb, HotkeySlotResult slot)
    {
        switch (slot.State)
        {
            case HotkeyState.Registered:
                tb.Text = $"✅ {slot.Message}";
                tb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(48, 209, 88));
                break;
            case HotkeyState.Disabled:
                tb.Text = "⚪ 未启用（点击左侧框录制）";
                tb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(161, 161, 170));
                break;
            case HotkeyState.Duplicate:
                tb.Text = $"⚠️ {slot.Message}";
                tb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 159, 10));
                break;
            case HotkeyState.Conflict:
                tb.Text = $"❌ {slot.Message}（可换一个组合键或关闭占用程序）";
                tb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 105, 97));
                break;
            default:
                tb.Text = $"⚠️ {slot.Message}";
                tb.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 159, 10));
                break;
        }
    }

    private void RefreshWinShiftSStatus()
    {
        bool disabled = WindowsHotkeyHelper.IsWindowsWinShiftSDisabled();
        WinShiftSStatusText.Text = disabled
            ? "✅ 当前状态：已释放 Windows 自带 Win+Shift+S，LycheeTrans 可直接独占使用"
            : "⚠️ 当前状态：Windows 正在占用 Win+Shift+S，点击右侧按钮可一键释放并交由 LycheeTrans 接管";
    }

    private async void BtnTakeoverWinShiftS_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        var confirm = System.Windows.MessageBox.Show(
            "将通过注册表关闭 Windows 原生 Win+Shift+S（会短暂重启一次资源管理器桌面，不影响按 Win 键直接打字搜索），并立即启用 LycheeTrans 的 Win+Shift+S。\n\n确定继续吗？",
            "一键接管 Win+Shift+S",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        BtnTakeoverWinShiftS.IsEnabled = false;
        SetHotkeyBanner("⏳ 正在释放系统 Win+Shift+S 并重启资源管理器...", isRecording: true);
        try
        {
            var (ok, msg) = await WindowsHotkeyHelper.SetWindowsWinShiftSDisabledAsync(true);
            if (ok)
            {
                _settings.Current.ScreenshotHotkey = "Win+Shift+S";
                TxtScreenshotHotkey.Text = "Win+Shift+S";
                _settings.Save();
                var report = _reloadHotkeys();
                ApplyHotkeyReport(report);
                SetHotkeyBanner($"{msg} · {report.Summary}", isWarning: !report.AllSucceeded);
            }
            else
            {
                SetHotkeyBanner(msg, isWarning: true);
            }
        }
        finally
        {
            BtnTakeoverWinShiftS.IsEnabled = true;
            RefreshWinShiftSStatus();
            RefreshSidebarStats();
        }
    }

    private async void BtnRestoreWinShiftS_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        var confirm = System.Windows.MessageBox.Show(
            "将恢复 Windows 默认的 Win+Shift+S 系统截屏（会短暂重启一次资源管理器）。\n\n确定恢复吗？",
            "恢复 Windows 默认截屏",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        BtnRestoreWinShiftS.IsEnabled = false;
        SetHotkeyBanner("⏳ 正在恢复系统默认 Win+Shift+S...", isRecording: true);
        try
        {
            var (ok, msg) = await WindowsHotkeyHelper.SetWindowsWinShiftSDisabledAsync(false);
            if (ok)
            {
                var report = _reloadHotkeys();
                ApplyHotkeyReport(report);
            }
            SetHotkeyBanner(msg, isWarning: !ok);
        }
        finally
        {
            BtnRestoreWinShiftS.IsEnabled = true;
            RefreshWinShiftSStatus();
        }
    }

    // ===== Interactive Low-Level Hook Global Hotkey Recorder (Instant Auto-Save & Register!) =====
    private void HotkeyBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox tb && !tb.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            tb.Focus();
        }
    }

    private void HotkeyBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb) return;
        if (ReferenceEquals(_recordingBox, tb)) return;

        // If switching directly from another box, restore that previous box first
        if (_recordingBox != null)
            _recordingBox.Text = _prevHotkeyText;

        _recordingBox = tb;
        _prevHotkeyText = tb.Text;
        _recordingFinishedNormally = false;

        // Pause our own global hotkeys while recording so pressing an existing hotkey won't trigger capture!
        _pauseHotkeys();
        _recorderHook.Start();

        tb.Text = "⏳ 请按下组合键...";
        SetHotkeyBanner("⌨️ 正在录制：请直接按下新组合键（如 Alt+Z / Ctrl+Shift+A / Win+Shift+X / F2），松手即自动生效；按 Esc 取消，按 Backspace 清空", isRecording: true);
    }

    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox tb) return;
        if (!ReferenceEquals(_recordingBox, tb)) return;

        if (!_recordingFinishedNormally)
            AbortRecordingIfActive();
    }

    private void CompleteRecording(string canonicalHotkey, bool cleared)
    {
        var tb = _recordingBox;
        if (tb == null) return;

        _recordingFinishedNormally = true;
        _recorderHook.Stop();
        _recordingBox = null;

        tb.Text = canonicalHotkey;
        Keyboard.ClearFocus();

        // Persist immediately and re-register all global hotkeys right now!
        PersistHotkeysAndApply(cleared
            ? "⚪ 已清空该快捷键并立即生效"
            : $"✅ 已录制「{canonicalHotkey}」并立即生效");
    }

    private void AbortRecordingIfActive()
    {
        var tb = _recordingBox;
        if (tb == null) return;

        _recordingFinishedNormally = true;
        _recorderHook.Stop();
        _recordingBox = null;

        tb.Text = _prevHotkeyText;
        Keyboard.ClearFocus();

        // Always restore global hotkeys whenever recording stops!
        var report = _reloadHotkeys();
        ApplyHotkeyReport(report);
    }

    private void PersistHotkeysAndApply(string? successPrefix = null)
    {
        var s = _settings.Current;
        s.ScreenshotHotkey = TxtScreenshotHotkey.Text.Trim();
        s.ToolbarCaptureHotkey = TxtToolbarCaptureHotkey.Text.Trim();
        s.SelectionHotkey = TxtSelectionHotkey.Text.Trim();
        s.MainWindowHotkey = TxtMainHotkey.Text.Trim();

        var report = _reloadHotkeys();
        _settings.Save(); // Save canonical normalized hotkeys!
        ApplyHotkeyReport(report);

        if (report.AllSucceeded && !string.IsNullOrWhiteSpace(successPrefix))
            SetHotkeyBanner(successPrefix, isWarning: false);
    }

    private void BtnClearHotkey_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string slot) return;
        switch (slot)
        {
            case "screenshot": TxtScreenshotHotkey.Text = ""; break;
            case "toolbar": TxtToolbarCaptureHotkey.Text = ""; break;
            case "selection": TxtSelectionHotkey.Text = ""; break;
            case "main": TxtMainHotkey.Text = ""; break;
        }
        PersistHotkeysAndApply("⚪ 已清空该快捷键并立即生效");
    }

    // Fallback WPF PreviewKeyDown (only runs if LL hook failed to attach for any OS reason)
    private void GlobalHotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        if (_recorderHook.IsActive) return;
        if (sender is not System.Windows.Controls.TextBox tb) return;

        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : (e.Key == Key.System ? e.SystemKey : e.Key);
        if (key == Key.Escape)
        {
            AbortRecordingIfActive();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None)
            return;

        if ((key == Key.Back || key == Key.Delete) && Keyboard.Modifiers == ModifierKeys.None)
        {
            CompleteRecording("", cleared: true);
            return;
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var keyName = NativeMethods.VirtualKeyToDisplayName(vk);
        if (string.IsNullOrEmpty(keyName)) return;

        var mods = Keyboard.Modifiers;
        bool hasWin = (mods & ModifierKeys.Windows) != 0 || Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
        bool hasCtrl = (mods & ModifierKeys.Control) != 0;
        bool hasAlt = (mods & ModifierKeys.Alt) != 0;
        bool hasShift = (mods & ModifierKeys.Shift) != 0;

        if (!hasWin && !hasCtrl && !hasAlt && !hasShift && !NativeMethods.IsAllowedStandaloneGlobalKey(vk))
        {
            SetHotkeyBanner($"「{keyName}」不能单独作为全局热键，请配合 Alt / Ctrl / Shift / Win 组合按下", isWarning: true);
            return;
        }

        var parts = new List<string>(5);
        if (hasWin) parts.Add("Win");
        if (hasCtrl) parts.Add("Ctrl");
        if (hasAlt) parts.Add("Alt");
        if (hasShift) parts.Add("Shift");
        parts.Add(keyName);
        CompleteRecording(string.Join("+", parts), cleared: false);
    }

    private void SingleKeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        if (sender is not System.Windows.Controls.TextBox tb) return;
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : (e.Key == Key.System ? e.SystemKey : e.Key);
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None)
            return;

        string keyName = key switch
        {
            Key.Return => "Enter",
            _ => key.ToString()
        };
        if (keyName.Length == 2 && keyName[0] == 'D' && char.IsDigit(keyName[1]))
            keyName = keyName[1].ToString();
        else if (keyName.StartsWith("NumPad") && keyName.Length == 7)
            keyName = keyName[6].ToString();

        tb.Text = keyName;
        SaveToolbarKeysOnly();
        SetHotkeyBanner($"✅ 已更新工具栏快捷键为「{keyName}」并立即生效");
    }

    private void SaveToolbarKeysOnly()
    {
        var k = _settings.Current.ToolbarKeys;
        k.Rectangle = KeyRect.Text.Trim();
        k.Ellipse = KeyEllipse.Text.Trim();
        k.Arrow = KeyArrow.Text.Trim();
        k.Brush = KeyBrush.Text.Trim();
        k.Mosaic = KeyMosaic.Text.Trim();
        k.Text = KeyText.Text.Trim();
        k.Highlight = KeyHighlight.Text.Trim();
        k.NumberStep = KeyNumber.Text.Trim();
        k.ColorPicker = KeyColor.Text.Trim();
        k.ExtractText = KeyOcr.Text.Trim();
        k.Translate = KeyTrans.Text.Trim();
        k.Pin = KeyPin.Text.Trim();
        k.SaveAs = KeySave.Text.Trim();
        k.CopyClipboard = KeyCopy.Text.Trim();
        _settings.Save();
    }

    private void BtnResetHotkeys_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        _settings.Current.ScreenshotHotkey = "Win+Shift+S";
        _settings.Current.ToolbarCaptureHotkey = "Win+Shift+D";
        _settings.Current.SelectionHotkey = "Alt+Q";
        _settings.Current.MainWindowHotkey = "Alt+W";
        _settings.Current.ToolbarKeys = new ToolbarShortcuts();
        LoadSettingsToUi();
        BtnSaveAllSettings_Click(sender, e);
    }

    private void BtnSaveAllSettings_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        var s = _settings.Current;
        s.ScreenshotHotkey = TxtScreenshotHotkey.Text.Trim();
        s.ToolbarCaptureHotkey = TxtToolbarCaptureHotkey.Text.Trim();
        s.SelectionHotkey = TxtSelectionHotkey.Text.Trim();
        s.MainWindowHotkey = TxtMainHotkey.Text.Trim();

        s.ToolbarKeys.Rectangle = KeyRect.Text.Trim();
        s.ToolbarKeys.Ellipse = KeyEllipse.Text.Trim();
        s.ToolbarKeys.Arrow = KeyArrow.Text.Trim();
        s.ToolbarKeys.Brush = KeyBrush.Text.Trim();
        s.ToolbarKeys.Mosaic = KeyMosaic.Text.Trim();
        s.ToolbarKeys.Text = KeyText.Text.Trim();
        s.ToolbarKeys.Highlight = KeyHighlight.Text.Trim();
        s.ToolbarKeys.NumberStep = KeyNumber.Text.Trim();
        s.ToolbarKeys.ColorPicker = KeyColor.Text.Trim();
        s.ToolbarKeys.ExtractText = KeyOcr.Text.Trim();
        s.ToolbarKeys.Translate = KeyTrans.Text.Trim();
        s.ToolbarKeys.Pin = KeyPin.Text.Trim();
        s.ToolbarKeys.SaveAs = KeySave.Text.Trim();
        s.ToolbarKeys.CopyClipboard = KeyCopy.Text.Trim();

        s.AutoCopyImageToClipboard = ChkAutoCopyClipboard.IsChecked == true;
        s.KeepPopupOpenOnBlur = ChkKeepPopupOpen.IsChecked == true;
        s.AutoTranslateOnRelease = ChkAutoTranslate.IsChecked == true;
        s.AutoSaveLookedUpWords = ChkAutoSaveWord.IsChecked == true;
        s.ClipboardMonitorEnabled = ChkClipboardMonitor.IsChecked == true;
        s.LaunchAtStartup = ChkLaunchAtStartup.IsChecked == true;

        s.RecordCountdownEnabled = ChkRecordCountdown.IsChecked == true;
        s.RecordMicEnabled = ChkRecordMic.IsChecked == true;
        s.RecordMicDevice = CmbMicDevice.SelectedItem?.ToString() ?? "";
        s.RecordSavePath = TxtRecordPath.Text.Trim();

        s.AutoSaveScreenshots = ChkAutoSaveGallery.IsChecked == true;
        s.CopyAutoSave = ChkCopyAutoSave.IsChecked == true;

        var requestedGalleryDir = TxtGalleryPath.Text.Trim();
        if (!string.IsNullOrWhiteSpace(requestedGalleryDir) &&
            !string.Equals(requestedGalleryDir, s.GalleryPath, StringComparison.OrdinalIgnoreCase))
        {
            _gallery.ChangeGalleryDirectory(requestedGalleryDir, migrateExisting: false);
        }

        s.RetentionPolicy = (RetentionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "permanent";
        s.SaveImageFormat = (ImageFormatCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "PNG";

        s.PreferredEngine = (EngineCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Youdao";
        s.OpenAiBaseUrl = TxtApiBase.Text.Trim();
        s.OpenAiApiKey = TxtApiKey.Text.Trim();
        s.OpenAiModel = TxtApiModel.Text.Trim();

        var report = _reloadHotkeys();
        _settings.Save();
        _gallery.ApplyRetentionPolicy();
        ApplyHotkeyReport(report);

        SettingsStatusText.Text = $"✅ 全部设置已保存 · {report.Summary}";
        SettingsStatusText.Visibility = Visibility.Visible;
        RefreshSidebarStats();
    }

    // ===== Quick Actions =====
    private void BtnQuickCapture_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        Hide();
        _startCapture(_settings.Current.AutoTranslateOnRelease, false);
    }

    private void BtnToolbarCapture_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        Hide();
        _startCapture(false, true);
    }

    private void RefreshMicList()
    {
        _ = System.Threading.Tasks.Task.Run(ScreenRecorderService.ListMicrophoneDevices).ContinueWith(t =>
        {
            if (t.IsFaulted || t.Result == null) return;
            var mics = t.Result;
            Dispatcher.BeginInvoke(() =>
            {
                CmbMicDevice.ItemsSource = mics;
                if (mics.Count > 0)
                {
                    var idx = mics.FindIndex(m => m.Equals(_settings.Current.RecordMicDevice, StringComparison.OrdinalIgnoreCase));
                    CmbMicDevice.SelectedIndex = idx >= 0 ? idx : 0;
                }
            });
        });
    }

    private void BtnRefreshMics_Click(object sender, RoutedEventArgs e) => RefreshMicList();

    private void BtnBrowseRecord_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择录屏视频保存目录",
            SelectedPath = TxtRecordPath.Text
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            TxtRecordPath.Text = dlg.SelectedPath;
    }

    private void BtnOpenRecordFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = string.IsNullOrWhiteSpace(_settings.Current.RecordSavePath) ? SettingsService.DefaultRecordDir : _settings.Current.RecordSavePath;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    // ===== Page 1: Lookup =====
    private async void BtnManualTranslate_Click(object sender, RoutedEventArgs e)
    {
        var text = InputQueryBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        ManualSpeedText.Text = "翻译中...";
        var srcLang = (CmbMainSrcLang.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        var tgtLang = (CmbMainTgtLang.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "zh";
        var res = await _translate.TranslateAsync(text, 0, srcLang, tgtLang);
        _lastManualResult = res;

        if (res.SingleWordDetail != null)
        {
            var d = res.SingleWordDetail;
            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrWhiteSpace(d.FlatTranslation)) sb.AppendLine(d.FlatTranslation);
            if (!string.IsNullOrWhiteSpace(d.WordForms)) sb.AppendLine($"\n【词形变换】{d.WordForms}");
            if (!string.IsNullOrWhiteSpace(d.Synonyms)) sb.AppendLine($"【同近义词】{d.Synonyms}");
            if (d.Phrases.Count > 0)
            {
                sb.AppendLine("\n【常用短语 / 搭配】");
                foreach (var p in d.Phrases.Take(6)) sb.AppendLine($"  • {p.Phrase}  —  {p.Translation}");
            }
            if (d.Sentences.Count > 0)
            {
                sb.AppendLine("\n【双语例句】");
                foreach (var s in d.Sentences.Take(3))
                {
                    sb.AppendLine($"  • {s.English}");
                    if (!string.IsNullOrWhiteSpace(s.Chinese)) sb.AppendLine($"    {s.Chinese}");
                }
            }
            ManualResultBox.Text = sb.ToString().Trim();
        }
        else
        {
            ManualResultBox.Text = res.TranslatedText;
        }
        ManualSpeedText.Text = $"⚡ {res.TranslateMs}ms · {res.EngineName}";
        ManualPhoneticText.Text = res.Phonetic;
        ManualTagText.Text = string.IsNullOrWhiteSpace(res.WordTag) ? "" : $"[{res.WordTag}]";

        if (_settings.Current.AutoSaveLookedUpWords && !text.Contains(' ') && text.Length <= 30)
        {
            var phSum = res.SingleWordDetail != null
                ? string.Join("；", res.SingleWordDetail.Phrases.Take(2).Select(p => $"{p.Phrase}({p.Translation})"))
                : "";
            _dict.AddOrUpdateVocab(text, res.Phonetic, res.TranslatedText, "", res.WordTag, phSum);
        }
    }

    private void InputQueryBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Enter -> immediately translate; Shift+Enter -> insert newline!
        if ((e.Key == Key.Enter || e.Key == Key.Return) && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            BtnManualTranslate_Click(sender, e);
        }
    }

    private void BtnManualSaveVocab_Click(object sender, RoutedEventArgs e)
    {
        var word = InputQueryBox.Text.Trim();
        var trans = ManualResultBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(trans)) return;

        _dict.AddOrUpdateVocab(word, _lastManualResult?.Phonetic ?? "", trans, "", _lastManualResult?.WordTag ?? "手动查词");
        ManualSpeedText.Text = $"⭐ 已收藏「{(word.Length > 20 ? word[..20] + "..." : word)}」";
    }

    private void BtnManualCopy_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(ManualResultBox.Text))
            BitmapHelper.SafeSetClipboardText(ManualResultBox.Text);
    }

    // ===== Page 2: Gallery =====
    private void RefreshGallery()
    {
        double cw = Math.Clamp(_settings.Current.GalleryCardWidth, 210, 420);
        if (GallerySizeSlider != null && Math.Abs(GallerySizeSlider.Value - cw) > 0.5)
            GallerySizeSlider.Value = cw;
        _galleryCards = _gallery.Items.Select(x => new GalleryCardView(x, cw)).ToList();
        GalleryItemsControl.ItemsSource = _galleryCards;
        GallerySubtitle.Text = $"共 {_galleryCards.Count} 张历史截图 · 保存目录：{_settings.Current.GalleryPath}";
        RefreshSidebarStats();
    }

    private void GallerySizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        double cw = Math.Round(Math.Clamp(e.NewValue, 210, 420));
        foreach (var card in _galleryCards)
            card.CardWidth = cw;
        _settings.Current.GalleryCardWidth = cw;
        _settings.Save();
    }

    private void BtnGalleryCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is GalleryItem item && File.Exists(item.FilePath))
        {
            using var bmp = new Bitmap(item.FilePath);
            BitmapHelper.CopyBitmapToClipboard(bmp);
            GallerySubtitle.Text = $"✅ 已复制 {item.FileName} 到剪贴板（可直接 Ctrl+V 粘贴）";
        }
    }

    private void BtnGalleryTranslate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is GalleryItem item && File.Exists(item.FilePath))
        {
            using var bmp = new Bitmap(item.FilePath);
            _translateBitmap((Bitmap)bmp.Clone());
        }
    }

    private void BtnGalleryPin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is GalleryItem item && File.Exists(item.FilePath))
        {
            using var bmp = new Bitmap(item.FilePath);
            _pinBitmap((Bitmap)bmp.Clone());
        }
    }

    private void BtnGalleryDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is GalleryItem item)
            _gallery.DeleteItem(item.Id, deleteFile: true);
    }

    private void BtnClearGallery_Click(object sender, RoutedEventArgs e)
    {
        if (_gallery.Items.Count == 0) return;
        if (System.Windows.MessageBox.Show($"确定要删除图库中全部 {_gallery.Items.Count} 张截图文件吗？", "清空图库", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            _gallery.ClearAll(deleteFiles: true);
    }

    private void BtnOpenGalleryFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = string.IsNullOrWhiteSpace(_settings.Current.GalleryPath) ? SettingsService.DefaultGalleryDir : _settings.Current.GalleryPath;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void GalleryThumb_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is GalleryItem item && File.Exists(item.FilePath))
        {
            Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
        }
    }

    private void BtnBrowseGallery_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择新的截图图库保存文件夹",
            SelectedPath = _settings.Current.GalleryPath
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        var newDir = dlg.SelectedPath;
        if (string.Equals(newDir, _settings.Current.GalleryPath, StringComparison.OrdinalIgnoreCase)) return;

        bool migrate = false;
        if (_gallery.Items.Count > 0)
        {
            var r = System.Windows.MessageBox.Show(
                $"是否将现有图库中的 {_gallery.Items.Count} 张截图一并移动到新文件夹？\n\n新位置：{newDir}",
                "更改图库位置",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            migrate = r == MessageBoxResult.Yes;
        }

        var (migrated, discovered) = _gallery.ChangeGalleryDirectory(newDir, migrate);
        TxtGalleryPath.Text = newDir;
        SettingsStatusText.Text = $"✅ 图库位置已更改为：{newDir}（迁移 {migrated} 张，发现已有 {discovered} 张）";
        SettingsStatusText.Visibility = Visibility.Visible;
        GallerySubtitle.Text = $"共 {_gallery.Items.Count} 张 · 已切换到新图库目录：{newDir}";
    }

    // ===== Page 3: Vocab Book =====
    private void RefreshVocabGrid()
    {
        var kw = (VocabSearchBox.Text ?? "").Trim();
        bool unmasteredOnly = ChkUnmasteredOnly.IsChecked == true;

        IEnumerable<VocabItem> query = _dict.Vocab;
        if (unmasteredOnly) query = query.Where(v => !v.Mastered);
        if (!string.IsNullOrEmpty(kw))
        {
            query = query.Where(v =>
                v.Word.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                v.Translation.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                v.Tag.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        var rows = query.Select(v => new VocabRowView(v)).ToList();
        VocabGrid.ItemsSource = rows;
        VocabCountText.Text = $"显示 {rows.Count} / 共 {_dict.Vocab.Count} 词";
        RefreshSidebarStats();
    }

    private void VocabSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshVocabGrid();
    private void VocabFilter_Changed(object sender, RoutedEventArgs e) => RefreshVocabGrid();

    private void BtnToggleMastered_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in VocabGrid.SelectedItems.Cast<VocabRowView>().ToList())
            _dict.ToggleMastered(row.Word);
    }

    private void BtnDeleteVocab_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in VocabGrid.SelectedItems.Cast<VocabRowView>().ToList())
            _dict.RemoveVocab(row.Word);
    }

    private List<VocabItem> GetVocabItemsForPrint()
    {
        var selected = VocabGrid.SelectedItems.Cast<VocabRowView>().Select(r => r.Source).ToList();
        if (selected.Count > 0) return selected;
        if (VocabGrid.ItemsSource is IEnumerable<VocabRowView> visible)
            return visible.Select(r => r.Source).ToList();
        return _dict.Vocab.ToList();
    }

    private void ExportPrint(PrintSheetMode mode)
    {
        var items = GetVocabItemsForPrint();
        if (items.Count == 0)
        {
            System.Windows.MessageBox.Show("生词本里还没有单词，先截图翻译或查词收藏几个生词吧！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PrintExportService.ExportPrintableHtml(items, mode);
    }

    private void BtnPrintBilingual_Click(object sender, RoutedEventArgs e) => ExportPrint(PrintSheetMode.BilingualTwoColumn);
    private void BtnPrintSelfTest_Click(object sender, RoutedEventArgs e) => ExportPrint(PrintSheetMode.SelfTestBlank);
    private void BtnPrintContext_Click(object sender, RoutedEventArgs e) => ExportPrint(PrintSheetMode.WithContext);

    // ===== Page 4: Dictionaries =====
    private void RefreshDictGrid()
    {
        DictGrid.ItemsSource = null;
        DictGrid.ItemsSource = _dict.Dictionaries.ToList();
        ChkBuiltinCet4.IsChecked = _dict.IsBuiltinEnabled("cet4");
        ChkBuiltinCet6.IsChecked = _dict.IsBuiltinEnabled("cet6");
        ChkBuiltinKaoyan.IsChecked = _dict.IsBuiltinEnabled("kaoyan");
        RefreshSidebarStats();
    }

    private async void ChkBuiltinDict_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox chk || chk.Tag is not string id) return;
        bool enable = chk.IsChecked == true;
        chk.IsEnabled = false;
        DictStatusText.Text = enable ? "⏳ 正在解压并载入内置词库，请稍候..." : "⏳ 正在移除内置词库...";
        try
        {
            var (_, msg) = await _dict.SetBuiltinDictionaryEnabledAsync(id, enable);
            DictStatusText.Text = msg;
        }
        finally
        {
            chk.IsEnabled = true;
            RefreshDictGrid();
        }
    }

    private async void BtnImportDict_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择四六级 / 考研 / ECDICT 大词典文件",
            Filter = "词典文件 (*.json;*.jsonl;*.csv;*.tsv;*.txt)|*.json;*.jsonl;*.csv;*.tsv;*.txt|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        DictStatusText.Text = "⏳ 正在后台解析并导入大词典，请稍候...";
        var (count, msg) = await _dict.ImportDictionaryFileAsync(dlg.FileName, ImportDictNameBox.Text.Trim(), ImportDictTagBox.Text.Trim());
        DictStatusText.Text = msg;
        if (count == 0)
            System.Windows.MessageBox.Show(msg, "导入提示", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BtnRemoveDict_Click(object sender, RoutedEventArgs e)
    {
        if (DictGrid.SelectedItem is DictMetadata meta)
        {
            _dict.RemoveDictionary(meta.FileName);
            DictStatusText.Text = $"已删除词典「{meta.Name}」";
        }
    }

    private void BuildThemeSwatches()
    {
        if (ThemeSwatchesWrap == null) return;
        ThemeSwatchesWrap.Children.Clear();
        var activeId = ThemeService.Current.Id;

        foreach (var preset in ThemeService.Presets)
        {
            bool isSelected = string.Equals(preset.Id, activeId, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Width = 172,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(11, 9, 11, 9),
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = preset.Id
            };
            card.SetResourceReference(Border.BackgroundProperty, isSelected ? "BgNavSelected" : "BgInput");
            card.SetResourceReference(Border.BorderBrushProperty, isSelected ? "AccentBlue" : "BorderSubtle");

            var sp = new StackPanel();
            var swatchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var dots = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            dots.Children.Add(new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 4, 0),
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(preset.PreviewBg)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(80, 128, 128, 128)),
                BorderThickness = new Thickness(1)
            });
            dots.Children.Add(new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 4, 0),
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(preset.PreviewCard)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(80, 128, 128, 128)),
                BorderThickness = new Thickness(1)
            });
            dots.Children.Add(new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(preset.PreviewAccent))
            });

            if (isSelected)
            {
                var check = new TextBlock { Text = "✓ 当前", FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                check.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlue");
                DockPanel.SetDock(check, Dock.Right);
                swatchRow.Children.Add(check);
            }
            swatchRow.Children.Add(dots);
            sp.Children.Add(swatchRow);

            var title = new TextBlock { Text = preset.Name, FontSize = 13, FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            sp.Children.Add(title);

            var sub = new TextBlock { Text = preset.Subtitle, FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            sp.Children.Add(sub);

            card.Child = sp;
            var id = preset.Id;
            card.MouseLeftButtonDown += (_, _) => SelectTheme(id);
            ThemeSwatchesWrap.Children.Add(card);
        }
    }

    private void SelectTheme(string themeId)
    {
        _settings.Current.ThemeId = themeId;
        // Switching to a named preset clears custom overrides so the preset shines cleanly
        _settings.Current.CustomAccentColor = "";
        _settings.Current.CustomTitleColor = "";
        _settings.Current.CustomTextColor = "";
        _settings.Current.CustomBgColor = "";
        ThemeService.ApplyTheme(_settings.Current);
        _settings.Save();
        BuildThemeSwatches();
        UpdateCustomColorPreviews();
    }

    private void BuildCustomColorSwatches()
    {
        PopulateQuickSwatches(AccentQuickSwatches, "accent", new[] { "#1677FF", "#0A84FF", "#10B981", "#7C3AED", "#EC4899", "#F59E0B", "#EF4444", "#06B6D4" });
        PopulateQuickSwatches(TitleQuickSwatches, "title", new[] { "#0F172A", "#1677FF", "#065F46", "#92400E", "#BE185D", "#64D2FF", "#A78BFA", "#F5F5F7" });
        PopulateQuickSwatches(TextQuickSwatches, "text", new[] { "#1E293B", "#111827", "#334155", "#1C2E24", "#2C241B", "#F5F5F7", "#E2E8F0", "#CBD5E1" });
        PopulateQuickSwatches(BgQuickSwatches, "bg", new[] { "#FFFFFF", "#F4F6F9", "#EBF3EC", "#F5F0E6", "#FDF5F7", "#141418", "#0C1426", "#1A1625" });
        PopulateQuickSwatches(PopupBgQuickSwatches, "popup_bg", new[] { "#18181E", "#0C1426", "#1E1B2E", "#FFFFFF", "#F4F6F9", "#EBF3EC", "#F5F0E6", "#FDF5F7" });
        PopulateQuickSwatches(PopupTextQuickSwatches, "popup_text", new[] { "#F8FAFC", "#FFFFFF", "#FDE68A", "#7DD3FC", "#86EFAC", "#1E293B", "#0F172A", "#2C241B" });

        double bgOp = Math.Clamp(_settings.Current.PopupOpacity, 0.0, 1.0);
        double txtOp = Math.Clamp(_settings.Current.PopupTextOpacity, 0.0, 1.0);
        if (SettingsPopupBgOpSlider != null)
        {
            SettingsPopupBgOpSlider.Value = bgOp;
            SettingsPopupBgOpText.Text = $"{(int)Math.Round(bgOp * 100)}%";
        }
        if (SettingsPopupTextOpSlider != null)
        {
            SettingsPopupTextOpSlider.Value = txtOp;
            SettingsPopupTextOpText.Text = $"{(int)Math.Round(txtOp * 100)}%";
        }
        UpdateCustomColorPreviews();
    }

    private void PopulateQuickSwatches(WrapPanel? panel, string slot, string[] hexes)
    {
        if (panel == null) return;
        panel.Children.Clear();
        foreach (var hex in hexes)
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var dot = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(0, 2, 7, 2),
                Background = new SolidColorBrush(color),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"点击应用颜色 {hex}"
            };
            var capturedHex = hex;
            dot.MouseLeftButtonDown += (_, _) => ApplyCustomColorSlot(slot, capturedHex);
            panel.Children.Add(dot);
        }
    }

    private void ApplyCustomColorSlot(string slot, string hex)
    {
        switch (slot)
        {
            case "accent": _settings.Current.CustomAccentColor = hex; break;
            case "title": _settings.Current.CustomTitleColor = hex; break;
            case "text": _settings.Current.CustomTextColor = hex; break;
            case "bg": _settings.Current.CustomBgColor = hex; break;
            case "popup_bg": _settings.Current.PopupBgColor = hex; break;
            case "popup_text": _settings.Current.PopupTextColor = hex; break;
        }
        ThemeService.ApplyTheme(_settings.Current);
        _settings.Save();
        BuildThemeSwatches();
        UpdateCustomColorPreviews();
    }

    private void UpdateCustomColorPreviews()
    {
        if (PreviewAccentColor == null) return;
        PreviewAccentColor.Background = new SolidColorBrush(ThemeService.GetResourceColor("AccentBlue", System.Windows.Media.Color.FromRgb(10, 132, 255)));
        PreviewTitleColor.Background = new SolidColorBrush(ThemeService.GetResourceColor("TextTitle", System.Windows.Media.Color.FromRgb(100, 210, 255)));
        PreviewTextColor.Background = new SolidColorBrush(ThemeService.GetResourceColor("TextPrimary", System.Windows.Media.Color.FromRgb(245, 245, 247)));
        PreviewBgColor.Background = new SolidColorBrush(ThemeService.GetResourceColor("BgDeep", System.Windows.Media.Color.FromRgb(20, 20, 24)));

        var pBg = ThemeService.TryParseColor(_settings.Current.PopupBgColor, out var c1)
            ? c1 : ThemeService.GetResourceColor("BgDeep", System.Windows.Media.Color.FromRgb(24, 24, 30));
        var pTxt = ThemeService.TryParseColor(_settings.Current.PopupTextColor, out var c2)
            ? c2 : ThemeService.GetResourceColor("TextPrimary", System.Windows.Media.Color.FromRgb(248, 250, 252));
        if (PreviewPopupBgColor != null) PreviewPopupBgColor.Background = new SolidColorBrush(pBg);
        if (PreviewPopupTextColor != null) PreviewPopupTextColor.Background = new SolidColorBrush(pTxt);
    }

    private void SettingsPopupBgOpSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        double op = Math.Clamp(e.NewValue, 0.0, 1.0);
        SettingsPopupBgOpText.Text = $"{(int)Math.Round(op * 100)}%";
        _settings.Current.PopupOpacity = Math.Round(op, 2);
        _settings.Save();
    }

    private void SettingsPopupTextOpSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        double op = Math.Clamp(e.NewValue, 0.0, 1.0);
        SettingsPopupTextOpText.Text = $"{(int)Math.Round(op * 100)}%";
        _settings.Current.PopupTextOpacity = Math.Round(op, 2);
        _settings.Save();
    }

    private void BtnPickCustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string slot) return;
        var current = slot switch
        {
            "accent" => ThemeService.GetResourceColor("AccentBlue", System.Windows.Media.Color.FromRgb(10, 132, 255)),
            "title" => ThemeService.GetResourceColor("TextTitle", System.Windows.Media.Color.FromRgb(100, 210, 255)),
            "text" => ThemeService.GetResourceColor("TextPrimary", System.Windows.Media.Color.FromRgb(245, 245, 247)),
            "popup_bg" => ThemeService.TryParseColor(_settings.Current.PopupBgColor, out var pb) ? pb : ThemeService.GetResourceColor("BgDeep", System.Windows.Media.Color.FromRgb(24, 24, 30)),
            "popup_text" => ThemeService.TryParseColor(_settings.Current.PopupTextColor, out var pt) ? pt : ThemeService.GetResourceColor("TextPrimary", System.Windows.Media.Color.FromRgb(248, 250, 252)),
            _ => ThemeService.GetResourceColor("BgDeep", System.Windows.Media.Color.FromRgb(20, 20, 24))
        };

        using var dlg = new System.Windows.Forms.ColorDialog
        {
            AllowFullOpen = true,
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B)
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            var c = System.Windows.Media.Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B);
            ApplyCustomColorSlot(slot, ThemeService.ToHex(c));
        }
    }

    private void BtnResetCustomColors_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.CustomAccentColor = "";
        _settings.Current.CustomTitleColor = "";
        _settings.Current.CustomTextColor = "";
        _settings.Current.CustomBgColor = "";
        _settings.Current.PopupBgColor = "";
        _settings.Current.PopupTextColor = "";
        ThemeService.ApplyTheme(_settings.Current);
        _settings.Save();
        BuildThemeSwatches();
        UpdateCustomColorPreviews();
    }

    private void BtnQuickTheme_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var preset in ThemeService.Presets)
        {
            bool active = string.Equals(preset.Id, ThemeService.Current.Id, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem
            {
                Header = $"{(active ? "✓ " : "    ")}{preset.Name} — {preset.Subtitle}",
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
            };
            var id = preset.Id;
            item.Click += (_, _) => SelectTheme(id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var customItem = new MenuItem { Header = "🎨 自由调色板（自选主题/标题/字体/背景色）..." };
        customItem.Click += (_, _) => SwitchToPage("settings");
        menu.Items.Add(customItem);

        menu.PlacementTarget = BtnQuickTheme;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void RestoreLayoutFromSettings()
    {
        var s = _settings.Current;
        if (s.MainWindowWidth >= MinWidth && s.MainWindowWidth <= 3840) Width = s.MainWindowWidth;
        if (s.MainWindowHeight >= MinHeight && s.MainWindowHeight <= 2160) Height = s.MainWindowHeight;
        if (s.MainWindowMaximized) WindowState = WindowState.Maximized;

        _savedSidebarWidth = Math.Clamp(s.SidebarWidth, 168, 360);
        _sidebarCollapsed = s.SidebarCollapsed;
        if (_sidebarCollapsed)
        {
            SidebarCol.MinWidth = 0;
            SidebarCol.Width = new GridLength(0);
            SidebarBorder.Visibility = Visibility.Collapsed;
            SidebarSplitter.Visibility = Visibility.Collapsed;
            SidebarToggleArrow.Data = Geometry.Parse("M 1,1 L 5,5.5 L 1,10");
            BtnToggleSidebar.ToolTip = "向右展开左侧导航栏";
        }
        else
        {
            SidebarCol.MinWidth = 168;
            SidebarCol.Width = new GridLength(_savedSidebarWidth);
        }

        if (s.ReaderLeftColStar > 0.1 && s.ReaderRightColStar > 0.1)
        {
            ReaderLeftCol.Width = new GridLength(s.ReaderLeftColStar, GridUnitType.Star);
            ReaderRightCol.Width = new GridLength(s.ReaderRightColStar, GridUnitType.Star);
        }
        if (s.ReaderOrigRowStar > 0.1 && s.ReaderTransRowStar > 0.1)
        {
            ReaderOrigRow.Height = new GridLength(s.ReaderOrigRowStar, GridUnitType.Star);
            ReaderTransRow.Height = new GridLength(s.ReaderTransRowStar, GridUnitType.Star);
        }
        if (s.LookupInputRowHeight >= 60 && s.LookupInputRowHeight <= 800)
            LookupInputRow.Height = new GridLength(s.LookupInputRowHeight);
        if (s.DictTopRowHeight >= 120 && s.DictTopRowHeight <= 800)
            DictTopRow.Height = new GridLength(s.DictTopRowHeight);

        _currentReaderFontSize = Math.Clamp(s.ReaderFontSize <= 0 ? 14.0 : s.ReaderFontSize, 10.0, 28.0);
        ApplyReaderFontSize(_currentReaderFontSize, save: false);
    }

    private double _currentReaderFontSize = 14.0;
    private System.Windows.Threading.DispatcherTimer? _mainResizeSaveDebounce;

    private void BtnReaderFontDown_Click(object sender, RoutedEventArgs e) => ApplyReaderFontSize(_currentReaderFontSize - 1.0, save: true);
    private void BtnReaderFontUp_Click(object sender, RoutedEventArgs e) => ApplyReaderFontSize(_currentReaderFontSize + 1.0, save: true);

    private void ApplyReaderFontSize(double size, bool save)
    {
        _currentReaderFontSize = Math.Clamp(Math.Round(size * 2) / 2.0, 10.0, 28.0);
        ReaderOriginalBlock.FontSize = _currentReaderFontSize;
        ReaderOriginalBlock.LineHeight = Math.Round(_currentReaderFontSize * 1.6);
        ReaderTranslatedBox.FontSize = _currentReaderFontSize;
        ReaderDictWord.FontSize = Math.Round(_currentReaderFontSize + 2.0);
        double dictBodySize = Math.Max(10.0, _currentReaderFontSize - 1.0);
        ReaderDictBody.FontSize = dictBodySize;
        ReaderDictBody.LineHeight = Math.Round(dictBodySize * 1.52);
        ReaderFontSizeText.Text = $"{Math.Round(_currentReaderFontSize):0}";

        if (save)
        {
            _settings.Current.ReaderFontSize = _currentReaderFontSize;
            _settings.Save();
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _mainResizeSaveDebounce ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _mainResizeSaveDebounce.Stop();
        _mainResizeSaveDebounce.Tick -= MainResizeSaveDebounce_Tick;
        _mainResizeSaveDebounce.Tick += MainResizeSaveDebounce_Tick;
        _mainResizeSaveDebounce.Start();
    }

    private void MainResizeSaveDebounce_Tick(object? sender, EventArgs e)
    {
        _mainResizeSaveDebounce?.Stop();
        try
        {
            _settings.Current.MainWindowMaximized = WindowState == WindowState.Maximized;
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (bounds.Width >= MinWidth && bounds.Width <= 3840)
                _settings.Current.MainWindowWidth = Math.Round(bounds.Width);
            if (bounds.Height >= MinHeight && bounds.Height <= 2160)
                _settings.Current.MainWindowHeight = Math.Round(bounds.Height);
            _settings.Save();
        }
        catch { }
    }

    private void SidebarSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_sidebarCollapsed && SidebarCol.ActualWidth >= 160)
        {
            _savedSidebarWidth = Math.Round(SidebarCol.ActualWidth);
            _settings.Current.SidebarWidth = _savedSidebarWidth;
            _settings.Save();
        }
    }

    private void ReaderColSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (ReaderLeftCol.Width.IsStar && ReaderRightCol.Width.IsStar)
        {
            double total = Math.Max(0.01, ReaderLeftCol.Width.Value + ReaderRightCol.Width.Value);
            _settings.Current.ReaderLeftColStar = Math.Round(ReaderLeftCol.Width.Value / total * 2.5, 4);
            _settings.Current.ReaderRightColStar = Math.Round(ReaderRightCol.Width.Value / total * 2.5, 4);
            _settings.Save();
        }
    }

    private void ReaderRowSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (ReaderOrigRow.Height.IsStar && ReaderTransRow.Height.IsStar)
        {
            double orig = Math.Max(0.05, ReaderOrigRow.Height.Value);
            double trans = Math.Max(0.05, ReaderTransRow.Height.Value);
            double bot = (ReaderBottomPanel.Visibility == Visibility.Visible && ReaderBottomRow.Height.IsStar)
                ? Math.Max(0.05, ReaderBottomRow.Height.Value)
                : 0;
            double sum = orig + trans + bot;
            double scale = (bot > 0 ? 2.7 : 2.05) / Math.Max(0.01, sum);
            _settings.Current.ReaderOrigRowStar = Math.Round(orig * scale, 4);
            _settings.Current.ReaderTransRowStar = Math.Round(trans * scale, 4);
            if (bot > 0)
                _settings.Current.ReaderBottomRowStar = Math.Round(bot * scale, 4);
            _settings.Save();
        }
    }

    private void LookupSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (LookupInputRow.ActualHeight >= 60)
        {
            _settings.Current.LookupInputRowHeight = Math.Round(LookupInputRow.ActualHeight);
            _settings.Save();
        }
    }

    private void DictSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (DictTopRow.ActualHeight >= 120)
        {
            _settings.Current.DictTopRowHeight = Math.Round(DictTopRow.ActualHeight);
            _settings.Save();
        }
    }

    private void SaveMainWindowGeometry()
    {
        _settings.Current.MainWindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal && Width >= MinWidth && Height >= MinHeight)
        {
            _settings.Current.MainWindowWidth = Math.Round(Width);
            _settings.Current.MainWindowHeight = Math.Round(Height);
        }
        _settings.Save();
    }

    private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        if (_sidebarCollapsed)
        {
            if (SidebarCol.ActualWidth >= 160)
                _savedSidebarWidth = SidebarCol.ActualWidth;
            SidebarCol.MinWidth = 0;
            SidebarCol.Width = new GridLength(0);
            SidebarBorder.Visibility = Visibility.Collapsed;
            SidebarSplitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            SidebarBorder.Visibility = Visibility.Visible;
            SidebarSplitter.Visibility = Visibility.Visible;
            SidebarCol.MinWidth = 168;
            SidebarCol.Width = new GridLength(Math.Clamp(_savedSidebarWidth, 168, 360));
        }
        _settings.Current.SidebarCollapsed = _sidebarCollapsed;
        _settings.Current.SidebarWidth = Math.Round(_savedSidebarWidth);
        _settings.Save();
        SidebarToggleArrow.Data = Geometry.Parse(_sidebarCollapsed ? "M 1,1 L 5,5.5 L 1,10" : "M 5,1 L 1,5.5 L 5,10");
        BtnToggleSidebar.ToolTip = _sidebarCollapsed ? "向右展开左侧导航栏" : "向左收起左侧导航栏（让阅读与翻译区更大）";
    }

    private void BtnWinMin_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        WindowState = WindowState.Minimized;
    }

    private void BtnWinMax_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (IconWinMax == null) return;
        // Authentic Windows 11 Restore double-square icon when maximized, single crisp square when normal!
        IconWinMax.Data = Geometry.Parse(WindowState == WindowState.Maximized
            ? "M 2.5,0.5 L 9.5,0.5 L 9.5,7.5 M 0.5,2.5 L 7.5,2.5 L 7.5,9.5 L 0.5,9.5 Z"
            : "M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z");
    }

    private void BtnWinClose_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        Hide();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        AbortRecordingIfActive();
        SaveMainWindowGeometry();
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _recorderHook.Dispose();
            _docReader.Dispose();
        }
    }

    // ===== Page 2B: Zhiyun-Style Document Reader & Translator (PDF / Word / TXT) =====
    private void RefreshRecentDocs()
    {
        if (RecentDocsList == null) return;
        var list = _settings.Current.RecentDocuments
            .Where(d => !string.IsNullOrWhiteSpace(d.FilePath))
            .OrderByDescending(d => d.LastOpenedAt)
            .Take(20)
            .Select(d => new RecentDocRowView(d))
            .ToList();
        RecentDocsList.ItemsSource = list;
        RecentDocsEmptyHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnClearRecentDocs.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RecordRecentDocument(string path, int pageIndex, int pageCount)
    {
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        var list = _settings.Current.RecentDocuments;
        list.RemoveAll(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, new RecentDocItem
        {
            FilePath = path,
            FileName = System.IO.Path.GetFileName(path),
            FileSizeBytes = size,
            LastPageIndex = Math.Max(0, pageIndex),
            PageCount = Math.Max(1, pageCount),
            LastOpenedAt = DateTime.Now
        });
        if (list.Count > 25) list.RemoveRange(25, list.Count - 25);
        _settings.Save();
        RefreshRecentDocs();
    }

    private void UpdateCurrentRecentPage(int pageIndex)
    {
        if (!_docReader.IsLoaded) return;
        var item = _settings.Current.RecentDocuments.FirstOrDefault(d =>
            string.Equals(d.FilePath, _docReader.FilePath, StringComparison.OrdinalIgnoreCase));
        if (item != null)
        {
            item.LastPageIndex = Math.Max(0, pageIndex);
            item.PageCount = Math.Max(1, _docReader.PageCount);
            item.LastOpenedAt = DateTime.Now;
            _settings.Save();
            RefreshRecentDocs();
        }
    }

    private void ShowReaderHomeTab()
    {
        ReaderTabHome.SetResourceReference(Border.BackgroundProperty, "BgSurface");
        ReaderTabHomeText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlue");
        ReaderTabDoc.SetResourceReference(Border.BackgroundProperty, "BgTabBar");

        ReaderEmptyState.Visibility = Visibility.Visible;
        ReaderModeBar.Visibility = Visibility.Collapsed;
        ReaderPdfControls.Visibility = Visibility.Collapsed;
        ReaderAnnotateBar.Visibility = Visibility.Collapsed;
        ReaderPagesBar.Visibility = Visibility.Collapsed;
        ReaderSearchBar.Visibility = Visibility.Collapsed;
        ReaderPdfScroll.Visibility = Visibility.Collapsed;
        ReaderPagesGridScroll.Visibility = Visibility.Collapsed;
        ReaderTextViewer.Visibility = Visibility.Collapsed;
        RefreshRecentDocs();
    }

    private void ShowReaderDocTab()
    {
        if (!_docReader.IsLoaded)
        {
            ShowReaderHomeTab();
            return;
        }
        ReaderTabDoc.Visibility = Visibility.Visible;
        ReaderTabDoc.SetResourceReference(Border.BackgroundProperty, "BgSurface");
        ReaderTabHome.SetResourceReference(Border.BackgroundProperty, "BgTabBar");
        ReaderTabHomeText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        ReaderEmptyState.Visibility = Visibility.Collapsed;
        ReaderModeBar.Visibility = Visibility.Visible;
        ReaderPdfControls.Visibility = _docReader.Kind == ReaderDocKind.Pdf && ReaderModePage.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyReaderViewMode();
    }

    private void ReaderTabHome_Click(object sender, MouseButtonEventArgs e) => ShowReaderHomeTab();
    private void ReaderTabDoc_Click(object sender, MouseButtonEventArgs e) => ShowReaderDocTab();

    private void BtnReaderCloseDoc_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ClearReaderSearchState();
        _annotService.LoadForDocument("");
        _selectedPdfPages.Clear();
        ClearContinuousPdfSlots();
        _docReader.CloseCurrent();
        ReaderTabDoc.Visibility = Visibility.Collapsed;
        ShowReaderHomeTab();
    }

    private void ReaderOpenCard_Click(object sender, MouseButtonEventArgs e) => BtnReaderOpen_Click(sender, e);

    private async void RecentDocItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            if (!File.Exists(path))
            {
                System.Windows.MessageBox.Show($"该文件已移动或删除：\n{path}", "文件不存在", MessageBoxButton.OK, MessageBoxImage.Warning);
                _settings.Current.RecentDocuments.RemoveAll(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
                _settings.Save();
                RefreshRecentDocs();
                return;
            }
            var saved = _settings.Current.RecentDocuments.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
            await OpenReaderDocumentAsync(path, saved?.LastPageIndex ?? 0);
        }
    }

    private void BtnRemoveRecentDoc_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            _settings.Current.RecentDocuments.RemoveAll(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
            _settings.Save();
            RefreshRecentDocs();
        }
    }

    private void BtnClearRecentDocs_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.RecentDocuments.Clear();
        _settings.Save();
        RefreshRecentDocs();
    }

    private async void BtnReaderOpen_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要阅读翻译的文献或文档",
            Filter = "支持的文献 (*.pdf;*.docx;*.txt;*.md)|*.pdf;*.docx;*.txt;*.md|PDF 论文 (*.pdf)|*.pdf|Word 文档 (*.docx)|*.docx|文本文件 (*.txt;*.md)|*.txt;*.md|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        await OpenReaderDocumentAsync(dlg.FileName);
    }

    private void PageReader_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void PageReader_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            await OpenReaderDocumentAsync(files[0]);
        }
    }

    private async System.Threading.Tasks.Task OpenReaderDocumentAsync(string path, int startPageIndex = 0)
    {
        ReaderTabDoc.Visibility = Visibility.Visible;
        ReaderDocTitle.Text = "⏳ 正在载入...";
        var (ok, msg) = await _docReader.LoadFileAsync(path);
        if (!ok)
        {
            ReaderTabDoc.Visibility = Visibility.Collapsed;
            System.Windows.MessageBox.Show(msg, "打开文献失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            ShowReaderHomeTab();
            return;
        }

        ReaderDocTitle.Text = _docReader.FileName;
        ClearReaderSearchState();
        _annotService.LoadForDocument(path);
        _selectedPdfPages.Clear();
        ReaderDictCard.Visibility = Visibility.Collapsed;
        ReaderTermsCard.Visibility = Visibility.Collapsed;
        SyncReaderBottomVisibility();
        _readerPageIndex = Math.Clamp(startPageIndex, 0, Math.Max(0, _docReader.PageCount - 1));
        _readerZoom = 1.0;
        ReaderZoomText.Text = "100%";

        RecordRecentDocument(path, _readerPageIndex, _docReader.PageCount);

        if (_docReader.Kind == ReaderDocKind.Pdf)
        {
            ReaderModePage.IsChecked = true;
            ShowReaderDocTab();
            ReaderPdfScroll.UpdateLayout();
            _readerBaseFitWidth = Math.Max(680, ReaderPdfScroll.ActualWidth - 36);
            await BuildContinuousPdfSlotsAsync(_readerPageIndex);
        }
        else
        {
            ClearContinuousPdfSlots();
            ReaderModeText.IsChecked = true;
            ShowReaderDocTab();
            ReaderTextViewer.Text = _docReader.FullPlainText;
            ReaderTextViewer.ScrollToHome();
        }
    }

    private const double PdfPageGap = 14.0;
    private readonly List<PdfPageSlot> _pdfPageSlots = new();
    private int _pdfDocSessionId;
    private bool _suppressScrollSync;

    private sealed class PdfPageSlot
    {
        public int PageIndex { get; set; }
        public double AspectRatio { get; set; } = 0.707;
        public Grid HostGrid { get; set; } = null!;
        public System.Windows.Controls.Image PageImage { get; set; } = null!;
        public Canvas AnnotCanvas { get; set; } = null!;
        public Canvas OverlayCanvas { get; set; } = null!;
        public RenderedPdfPage? Rendered { get; set; }
        public int RenderedPhysW { get; set; }
        public bool IsRendering { get; set; }
        public double DipWidth { get; set; }
        public double DipHeight { get; set; }
        public double TopY { get; set; }
    }

    private void ClearContinuousPdfSlots()
    {
        _pdfDocSessionId++;
        _pdfPageSlots.Clear();
        _pdfSelectSlot = null;
        _annotActiveSlot = null;
        ReaderPdfPagesStack?.Children.Clear();
    }

    private void ClearAllPdfOverlays()
    {
        foreach (var s in _pdfPageSlots)
            s.OverlayCanvas.Children.Clear();
    }

    private async System.Threading.Tasks.Task BuildContinuousPdfSlotsAsync(int startPageIndex)
    {
        ClearContinuousPdfSlots();
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;

        int session = _pdfDocSessionId;
        var aspects = await System.Threading.Tasks.Task.Run(() => _docReader.GetAllPageAspectRatios());
        if (session != _pdfDocSessionId) return;

        double dispW = _readerBaseFitWidth * _readerZoom;
        double curY = 0;

        for (int i = 0; i < aspects.Count; i++)
        {
            double ar = aspects[i];
            double dispH = dispW / Math.Max(0.25, ar);

            var shadow = new Border
            {
                Background = System.Windows.Media.Brushes.White,
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 14, ShadowDepth = 2, Opacity = 0.22, Color = Colors.Black
                }
            };

            var img = new System.Windows.Controls.Image
            {
                Width = dispW,
                Height = dispH,
                Stretch = Stretch.Fill,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);

            var annotCanvas = new Canvas { Width = dispW, Height = dispH, Background = System.Windows.Media.Brushes.Transparent, IsHitTestVisible = true };
            var overlayCanvas = new Canvas { Width = dispW, Height = dispH, IsHitTestVisible = false };

            var host = new Grid
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, i == aspects.Count - 1 ? 6 : PdfPageGap),
                Cursor = System.Windows.Input.Cursors.IBeam,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            host.Children.Add(shadow);
            host.Children.Add(img);
            host.Children.Add(annotCanvas);
            host.Children.Add(overlayCanvas);

            var slot = new PdfPageSlot
            {
                PageIndex = i,
                AspectRatio = ar,
                HostGrid = host,
                PageImage = img,
                AnnotCanvas = annotCanvas,
                OverlayCanvas = overlayCanvas,
                DipWidth = dispW,
                DipHeight = dispH,
                TopY = curY
            };
            curY += dispH + PdfPageGap;

            host.MouseLeftButtonDown += (s, ev) => PdfSlot_MouseDown(slot, ev);
            host.MouseMove += (s, ev) => PdfSlot_MouseMove(slot, ev);
            host.MouseLeftButtonUp += (s, ev) => PdfSlot_MouseUp(slot, ev);

            _pdfPageSlots.Add(slot);
            ReaderPdfPagesStack.Children.Add(host);
        }

        _readerPageIndex = Math.Clamp(startPageIndex, 0, Math.Max(0, _pdfPageSlots.Count - 1));
        ReaderPageText.Text = $"{_readerPageIndex + 1} / {_docReader.PageCount}";
        ReaderPdfScroll.UpdateLayout();
        ScrollToPdfPage(_readerPageIndex, immediate: true);
        await EnsureVisiblePdfPagesRenderedAsync(forceReRender: true);
    }

    private void UpdateSlotLayoutPositions()
    {
        double curY = 0;
        foreach (var s in _pdfPageSlots)
        {
            s.TopY = curY;
            curY += s.DipHeight + PdfPageGap;
        }
    }

    private void ScrollToPdfPage(int pageIndex, bool immediate = false)
    {
        if (_pdfPageSlots.Count == 0) return;
        pageIndex = Math.Clamp(pageIndex, 0, _pdfPageSlots.Count - 1);
        _readerPageIndex = pageIndex;
        ReaderPageText.Text = $"{pageIndex + 1} / {_docReader.PageCount}";
        UpdateCurrentRecentPage(pageIndex);

        _suppressScrollSync = true;
        ReaderPdfScroll.ScrollToVerticalOffset(Math.Max(0, _pdfPageSlots[pageIndex].TopY));
        _suppressScrollSync = false;
        if (!immediate)
            _ = EnsureVisiblePdfPagesRenderedAsync(forceReRender: false);
    }

    private async System.Threading.Tasks.Task ShowPdfPageAsync(int pageIndex, bool resetScroll = true)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        if (_pdfPageSlots.Count != _docReader.PageCount)
        {
            await BuildContinuousPdfSlotsAsync(pageIndex);
            return;
        }
        if (resetScroll)
            ScrollToPdfPage(pageIndex, immediate: true);
        await EnsureVisiblePdfPagesRenderedAsync(forceReRender: !resetScroll);
    }

    private void ReaderPdfScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_suppressScrollSync || _pdfPageSlots.Count == 0 || ReaderPdfScroll.Visibility != Visibility.Visible) return;

        // Track which page covers the upper-middle of the viewport -> live page number update as user scrolls!
        double probeY = ReaderPdfScroll.VerticalOffset + Math.Min(ReaderPdfScroll.ViewportHeight * 0.35, 220);
        int activePage = 0;
        for (int i = 0; i < _pdfPageSlots.Count; i++)
        {
            var s = _pdfPageSlots[i];
            if (probeY >= s.TopY - PdfPageGap * 0.5)
                activePage = i;
            else
                break;
        }
        if (activePage != _readerPageIndex)
        {
            _readerPageIndex = activePage;
            ReaderPageText.Text = $"{_readerPageIndex + 1} / {_docReader.PageCount}";
            UpdateCurrentRecentPage(_readerPageIndex);
            var txt = _docReader.GetPagePlainText(_readerPageIndex);
            if (!string.IsNullOrEmpty(txt)) ReaderTextViewer.Text = txt;
        }

        _ = EnsureVisiblePdfPagesRenderedAsync(forceReRender: false);
    }

    private async System.Threading.Tasks.Task EnsureVisiblePdfPagesRenderedAsync(bool forceReRender)
    {
        if (_pdfPageSlots.Count == 0 || !_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        int session = _pdfDocSessionId;

        double viewTop = ReaderPdfScroll.VerticalOffset;
        double viewBot = viewTop + Math.Max(400, ReaderPdfScroll.ViewportHeight);
        var dpi = VisualTreeHelper.GetDpi(this);
        double dispW = _readerBaseFitWidth * _readerZoom;
        int targetPhysW = (int)Math.Clamp(Math.Round(dispW * dpi.DpiScaleX), 320, 6400);

        // Determine visible page range + 1 buffer page above & below
        int firstVis = _pdfPageSlots.Count - 1;
        int lastVis = 0;
        for (int i = 0; i < _pdfPageSlots.Count; i++)
        {
            var s = _pdfPageSlots[i];
            double sBot = s.TopY + s.DipHeight;
            if (sBot >= viewTop - 200 && s.TopY <= viewBot + 200)
            {
                if (i < firstVis) firstVis = i;
                if (i > lastVis) lastVis = i;
            }
        }
        if (firstVis > lastVis)
        {
            firstVis = Math.Clamp(_readerPageIndex, 0, _pdfPageSlots.Count - 1);
            lastVis = firstVis;
        }
        int renderStart = Math.Max(0, firstVis - 1);
        int renderEnd = Math.Min(_pdfPageSlots.Count - 1, lastVis + 1);

        // Release bitmaps of far-away pages (>5 pages from viewport) to keep memory super lean!
        for (int i = 0; i < _pdfPageSlots.Count; i++)
        {
            if (i < renderStart - 4 || i > renderEnd + 4)
            {
                var far = _pdfPageSlots[i];
                if (far.PageImage.Source != null)
                {
                    far.PageImage.Source = null;
                    far.RenderedPhysW = 0;
                }
            }
        }

        // Render visible pages (current page first!) via Chromium PDFium 1:1 ClearType
        var renderOrder = Enumerable.Range(renderStart, renderEnd - renderStart + 1)
            .OrderBy(i => Math.Abs(i - _readerPageIndex))
            .ToList();

        foreach (int idx in renderOrder)
        {
            if (session != _pdfDocSessionId) return;
            var slot = _pdfPageSlots[idx];
            if (slot.IsRendering) continue;
            if (!forceReRender && slot.PageImage.Source != null && Math.Abs(slot.RenderedPhysW - targetPhysW) <= 2)
                continue;

            slot.IsRendering = true;
            try
            {
                var rendered = await _docReader.RenderPdfPageAsync(idx, targetPhysW, dpi.DpiScaleX, dpi.DpiScaleY);
                if (session != _pdfDocSessionId || rendered?.PageImage == null) return;

                slot.Rendered = rendered;
                slot.RenderedPhysW = targetPhysW;
                slot.AspectRatio = rendered.AspectRatio;

                double exactDipW = rendered.PageImage.PixelWidth / dpi.DpiScaleX;
                double exactDipH = rendered.PageImage.PixelHeight / dpi.DpiScaleY;
                slot.DipWidth = exactDipW;
                slot.DipHeight = exactDipH;

                RenderOptions.SetBitmapScalingMode(slot.PageImage, BitmapScalingMode.NearestNeighbor);
                slot.PageImage.Source = rendered.PageImage;
                slot.PageImage.Width = exactDipW;
                slot.PageImage.Height = exactDipH;
                slot.AnnotCanvas.Width = exactDipW;
                slot.AnnotCanvas.Height = exactDipH;
                slot.OverlayCanvas.Width = exactDipW;
                slot.OverlayCanvas.Height = exactDipH;

                UpdateSlotLayoutPositions();
                RenderSlotAnnotations(slot);
                DrawSlotSearchHighlights(slot);

                if (idx == _readerPageIndex)
                    ReaderTextViewer.Text = rendered.PlainText;
            }
            finally
            {
                slot.IsRendering = false;
            }
        }
    }

    /// <summary>
    /// Smoothly zooms ALL continuous PDF pages anchored directly at the mouse cursor (or viewport center for +/- buttons),
    /// keeping the exact word under the pointer rock-steady just like Zhiyun & Edge!
    /// </summary>
    private void ZoomPdfAroundPoint(double newZoom, System.Windows.Point? mouseInScrollViewport)
    {
        if (_pdfPageSlots.Count == 0) return;
        newZoom = Math.Clamp(newZoom, 0.4, 4.0);
        if (Math.Abs(newZoom - _readerZoom) < 0.001) return;

        System.Windows.Point anchorView = mouseInScrollViewport
            ?? new System.Windows.Point(ReaderPdfScroll.ViewportWidth * 0.5, ReaderPdfScroll.ViewportHeight * 0.5);

        // Identify exact page + normalized (normX, normY) directly under the anchor before zooming
        double contentX = ReaderPdfScroll.HorizontalOffset + anchorView.X;
        double contentY = ReaderPdfScroll.VerticalOffset + anchorView.Y - 6;

        int anchorSlotIdx = 0;
        for (int i = 0; i < _pdfPageSlots.Count; i++)
        {
            if (contentY >= _pdfPageSlots[i].TopY - PdfPageGap * 0.5)
                anchorSlotIdx = i;
            else
                break;
        }
        var anchorSlot = _pdfPageSlots[anchorSlotIdx];
        double oldW = Math.Max(1, anchorSlot.DipWidth);
        double oldH = Math.Max(1, anchorSlot.DipHeight);
        double oldHostLeft = Math.Max(0, (ReaderPdfScroll.ViewportWidth - 12 - oldW) * 0.5) + 6;
        double normX = Math.Clamp((contentX - oldHostLeft) / oldW, 0.0, 1.0);
        double normY = Math.Clamp((contentY - anchorSlot.TopY) / oldH, 0.0, 1.0);

        _readerZoom = newZoom;
        double newW = _readerBaseFitWidth * _readerZoom;
        double curY = 0;
        foreach (var s in _pdfPageSlots)
        {
            double newH = newW / Math.Max(0.25, s.AspectRatio);
            s.DipWidth = newW;
            s.DipHeight = newH;
            s.TopY = curY;
            curY += newH + PdfPageGap;

            RenderOptions.SetBitmapScalingMode(s.PageImage, BitmapScalingMode.HighQuality);
            s.PageImage.Width = newW;
            s.PageImage.Height = newH;
            s.AnnotCanvas.Width = newW;
            s.AnnotCanvas.Height = newH;
            s.OverlayCanvas.Width = newW;
            s.OverlayCanvas.Height = newH;
            s.OverlayCanvas.Children.Clear();
            if (s.PageImage.Source != null)
            {
                RenderSlotAnnotations(s);
                DrawSlotSearchHighlights(s);
            }
        }
        ReaderZoomText.Text = $"{(int)Math.Round(_readerZoom * 100)}%";

        _suppressScrollSync = true;
        ReaderPdfScroll.UpdateLayout();
        double newHostLeft = Math.Max(0, (ReaderPdfScroll.ViewportWidth - 12 - newW) * 0.5) + 6;
        double targetH = Math.Max(0, newHostLeft + normX * newW - anchorView.X);
        double targetV = Math.Max(0, 6 + anchorSlot.TopY + normY * anchorSlot.DipHeight - anchorView.Y);
        ReaderPdfScroll.ScrollToHorizontalOffset(targetH);
        ReaderPdfScroll.ScrollToVerticalOffset(targetV);
        _suppressScrollSync = false;

        if (_pdfZoomDebounce == null)
        {
            _pdfZoomDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _pdfZoomDebounce.Tick += async (_, _) =>
            {
                _pdfZoomDebounce.Stop();
                await EnsureVisiblePdfPagesRenderedAsync(forceReRender: true);
            };
        }
        _pdfZoomDebounce.Stop();
        _pdfZoomDebounce.Start();
    }

    private void ReaderPdfScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && _pdfPageSlots.Count > 0)
        {
            e.Handled = true;
            double factor = e.Delta > 0 ? 1.12 : (1.0 / 1.12);
            var mousePt = e.GetPosition(ReaderPdfScroll);
            ZoomPdfAroundPoint(_readerZoom * factor, mousePt);
        }
    }

    private async void BtnReaderFitWidth_Click(object sender, RoutedEventArgs e)
    {
        if (_docReader.Kind != ReaderDocKind.Pdf || _pdfPageSlots.Count == 0) return;
        ReaderPdfScroll.UpdateLayout();
        _readerBaseFitWidth = Math.Max(680, ReaderPdfScroll.ActualWidth - 36);
        _readerZoom = 1.0;
        ReaderZoomText.Text = "100%";

        double newW = _readerBaseFitWidth;
        double curY = 0;
        foreach (var s in _pdfPageSlots)
        {
            double newH = newW / Math.Max(0.25, s.AspectRatio);
            s.DipWidth = newW;
            s.DipHeight = newH;
            s.TopY = curY;
            curY += newH + PdfPageGap;
            s.PageImage.Width = newW;
            s.PageImage.Height = newH;
            s.AnnotCanvas.Width = newW;
            s.AnnotCanvas.Height = newH;
            s.OverlayCanvas.Width = newW;
            s.OverlayCanvas.Height = newH;
        }
        ReaderPdfScroll.UpdateLayout();
        ScrollToPdfPage(_readerPageIndex, immediate: true);
        await EnsureVisiblePdfPagesRenderedAsync(forceReRender: true);
    }

    private void SyncReaderBottomVisibility()
    {
        bool anyVisible = ReaderTermsCard.Visibility == Visibility.Visible || ReaderDictCard.Visibility == Visibility.Visible;
        bool wasVisible = ReaderBottomPanel.Visibility == Visibility.Visible;

        // CRITICAL: Never reset the user's manually dragged box heights when clicking another word!
        if (anyVisible == wasVisible) return;

        if (!anyVisible && ReaderBottomRow.Height.IsStar && ReaderBottomRow.Height.Value > 0.05)
        {
            double orig = ReaderOrigRow.Height.IsStar ? ReaderOrigRow.Height.Value : 0.9;
            double trans = ReaderTransRow.Height.IsStar ? ReaderTransRow.Height.Value : 1.15;
            double bot = ReaderBottomRow.Height.Value;
            double scale = 2.7 / Math.Max(0.01, orig + trans + bot);
            _settings.Current.ReaderBottomRowStar = Math.Round(bot * scale, 4);
            _settings.Save();
        }

        ReaderBottomPanel.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
        ReaderBottomSplitter.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
        ReaderBottomSplitterRow.Height = anyVisible ? new GridLength(9) : new GridLength(0);
        ReaderBottomRow.Height = anyVisible
            ? new GridLength(Math.Clamp(_settings.Current.ReaderBottomRowStar, 0.2, 4.0), GridUnitType.Star)
            : GridLength.Auto;
        ReaderBottomRow.MinHeight = anyVisible ? 70 : 0;
    }

    private void ApplyReaderViewMode()
    {
        if (!_docReader.IsLoaded || ReaderEmptyState.Visibility == Visibility.Visible) return;
        bool isPdf = _docReader.Kind == ReaderDocKind.Pdf;
        bool textMode = !isPdf || ReaderModeText.IsChecked == true;
        bool annotMode = isPdf && ReaderModeAnnotate.IsChecked == true;
        bool pagesMode = isPdf && ReaderModePages.IsChecked == true;
        bool readMode = isPdf && !textMode && !annotMode && !pagesMode;

        ReaderPdfControls.Visibility = readMode ? Visibility.Visible : Visibility.Collapsed;
        ReaderAnnotateBar.Visibility = annotMode ? Visibility.Visible : Visibility.Collapsed;
        ReaderPagesBar.Visibility = pagesMode ? Visibility.Visible : Visibility.Collapsed;

        ReaderPdfScroll.Visibility = (readMode || annotMode) ? Visibility.Visible : Visibility.Collapsed;
        ReaderPagesGridScroll.Visibility = pagesMode ? Visibility.Visible : Visibility.Collapsed;
        ReaderTextViewer.Visibility = textMode ? Visibility.Visible : Visibility.Collapsed;

        if (pagesMode)
            _ = RefreshPageThumbnailsAsync();
        else if (readMode || annotMode)
            RenderCurrentPageAnnotations();
        else if (textMode && isPdf)
            ReaderTextViewer.Text = _docReader.GetPagePlainText(_readerPageIndex);
    }

    private void ReaderViewMode_Changed(object sender, RoutedEventArgs e)
    {
        if (ReaderPdfScroll == null) return;
        ApplyReaderViewMode();
    }

    private void BtnReaderPrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_readerPageIndex > 0) ScrollToPdfPage(_readerPageIndex - 1);
    }

    private void BtnReaderNextPage_Click(object sender, RoutedEventArgs e)
    {
        if (_readerPageIndex + 1 < _docReader.PageCount) ScrollToPdfPage(_readerPageIndex + 1);
    }

    private void BtnReaderZoomIn_Click(object sender, RoutedEventArgs e)
    {
        ZoomPdfAroundPoint(_readerZoom + 0.15, null);
    }

    private void BtnReaderZoomOut_Click(object sender, RoutedEventArgs e)
    {
        ZoomPdfAroundPoint(_readerZoom - 0.15, null);
    }

    private async void BtnReaderTranslatePage_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded) return;
        var plain = _docReader.Kind == ReaderDocKind.Pdf
            ? _docReader.GetPagePlainText(_readerPageIndex)
            : _docReader.FullPlainText;
        if (string.IsNullOrWhiteSpace(plain)) return;
        var text = ChkReaderMergeLines.IsChecked == true
            ? DocumentReaderService.CleanAcademicLineBreaks(plain)
            : plain;
        await TranslateReaderSelectionAsync(text);
    }

    // PDF Smart Zhiyun-Style Per-Page Interaction (Column-Locked Flowing Selection + Continuous Hand-Pan!)
    private List<PdfWordBox> GetSlotWords(PdfPageSlot slot)
    {
        if (slot.Rendered?.Words != null && slot.Rendered.Words.Count > 0)
            return slot.Rendered.Words;
        return _docReader.GetPageWords(slot.PageIndex);
    }

    private bool IsOverSlotText(PdfPageSlot slot, System.Windows.Point overlayPt)
    {
        var words = GetSlotWords(slot);
        if (words.Count == 0) return false;
        double nx = Math.Clamp(overlayPt.X / Math.Max(1, slot.OverlayCanvas.Width), 0, 1);
        double ny = Math.Clamp(overlayPt.Y / Math.Max(1, slot.OverlayCanvas.Height), 0, 1);
        return DocumentReaderService.FindNearestWordIndex(words, nx, ny, requireDirectHit: true) >= 0;
    }

    private void BeginPdfPan(System.Windows.Point scrollPt)
    {
        _pdfPanning = true;
        _pdfDragging = false;
        _pdfPanStartPt = scrollPt;
        _pdfPanStartH = ReaderPdfScroll.HorizontalOffset;
        _pdfPanStartV = ReaderPdfScroll.VerticalOffset;
        ReaderPdfScroll.Cursor = System.Windows.Input.Cursors.SizeAll;
        ReaderPdfScroll.CaptureMouse();
    }

    private void EndPdfPan()
    {
        if (!_pdfPanning) return;
        _pdfPanning = false;
        if (ReaderPdfScroll.IsMouseCaptured) ReaderPdfScroll.ReleaseMouseCapture();
        ReaderPdfScroll.Cursor = System.Windows.Input.Cursors.Arrow;
    }

    private static bool IsInsideScrollBar(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is System.Windows.Controls.Primitives.ScrollBar ||
                d is System.Windows.Controls.Primitives.Thumb ||
                d is System.Windows.Controls.Primitives.RepeatButton)
                return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void ReaderPdfScroll_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideScrollBar(e.OriginalSource as DependencyObject)) return;
        if (_pdfPageSlots.Count == 0 || _pdfDragging || _pdfPanning) return;
        BeginPdfPan(e.GetPosition(ReaderPdfScroll));
        e.Handled = true;
    }

    private void ReaderPdfScroll_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && _pdfPageSlots.Count > 0)
        {
            BeginPdfPan(e.GetPosition(ReaderPdfScroll));
            e.Handled = true;
        }
    }

    private void ReaderPdfScroll_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_pdfPanning) return;
        var pt = e.GetPosition(ReaderPdfScroll);
        ReaderPdfScroll.ScrollToHorizontalOffset(_pdfPanStartH - (pt.X - _pdfPanStartPt.X));
        ReaderPdfScroll.ScrollToVerticalOffset(_pdfPanStartV - (pt.Y - _pdfPanStartPt.Y));
    }

    private void ReaderPdfScroll_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pdfPanning && (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Middle))
        {
            EndPdfPan();
            e.Handled = true;
        }
    }

    private async void PdfSlot_MouseDown(PdfPageSlot slot, MouseButtonEventArgs e)
    {
        _readerPageIndex = slot.PageIndex;
        ReaderPageText.Text = $"{slot.PageIndex + 1} / {_docReader.PageCount}";
        var pt = e.GetPosition(slot.OverlayCanvas);

        // In "注释" mode, route mouse down to active annotation tool (Space+Drag still pans!)
        if (HandleAnnotMouseDown(slot, pt))
        {
            e.Handled = true;
            return;
        }

        var words = GetSlotWords(slot);
        double w = Math.Max(1, slot.OverlayCanvas.Width);
        double h = Math.Max(1, slot.OverlayCanvas.Height);
        double nx = Math.Clamp(pt.X / w, 0, 1);
        double ny = Math.Clamp(pt.Y / h, 0, 1);
        int hitIdx = Keyboard.IsKeyDown(Key.Space)
            ? -1
            : DocumentReaderService.FindNearestWordIndex(words, nx, ny, requireDirectHit: true);

        // Blank area or Space held -> Zhiyun-style continuous hand-pan drag!
        if (hitIdx < 0)
        {
            BeginPdfPan(e.GetPosition(ReaderPdfScroll));
            e.Handled = true;
            return;
        }

        ClearAllPdfOverlays();

        // Double-click a word -> instant word highlight, translate & rich dictionary lookup!
        if (e.ClickCount == 2)
        {
            _pdfDragging = false;
            var wordObj = words[hitIdx];
            RenderSlotLinearHighlights(slot, new List<PdfWordBox> { wordObj });
            var cleanWord = Regex.Replace(wordObj.Text, @"^[^A-Za-z0-9]+|[^A-Za-z0-9\-']+$", "");
            if (!string.IsNullOrWhiteSpace(cleanWord))
            {
                _ = TranslateReaderSelectionAsync(cleanWord);
                await LookupReaderWordAsync(cleanWord);
            }
            e.Handled = true;
            return;
        }

        // Start Zhiyun-style column-locked flowing linear text selection!
        _pdfDragging = true;
        _pdfSelectSlot = slot;
        _pdfDragStart = pt;
        _pdfSelectStartWordIdx = hitIdx;
        _pdfSelectEndWordIdx = hitIdx;
        _pdfSelectStartBlockId = words[hitIdx].BlockId;
        RenderSlotLinearHighlights(slot, new List<PdfWordBox> { words[hitIdx] });
        slot.HostGrid.CaptureMouse();
        e.Handled = true;
    }

    private void PdfSlot_MouseMove(PdfPageSlot slot, System.Windows.Input.MouseEventArgs e)
    {
        if (_pdfPanning) return;

        var cur = e.GetPosition(slot.OverlayCanvas);
        if (HandleAnnotMouseMove(slot, cur)) return;

        if (!_pdfDragging || _pdfSelectSlot != slot)
        {
            slot.HostGrid.Cursor = (!Keyboard.IsKeyDown(Key.Space) && IsOverSlotText(slot, cur))
                ? System.Windows.Input.Cursors.IBeam
                : System.Windows.Input.Cursors.Hand;
            return;
        }

        if (_pdfSelectStartWordIdx < 0) return;
        var words = GetSlotWords(slot);
        double w = Math.Max(1, slot.OverlayCanvas.Width);
        double h = Math.Max(1, slot.OverlayCanvas.Height);
        double nx = Math.Clamp(cur.X / w, 0, 1);
        double ny = Math.Clamp(cur.Y / h, 0, 1);

        int endIdx = DocumentReaderService.FindNearestWordIndex(words, nx, ny, requireDirectHit: false, preferredBlockId: _pdfSelectStartBlockId);
        if (endIdx < 0 || endIdx == _pdfSelectEndWordIdx) return;

        _pdfSelectEndWordIdx = endIdx;
        var (_, matched) = DocumentReaderService.ExtractLinearSelection(words, _pdfSelectStartWordIdx, _pdfSelectEndWordIdx, mergeLineBreaks: false);
        RenderSlotLinearHighlights(slot, matched);
    }

    private async void PdfSlot_MouseUp(PdfPageSlot slot, MouseButtonEventArgs e)
    {
        if (_annotDrawing)
        {
            HandleAnnotMouseUp(slot, e.GetPosition(slot.OverlayCanvas));
            return;
        }
        if (!_pdfDragging || _pdfSelectSlot != slot) return;
        _pdfDragging = false;
        if (slot.HostGrid.IsMouseCaptured) slot.HostGrid.ReleaseMouseCapture();

        var cur = e.GetPosition(slot.OverlayCanvas);
        double moved = Math.Sqrt((cur.X - _pdfDragStart.X) * (cur.X - _pdfDragStart.X) + (cur.Y - _pdfDragStart.Y) * (cur.Y - _pdfDragStart.Y));
        if (moved < 3 && _pdfSelectStartWordIdx == _pdfSelectEndWordIdx)
        {
            slot.OverlayCanvas.Children.Clear();
            return;
        }

        if (_pdfSelectStartWordIdx < 0 || _pdfSelectEndWordIdx < 0) return;
        var words = GetSlotWords(slot);
        bool mergeLines = ChkReaderMergeLines.IsChecked == true;
        var (text, matched) = DocumentReaderService.ExtractLinearSelection(words, _pdfSelectStartWordIdx, _pdfSelectEndWordIdx, mergeLines);
        RenderSlotLinearHighlights(slot, matched);
        if (!string.IsNullOrWhiteSpace(text))
            await TranslateReaderSelectionAsync(text);
    }

    private static void RenderSlotLinearHighlights(PdfPageSlot slot, List<PdfWordBox> matched)
    {
        slot.OverlayCanvas.Children.Clear();
        if (matched.Count == 0) return;

        double w = slot.OverlayCanvas.Width;
        double h = slot.OverlayCanvas.Height;
        var stripBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(78, 22, 119, 255));
        var strips = DocumentReaderService.MergeWordsIntoLineRects(matched);

        foreach (var sr in strips)
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Fill = stripBrush,
                Width = Math.Max(3, sr.Width * w + 2),
                Height = Math.Max(3, sr.Height * h + 2),
                RadiusX = 2,
                RadiusY = 2
            };
            Canvas.SetLeft(r, Math.Max(0, sr.X * w - 1));
            Canvas.SetTop(r, Math.Max(0, sr.Y * h - 1));
            slot.OverlayCanvas.Children.Add(r);
        }
    }

    private async void ReaderTextViewer_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var sel = ReaderTextViewer.SelectedText?.Trim();
        if (string.IsNullOrWhiteSpace(sel)) return;
        if (ChkReaderMergeLines.IsChecked == true)
            sel = DocumentReaderService.CleanAcademicLineBreaks(sel);
        await TranslateReaderSelectionAsync(sel);
    }

    private async void ReaderLang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || string.IsNullOrWhiteSpace(_readerSelectedOrig)) return;
        await TranslateReaderSelectionAsync(_readerSelectedOrig);
    }

    private async System.Threading.Tasks.Task TranslateReaderSelectionAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        int seq = ++_readerTranslateSeq;
        _readerSelectedOrig = TranslateService.NormalizeAcademicText(text);

        RenderReaderInteractiveOriginal(_readerSelectedOrig);
        ReaderSpeedText.Text = "正在学术精译...";
        ReaderTranslatedBox.Text = "正在进行学术排版预处理与精准翻译...";

        var srcLang = (CmbReaderSrcLang.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        var tgtLang = (CmbReaderTgtLang.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "zh";
        var domain = (CmbReaderDomain.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "general";

        // Display matched domain terminology chips immediately!
        var matchedTerms = _glossary.MatchTerms(_readerSelectedOrig, domain);
        RenderReaderTermChips(matchedTerms);

        var res = await _translate.TranslateAcademicAsync(_readerSelectedOrig, srcLang, tgtLang, domain, _glossary);
        if (seq != _readerTranslateSeq) return;

        ReaderTranslatedBox.Text = res.TranslatedText;
        ReaderSpeedText.Text = $"⚡ {res.TranslateMs}ms · {res.EngineName}";
    }

    private void RenderReaderTermChips(List<AcademicTerm> terms)
    {
        ReaderTermsWrap.Children.Clear();
        if (terms.Count == 0)
        {
            ReaderTermsCard.Visibility = Visibility.Collapsed;
            SyncReaderBottomVisibility();
            return;
        }
        ReaderTermsCard.Visibility = Visibility.Visible;
        SyncReaderBottomVisibility();
        foreach (var term in terms.Take(10))
        {
            var tb = new TextBlock
            {
                Text = $"{term.Term} → {term.Translation}",
                FontSize = 11,
                FontWeight = FontWeights.Medium
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBlue");

            var chip = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 5, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"点击复制：{term.Term} = {term.Translation}",
                Child = tb
            };
            chip.SetResourceReference(Border.BackgroundProperty, "BgNavSelected");
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
            var copyVal = $"{term.Term}: {term.Translation}";
            chip.MouseLeftButtonUp += (_, _) =>
            {
                BitmapHelper.SafeSetClipboardText(copyVal);
                ReaderSpeedText.Text = $"已复制术语：{term.Term}";
            };
            ReaderTermsWrap.Children.Add(chip);
        }
    }

    private void BtnReaderImportGlossary_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入自定义学科专业术语库",
            Filter = "术语库文件 (*.csv;*.tsv;*.txt;*.json)|*.csv;*.tsv;*.txt;*.json|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        var domain = (CmbReaderDomain.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "general";
        var (added, msg) = _glossary.ImportGlossaryFile(dlg.FileName, domain);
        System.Windows.MessageBox.Show(msg, added > 0 ? "导入成功" : "导入提示", MessageBoxButton.OK, added > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        if (added > 0 && !string.IsNullOrWhiteSpace(_readerSelectedOrig))
            _ = TranslateReaderSelectionAsync(_readerSelectedOrig);
    }

    private void RenderReaderInteractiveOriginal(string text)
    {
        ReaderOriginalBlock.Inlines.Clear();
        ReaderOriginalBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        var tokens = Regex.Split(text, @"([A-Za-z][A-Za-z\-']{1,30})");
        foreach (var tok in tokens)
        {
            if (string.IsNullOrEmpty(tok)) continue;
            if (Regex.IsMatch(tok, @"^[A-Za-z][A-Za-z\-']{1,30}$"))
            {
                bool inLocal = _dict.HasWord(tok);
                var link = new Hyperlink(new Run(tok))
                {
                    TextDecorations = inLocal ? TextDecorations.Underline : null,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"点击查词：{tok}"
                };
                link.SetResourceReference(Hyperlink.ForegroundProperty, inLocal ? "TextLink" : "TextPrimary");
                var w = tok;
                link.Click += async (_, _) => await LookupReaderWordAsync(w);
                ReaderOriginalBlock.Inlines.Add(link);
            }
            else
            {
                ReaderOriginalBlock.Inlines.Add(new Run(tok));
            }
        }
    }

    private async System.Threading.Tasks.Task LookupReaderWordAsync(string word)
    {
        ReaderDictCard.Visibility = Visibility.Visible;
        SyncReaderBottomVisibility();
        ReaderDictWord.Text = word;
        ReaderDictBody.Text = "正在查询大词典...";
        var d = await _translate.LookupRichWordAsync(word);
        _readerActiveWord = d;

        ReaderDictWord.Text = d.Word;
        BtnReaderSpeakWord.Content = !string.IsNullOrWhiteSpace(d.UsPhonetic) ? $"🔊 {d.UsPhonetic}" : "🔊 发音";

        var sb = new System.Text.StringBuilder();
        if (d.Tags.Count > 0) sb.AppendLine($"[{string.Join(" · ", d.Tags.Take(4))}]");
        if (!string.IsNullOrWhiteSpace(d.FlatTranslation)) sb.AppendLine(d.FlatTranslation);
        if (!string.IsNullOrWhiteSpace(d.WordForms)) sb.AppendLine($"🔄 {d.WordForms}");
        if (d.Phrases.Count > 0)
        {
            sb.AppendLine("🔗 短语：" + string.Join("；", d.Phrases.Take(3).Select(p => $"{p.Phrase}({p.Translation})")));
        }
        ReaderDictBody.Text = sb.Length > 0 ? sb.ToString().Trim() : "未查到该词的详细释义。";
    }

    private void BtnReaderSpeakOrig_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_readerSelectedOrig))
            SpeechService.Speak(_readerSelectedOrig.Length > 200 ? _readerSelectedOrig[..200] : _readerSelectedOrig, uk: false);
    }

    private void BtnReaderCopyOrig_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_readerSelectedOrig))
            BitmapHelper.SafeSetClipboardText(_readerSelectedOrig);
    }

    private void BtnReaderCopyTrans_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ReaderTranslatedBox.Text))
            BitmapHelper.SafeSetClipboardText(ReaderTranslatedBox.Text);
    }

    private void BtnReaderSaveVocab_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_readerSelectedOrig) || string.IsNullOrWhiteSpace(ReaderTranslatedBox.Text)) return;
        _dict.AddOrUpdateVocab(_readerSelectedOrig, "", ReaderTranslatedBox.Text.Trim(), _docReader.FileName, "文献摘录");
        ReaderSpeedText.Text = "⭐ 已收藏到生词本";
    }

    private void BtnReaderSaveWord_Click(object sender, RoutedEventArgs e)
    {
        if (_readerActiveWord == null) return;
        var d = _readerActiveWord;
        var ph = !string.IsNullOrEmpty(d.UsPhonetic) ? d.UsPhonetic : d.UkPhonetic;
        var tag = d.Tags.Count > 0 ? string.Join("/", d.Tags.Take(3)) : "文献生词";
        var phSum = string.Join("；", d.Phrases.Take(2).Select(p => $"{p.Phrase}({p.Translation})"));
        _dict.AddOrUpdateVocab(d.Word, ph, d.FlatTranslation, _readerSelectedOrig, tag, phSum);
        ReaderSpeedText.Text = $"⭐ 已收藏「{d.Word}」";
    }

    private void BtnReaderSpeakWord_Click(object sender, RoutedEventArgs e)
    {
        if (_readerActiveWord != null) SpeechService.Speak(_readerActiveWord.Word, uk: false);
    }

    private void BtnReaderCloseDict_Click(object sender, RoutedEventArgs e)
    {
        ReaderDictCard.Visibility = Visibility.Collapsed;
        SyncReaderBottomVisibility();
    }
}
