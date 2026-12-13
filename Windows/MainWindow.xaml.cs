using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

public class GalleryCardView
{
    public GalleryItem Source { get; }
    public BitmapImage? Thumbnail { get; }
    public string TimeAndSize => $"{Source.CreatedAt:MM-dd HH:mm} · {Source.Width}×{Source.Height}";
    public string Summary => !string.IsNullOrWhiteSpace(Source.TranslationPreview)
        ? Source.TranslationPreview
        : (!string.IsNullOrWhiteSpace(Source.OcrPreview) ? Source.OcrPreview : Source.FileName);

    public GalleryCardView(GalleryItem source)
    {
        Source = source;
        try
        {
            if (File.Exists(source.FilePath))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 360;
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

    public void SwitchToPage(string page)
    {
        AbortRecordingIfActive();
        if (page == "vocab") NavVocab.IsChecked = true;
        else if (page == "gallery") NavGallery.IsChecked = true;
        else if (page == "hotkeys") NavHotkeys.IsChecked = true;
        else if (page == "settings") NavSettings.IsChecked = true;
        else NavLookup.IsChecked = true;

        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageLookup == null) return;
        AbortRecordingIfActive();
        PageLookup.Visibility = NavLookup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageGallery.Visibility = NavGallery.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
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

    private void InputQueryBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift)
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
        var cards = _gallery.Items.Select(x => new GalleryCardView(x)).ToList();
        GalleryItemsControl.ItemsSource = cards;
        GallerySubtitle.Text = $"共 {cards.Count} 张历史截图 · 保存目录：{_settings.Current.GalleryPath}";
        RefreshSidebarStats();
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

    private void BtnWinMin_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        WindowState = WindowState.Minimized;
    }

    private void BtnWinMax_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnWinClose_Click(object sender, RoutedEventArgs e)
    {
        AbortRecordingIfActive();
        Hide();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        AbortRecordingIfActive();
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _recorderHook.Dispose();
        }
    }
}
