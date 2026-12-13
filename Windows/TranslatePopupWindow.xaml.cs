using System;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using SnapTrans.Helpers;
using SnapTrans.Models;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class TranslatePopupWindow : Window
{
    private readonly TranslateService _translateService;
    private readonly OcrService _ocrService;
    private readonly DictionaryService _dictService;
    private readonly SettingsService _settingsService;
    private readonly Action _openMainAction;
    private readonly Action<Bitmap>? _onPin;
    private readonly Action<Bitmap>? _onAnnotate;

    private Bitmap? _capturedBitmap;
    private TranslationResult? _currentResult;
    private RichWordDetail? _activeWordDetail;
    private bool _isKeptOnDesktop;
    private bool _suppressAutoHide;
    private bool _isClosing;
    private bool _isEditing;
    private bool _suppressLangEvent;
    private int _lookupSeq;

    public bool IsKeptOnDesktop => _isKeptOnDesktop;

    public void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        try { Close(); } catch { }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _isClosing = true;
        base.OnClosing(e);
    }

    public TranslatePopupWindow(
        TranslateService translateService,
        OcrService ocrService,
        DictionaryService dictService,
        SettingsService settingsService,
        Action openMainAction,
        Action<Bitmap>? onPin = null,
        Action<Bitmap>? onAnnotate = null)
    {
        InitializeComponent();
        _translateService = translateService;
        _ocrService = ocrService;
        _dictService = dictService;
        _settingsService = settingsService;
        _openMainAction = openMainAction;
        _onPin = onPin;
        _onAnnotate = onAnnotate;

        InitLanguageSelectors();
        InitAppearanceFromSettings();
        SetKeepState(_settingsService.Current.KeepPopupOpenOnBlur);
    }

    private void InitAppearanceFromSettings()
    {
        double savedW = _settingsService.Current.PopupWidth;
        if (savedW >= MinWidth && savedW <= 1300)
            Width = savedW;

        double savedH = _settingsService.Current.PopupHeight;
        if (savedH >= MinHeight && savedH <= 960)
        {
            SizeToContent = SizeToContent.Manual;
            Height = savedH;
            EnableFlexibleRows();
        }

        double bgOp = Math.Clamp(_settingsService.Current.PopupOpacity, 0.0, 1.0);
        BgOpacitySlider.Value = bgOp;
        BgOpacityPctText.Text = $"{(int)Math.Round(bgOp * 100)}%";
        ApplyBackgroundOpacity(bgOp);

        double txtOp = Math.Clamp(_settingsService.Current.PopupTextOpacity, 0.0, 1.0);
        TextOpacitySlider.Value = txtOp;
        TextOpacityPctText.Text = $"{(int)Math.Round(txtOp * 100)}%";
        ApplyTextOpacity(txtOp);
        ApplyPopupCustomTextColor();
    }

    private System.Windows.Media.Brush? GetCustomPopupTextBrush()
    {
        if (ThemeService.TryParseColor(_settingsService.Current.PopupTextColor, out var c))
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        return null;
    }

    private void ApplyPopupCustomTextColor()
    {
        var customBrush = GetCustomPopupTextBrush();
        if (customBrush != null)
        {
            InteractiveOriginalBlock.Foreground = customBrush;
            OriginalTextBox.Foreground = customBrush;
            TranslatedTextBox.Foreground = customBrush;
            DictCardWord.Foreground = customBrush;
        }
        else
        {
            InteractiveOriginalBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            OriginalTextBox.SetResourceReference(System.Windows.Controls.TextBox.ForegroundProperty, "TextPrimary");
            TranslatedTextBox.SetResourceReference(System.Windows.Controls.TextBox.ForegroundProperty, "TextPrimary");
            DictCardWord.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        }
    }

    private static SolidColorBrush MakeAlphaBrush(System.Windows.Media.Color baseColor, double opacity, byte minAlpha = 0)
    {
        byte a = (byte)Math.Clamp(Math.Round(255 * opacity), minAlpha, 255);
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, baseColor.R, baseColor.G, baseColor.B));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush WithAlpha(string resourceKey, double opacity, System.Windows.Media.Color fallback, byte minAlpha = 0)
    {
        var baseColor = ThemeService.GetResourceColor(resourceKey, fallback);
        return MakeAlphaBrush(baseColor, opacity, minAlpha);
    }

    private void ApplyBackgroundOpacity(double bgOp)
    {
        bgOp = Math.Clamp(bgOp, 0.0, 1.0);
        bool hasCustomBg = ThemeService.TryParseColor(_settingsService.Current.PopupBgColor, out var customBg);

        if (hasCustomBg)
        {
            // Keep RootBorder at minAlpha=1 (visually 0% invisible!) so user can ALWAYS drag from any blank area even at 0% opacity!
            RootBorder.Background = MakeAlphaBrush(customBg, bgOp, minAlpha: 1);
            LangBarBorder.Background = MakeAlphaBrush(customBg, bgOp * 0.92);
            OrigCardBorder.Background = MakeAlphaBrush(customBg, bgOp * 0.92);
            TransCardBorder.Background = MakeAlphaBrush(customBg, bgOp * 0.94);
            RichDictCard.Background = MakeAlphaBrush(customBg, bgOp * 0.95);
        }
        else
        {
            RootBorder.Background = WithAlpha("BgDeep", bgOp, System.Windows.Media.Color.FromRgb(24, 24, 30), minAlpha: 1);
            LangBarBorder.Background = WithAlpha("BgToolbar", bgOp * 0.92, System.Windows.Media.Color.FromRgb(28, 28, 36));
            OrigCardBorder.Background = WithAlpha("BgCard", bgOp * 0.92, System.Windows.Media.Color.FromRgb(32, 32, 40));
            TransCardBorder.Background = WithAlpha("BgCard", bgOp * 0.94, System.Windows.Media.Color.FromRgb(28, 28, 36));
            RichDictCard.Background = WithAlpha("BgCard", bgOp * 0.95, System.Windows.Media.Color.FromRgb(32, 32, 42));
        }

        // Borders & shadow smoothly fade all the way to 0% when background opacity reaches 0%
        RootBorder.BorderBrush = WithAlpha("BorderStrong", bgOp, System.Windows.Media.Color.FromRgb(80, 80, 96));
        LangBarBorder.BorderBrush = WithAlpha("BorderSubtle", bgOp, System.Windows.Media.Color.FromRgb(80, 80, 96));
        OrigCardBorder.BorderBrush = WithAlpha("BorderSubtle", bgOp, System.Windows.Media.Color.FromRgb(80, 80, 96));
        TransCardBorder.BorderBrush = WithAlpha("BorderSubtle", bgOp, System.Windows.Media.Color.FromRgb(80, 80, 96));
        RichDictCard.BorderBrush = WithAlpha("BorderStrong", bgOp, System.Windows.Media.Color.FromRgb(80, 80, 96));
        RootShadow.Opacity = (ThemeService.EffectiveIsLight ? 0.28 : 0.62) * bgOp;
    }

    private void ApplyTextOpacity(double textOp)
    {
        textOp = Math.Clamp(textOp, 0.0, 1.0);
        OrigTextHost.Opacity = textOp;
        TransTextHost.Opacity = textOp;
        DictCardScroll.Opacity = textOp;
    }

    private void EnableFlexibleRows()
    {
        if (!OrigRow.Height.IsStar)
            OrigRow.Height = new GridLength(Math.Max(80, OrigCardBorder.ActualHeight > 10 ? OrigCardBorder.ActualHeight : 110), GridUnitType.Star);
        if (!TransRow.Height.IsStar)
            TransRow.Height = new GridLength(Math.Max(90, TransCardBorder.ActualHeight > 10 ? TransCardBorder.ActualHeight : 135), GridUnitType.Star);
        ClickableWordsScroll.MaxHeight = double.PositiveInfinity;
        TranslatedTextBox.MaxHeight = double.PositiveInfinity;
        DictCardScroll.MaxHeight = double.PositiveInfinity;
    }

    private void EnsureManualFlexibleLayout()
    {
        if (SizeToContent != SizeToContent.Manual)
        {
            double curH = ActualHeight;
            SizeToContent = SizeToContent.Manual;
            Height = Math.Max(MinHeight, curH);
        }
        EnableFlexibleRows();
        if (RichDictCard.Visibility == Visibility.Visible && !DictRow.Height.IsStar)
            DictRow.Height = new GridLength(Math.Max(120, RichDictCard.ActualHeight > 10 ? RichDictCard.ActualHeight : 180), GridUnitType.Star);
    }

    private void SyncDictRowVisibility()
    {
        bool vis = RichDictCard.Visibility == Visibility.Visible;
        TransDictSplitter.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
        DictSplitterRow.Height = vis ? new GridLength(10) : new GridLength(0);
        if (!vis)
        {
            DictRow.Height = GridLength.Auto;
            DictRow.MinHeight = 0;
        }
        else if (SizeToContent == SizeToContent.Manual)
        {
            DictRow.MinHeight = 95;
            if (!DictRow.Height.IsStar)
                DictRow.Height = new GridLength(1.1, GridUnitType.Star);
            if (Height < 500)
                Height = Math.Min(720, Height + 200);
        }
        else
        {
            DictRow.MinHeight = 0;
            DictRow.Height = GridLength.Auto;
        }
    }

    private void InnerSplitter_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        EnsureManualFlexibleLayout();
    }

    private void BgOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        double op = Math.Clamp(e.NewValue, 0.0, 1.0);
        ApplyBackgroundOpacity(op);
        BgOpacityPctText.Text = $"{(int)Math.Round(op * 100)}%";
        _settingsService.Current.PopupOpacity = Math.Round(op, 2);
        _settingsService.Save();
    }

    private void TextOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        double op = Math.Clamp(e.NewValue, 0.0, 1.0);
        ApplyTextOpacity(op);
        TextOpacityPctText.Text = $"{(int)Math.Round(op * 100)}%";
        _settingsService.Current.PopupTextOpacity = Math.Round(op, 2);
        _settingsService.Save();
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            TextOpacitySlider.Value = Math.Clamp(TextOpacitySlider.Value + (e.Delta > 0 ? 0.05 : -0.05), 0.0, 1.0);
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            BgOpacitySlider.Value = Math.Clamp(BgOpacitySlider.Value + (e.Delta > 0 ? 0.05 : -0.05), 0.0, 1.0);
        }
    }

    private void ResizeThumb_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.Thumb thumb || thumb.Tag is not string dir) return;

        EnsureManualFlexibleLayout();

        if (dir.Contains('E'))
        {
            Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, 1300);
        }
        if (dir.Contains('W'))
        {
            double newW = Math.Clamp(Width - e.HorizontalChange, MinWidth, 1300);
            double diff = Width - newW;
            Width = newW;
            Left += diff;
        }
        if (dir.Contains('S'))
        {
            Height = Math.Clamp(Height + e.VerticalChange, MinHeight, 960);
        }
        if (dir.Contains('N'))
        {
            double newH = Math.Clamp(Height - e.VerticalChange, MinHeight, 960);
            double diff = Height - newH;
            Height = newH;
            Top += diff;
        }
    }

    private void ResizeThumb_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _settingsService.Current.PopupWidth = Math.Round(Width);
        if (SizeToContent == SizeToContent.Manual)
            _settingsService.Current.PopupHeight = Math.Round(Height);
        _settingsService.Save();
    }

    private void InitLanguageSelectors()
    {
        _suppressLangEvent = true;
        SelectComboByTag(CmbPopupSrcLang, _settingsService.Current.SourceLanguage);
        SelectComboByTag(CmbPopupTgtLang, _settingsService.Current.TargetLanguage);
        _suppressLangEvent = false;
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    public string SelectedSourceLang => (CmbPopupSrcLang.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
    public string SelectedTargetLang => (CmbPopupTgtLang.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "zh";

    private void LangCombo_DropDownOpened(object? sender, EventArgs e) => _suppressAutoHide = true;
    private void LangCombo_DropDownClosed(object? sender, EventArgs e) => _suppressAutoHide = false;

    private async void LangCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLangEvent || _isClosing || !IsLoaded) return;
        _settingsService.Current.SourceLanguage = SelectedSourceLang;
        _settingsService.Current.TargetLanguage = SelectedTargetLang;
        _settingsService.Save();

        // If source language changed and we have the original screenshot, re-run OCR with that language!
        if (ReferenceEquals(sender, CmbPopupSrcLang) && _capturedBitmap != null)
        {
            SpeedBadge.Text = "正在按所选语言重新识别并翻译...";
            var ocrOut = await _ocrService.RecognizeAsync(_capturedBitmap, SelectedSourceLang);
            if (_isClosing) return;
            SetOriginalTextPreview(ocrOut.Text);
            var res = await _translateService.TranslateAsync(ocrOut.Text, ocrOut.ElapsedMs, SelectedSourceLang, SelectedTargetLang);
            if (!_isClosing) ShowResult(res);
            return;
        }

        var text = OriginalTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(text))
        {
            SpeedBadge.Text = "正在切换语言重译...";
            var res = await _translateService.TranslateAsync(text, 0, SelectedSourceLang, SelectedTargetLang);
            if (!_isClosing) ShowResult(res);
        }
    }

    private async void BtnSwapLang_Click(object sender, RoutedEventArgs e)
    {
        var curSrc = SelectedSourceLang;
        var curTgt = SelectedTargetLang;
        var newSrc = curTgt;
        var newTgt = curSrc == "auto" ? (curTgt == "zh" ? "en" : "zh") : curSrc;

        _suppressLangEvent = true;
        SelectComboByTag(CmbPopupSrcLang, newSrc);
        SelectComboByTag(CmbPopupTgtLang, newTgt);
        _suppressLangEvent = false;

        _settingsService.Current.SourceLanguage = newSrc;
        _settingsService.Current.TargetLanguage = newTgt;
        _settingsService.Save();

        if (_capturedBitmap != null)
        {
            SpeedBadge.Text = "正在按互换后的语言重新识别并翻译...";
            var ocrOut = await _ocrService.RecognizeAsync(_capturedBitmap, newSrc);
            if (_isClosing) return;
            SetOriginalTextPreview(ocrOut.Text);
            var res = await _translateService.TranslateAsync(ocrOut.Text, ocrOut.ElapsedMs, newSrc, newTgt);
            if (!_isClosing) ShowResult(res);
            return;
        }

        var text = OriginalTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(text))
        {
            SpeedBadge.Text = "正在切换语言重译...";
            var res = await _translateService.TranslateAsync(text, 0, newSrc, newTgt);
            if (!_isClosing) ShowResult(res);
        }
    }

    private void SetKeepState(bool keep)
    {
        _isKeptOnDesktop = keep;
        if (keep)
        {
            BtnKeepOnDesktop.Content = "📌 已保留";
            BtnKeepOnDesktop.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(48, 209, 88)); // Apple Green
            BtnKeepOnDesktop.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42));
        }
        else
        {
            BtnKeepOnDesktop.Content = "📌 保留";
            BtnKeepOnDesktop.SetResourceReference(System.Windows.Controls.Button.BackgroundProperty, "BgSecondaryBtn");
            BtnKeepOnDesktop.SetResourceReference(System.Windows.Controls.Button.ForegroundProperty, "TextPrimary");
        }
    }

    private void EnsureWithinScreen()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            try
            {
                var workArea = SystemParameters.WorkArea;
                if (Top + ActualHeight > workArea.Bottom - 8)
                    Top = Math.Max(workArea.Top + 8, workArea.Bottom - ActualHeight - 8);
                if (Left + ActualWidth > workArea.Right - 8)
                    Left = Math.Max(workArea.Left + 8, workArea.Right - ActualWidth - 8);
            }
            catch { }
        }));
    }

    public void PositionNear(Rect anchorDipRect)
    {
        var workArea = SystemParameters.WorkArea;
        double left = anchorDipRect.Left;
        double top = anchorDipRect.Bottom + 10;

        if (left + Width > workArea.Right - 10)
            left = Math.Max(workArea.Left + 10, workArea.Right - Width - 10);
        if (left < workArea.Left + 10)
            left = workArea.Left + 10;

        if (top + 320 > workArea.Bottom)
            top = Math.Max(workArea.Top + 10, anchorDipRect.Top - 320);

        Left = left;
        Top = top;
    }

    public void SetLoading(string statusText, Bitmap? capturedBitmap = null)
    {
        _capturedBitmap?.Dispose();
        _capturedBitmap = capturedBitmap != null ? (Bitmap)capturedBitmap.Clone() : null;

        var imgVis = _capturedBitmap != null ? Visibility.Visible : Visibility.Collapsed;
        BtnPinImg.Visibility = imgVis;
        BtnAnnotateImg.Visibility = imgVis;
        BtnCopyImg.Visibility = imgVis;
        BtnSaveImg.Visibility = imgVis;

        SetEditMode(false);
        SpeedBadge.Text = statusText;
        OriginalTextBox.Text = "";
        InteractiveOriginalBlock.Inlines.Clear();
        TranslatedTextBox.Text = "正在极速识别与翻译...";
        RichDictCard.Visibility = Visibility.Collapsed;
        ToastText.Visibility = Visibility.Collapsed;
        _activeWordDetail = null;
    }

    public void SetOriginalTextPreview(string ocrText)
    {
        OriginalTextBox.Text = ocrText;
        RenderInteractiveOriginalText(ocrText);
    }

    public void ShowResult(TranslationResult result)
    {
        _currentResult = result;
        OriginalTextBox.Text = result.OriginalText;
        TranslatedTextBox.Text = result.TranslatedText;
        RenderInteractiveOriginalText(result.OriginalText);

        var totalMs = result.OcrMs + result.TranslateMs;
        SpeedBadge.Text = result.OcrMs > 0
            ? $"OCR {result.OcrMs}ms · 翻译 {result.TranslateMs}ms（共 {totalMs}ms · {result.EngineName}）"
            : $"翻译 {result.TranslateMs}ms · {result.EngineName}";

        ToastText.Visibility = Visibility.Collapsed;

        // If the entire selection is a single word, automatically open the full rich dictionary card!
        if (result.SingleWordDetail != null)
        {
            RenderRichWordCard(result.SingleWordDetail);
        }
        else
        {
            RichDictCard.Visibility = Visibility.Collapsed;
        }

        if (_settingsService.Current.AutoSaveLookedUpWords &&
            !string.IsNullOrWhiteSpace(result.OriginalText) &&
            !result.OriginalText.Contains(' ') &&
            result.OriginalText.Length <= 30)
        {
            var phraseSum = result.SingleWordDetail != null
                ? string.Join("；", result.SingleWordDetail.Phrases.Take(2).Select(p => $"{p.Phrase}({p.Translation})"))
                : "";
            _dictService.AddOrUpdateVocab(result.OriginalText, result.Phonetic, result.TranslatedText, "", result.WordTag, phraseSum);
            ShowToast($"已自动收入生词本：{result.OriginalText}");
        }
    }

    /// <summary>
    /// Renders the original captured sentence where EVERY English word is clickable!
    /// Words found in the user's imported dictionaries (CET-4/CET-6/KaoYan/ECDICT) are subtly highlighted.
    /// </summary>
    private void RenderInteractiveOriginalText(string text)
    {
        InteractiveOriginalBlock.Inlines.Clear();
        if (string.IsNullOrEmpty(text)) return;

        var tokens = Regex.Split(text, @"([A-Za-z][A-Za-z\-']{1,30})");
        foreach (var tok in tokens)
        {
            if (string.IsNullOrEmpty(tok)) continue;

            if (Regex.IsMatch(tok, @"^[A-Za-z][A-Za-z\-']{1,30}$"))
            {
                bool inLocalDict = _dictService.HasWord(tok);
                var run = new Run(tok);

                var link = new Hyperlink(run)
                {
                    TextDecorations = inLocalDict ? TextDecorations.Underline : null,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = inLocalDict ? $"📖 命中本地词典 · 点击查看「{tok}」详尽释义与短语" : $"点击查词：{tok}"
                };
                var customTextBrush = GetCustomPopupTextBrush();
                if (customTextBrush != null && !inLocalDict)
                    link.Foreground = customTextBrush;
                else
                    link.SetResourceReference(Hyperlink.ForegroundProperty, inLocalDict ? "TextLink" : "TextPrimary");

                var capturedWord = tok;
                link.MouseEnter += (_, _) =>
                {
                    link.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 56, 189, 248));
                    link.Foreground = System.Windows.Media.Brushes.White;
                };
                link.MouseLeave += (_, _) =>
                {
                    link.Background = System.Windows.Media.Brushes.Transparent;
                    if (customTextBrush != null && !inLocalDict)
                        link.Foreground = customTextBrush;
                    else
                        link.SetResourceReference(Hyperlink.ForegroundProperty, inLocalDict ? "TextLink" : "TextPrimary");
                };
                link.Click += async (_, _) => await LookupAndShowWordAsync(capturedWord);

                InteractiveOriginalBlock.Inlines.Add(link);
            }
            else
            {
                InteractiveOriginalBlock.Inlines.Add(new Run(tok));
            }
        }
    }

    private async Task LookupAndShowWordAsync(string word)
    {
        int seq = ++_lookupSeq;
        RichDictCard.Visibility = Visibility.Visible;
        SyncDictRowVisibility();
        DictCardWord.Text = word;
        BtnSpeakUs.Visibility = Visibility.Collapsed;
        BtnSpeakUk.Visibility = Visibility.Collapsed;
        DictCardLoading.Visibility = Visibility.Visible;
        DictCardTagsWrap.Children.Clear();
        DictCardBodyPanel.Children.Clear();

        // Instant local preview if in local dictionary
        var instantLocal = _dictService.LookupRich(word);
        if (instantLocal != null)
        {
            RenderRichWordCard(instantLocal, stillEnriching: true);
        }

        // Full enriched lookup (local multi-dict + online phrases/examples/forms)
        var fullDetail = await _translateService.LookupRichWordAsync(word);
        if (seq != _lookupSeq) return; // superseded by newer click

        RenderRichWordCard(fullDetail, stillEnriching: false);
    }

    private void RenderRichWordCard(RichWordDetail detail, bool stillEnriching = false)
    {
        _activeWordDetail = detail;
        RichDictCard.Visibility = Visibility.Visible;
        SyncDictRowVisibility();
        DictCardWord.Text = detail.Word;
        DictCardLoading.Visibility = stillEnriching ? Visibility.Visible : Visibility.Collapsed;

        // Pronunciation buttons
        if (!string.IsNullOrWhiteSpace(detail.UsPhonetic))
        {
            BtnSpeakUs.Content = $"🔊 美 {detail.UsPhonetic}";
            BtnSpeakUs.Visibility = Visibility.Visible;
        }
        else
        {
            BtnSpeakUs.Content = "🔊 发音";
            BtnSpeakUs.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(detail.UkPhonetic) && detail.UkPhonetic != detail.UsPhonetic)
        {
            BtnSpeakUk.Content = $"🔊 英 {detail.UkPhonetic}";
            BtnSpeakUk.Visibility = Visibility.Visible;
        }
        else
        {
            BtnSpeakUk.Visibility = Visibility.Collapsed;
        }

        // Tags & Source Dictionaries
        DictCardTagsWrap.Children.Clear();
        foreach (var tag in detail.Tags.Take(6))
        {
            DictCardTagsWrap.Children.Add(CreateBadge(tag, "#312E81", "#E0E7FF"));
        }
        foreach (var src in detail.SourceDicts.Take(3))
        {
            DictCardTagsWrap.Children.Add(CreateBadge($"📚 {src}", "#1E3A5F", "#7DD3FC"));
        }

        // Rich body sections
        DictCardBodyPanel.Children.Clear();

        // 1. Meanings (by POS)
        if (detail.Meanings.Count > 0)
        {
            foreach (var m in detail.Meanings.Take(8))
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                if (!string.IsNullOrWhiteSpace(m.Pos))
                {
                    var posBadge = CreateBadge(m.Pos, "#064E3B", "#6EE7B7");
                    posBadge.Margin = new Thickness(0, 1, 7, 0);
                    posBadge.VerticalAlignment = VerticalAlignment.Top;
                    DockPanel.SetDock(posBadge, Dock.Left);
                    row.Children.Add(posBadge);
                }
                var meaningTb = new TextBlock
                {
                    Text = m.Meaning,
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap
                };
                meaningTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                row.Children.Add(meaningTb);
                DictCardBodyPanel.Children.Add(row);
            }
        }
        else if (!stillEnriching)
        {
            DictCardBodyPanel.Children.Add(new TextBlock
            {
                Text = "未查到该词的详细释义。",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 13
            });
        }

        // 2. Word Forms & Synonyms
        if (!string.IsNullOrWhiteSpace(detail.WordForms))
        {
            AddSectionHeader("🔄 词形变换 / 派生");
            var wf = new TextBlock
            {
                Text = detail.WordForms,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            wf.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            DictCardBodyPanel.Children.Add(wf);
        }

        if (!string.IsNullOrWhiteSpace(detail.Synonyms))
        {
            AddSectionHeader("≈ 同近义词");
            var syn = new TextBlock
            {
                Text = detail.Synonyms,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            syn.SetResourceReference(TextBlock.ForegroundProperty, "TextLink");
            DictCardBodyPanel.Children.Add(syn);
        }

        // 3. Common Phrases (常用短语 / 固定搭配)
        if (detail.Phrases.Count > 0)
        {
            AddSectionHeader("🔗 常用短语 / 搭配");
            foreach (var p in detail.Phrases.Take(6))
            {
                var pBorder = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "点击复制该短语"
                };
                pBorder.SetResourceReference(Border.BackgroundProperty, "BgInput");
                var sp = new WrapPanel();
                var pTerm = new TextBlock
                {
                    Text = p.Phrase,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12.5,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                pTerm.SetResourceReference(TextBlock.ForegroundProperty, "TextLink");
                var pTrans = new TextBlock
                {
                    Text = p.Translation,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap
                };
                pTrans.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                sp.Children.Add(pTerm);
                sp.Children.Add(pTrans);
                pBorder.Child = sp;
                var phraseText = $"{p.Phrase} — {p.Translation}";
                pBorder.MouseLeftButtonUp += (_, _) =>
                {
                    BitmapHelper.SafeSetClipboardText(phraseText);
                    ShowToast($"已复制短语：{p.Phrase}");
                };
                DictCardBodyPanel.Children.Add(pBorder);
            }
        }

        // 4. Bilingual Example Sentences (双语例句)
        if (detail.Sentences.Count > 0)
        {
            AddSectionHeader("💬 双语例句");
            foreach (var s in detail.Sentences.Take(3))
            {
                var sBorder = new Border
                {
                    BorderThickness = new Thickness(2.5, 0, 0, 0),
                    Padding = new Thickness(8, 2, 0, 2),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                sBorder.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
                var sp = new StackPanel();
                var enTb = new TextBlock
                {
                    Text = s.English,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap
                };
                enTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                sp.Children.Add(enTb);
                if (!string.IsNullOrWhiteSpace(s.Chinese))
                {
                    var zhTb = new TextBlock
                    {
                        Text = s.Chinese,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    zhTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    sp.Children.Add(zhTb);
                }
                sBorder.Child = sp;
                DictCardBodyPanel.Children.Add(sBorder);
            }
        }
        // Render completed: ensure expanded dict card stays fully inside screen bounds
        EnsureWithinScreen();
    }

    private void AddSectionHeader(string title)
    {
        DictCardBodyPanel.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 6, 0, 4)
        });
    }

    private static Border CreateBadge(string text, string bgHex, string fgHex)
    {
        return new Border
        {
            Background = (System.Windows.Media.Brush)new BrushConverter().ConvertFromString(bgHex)!,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 5, 4),
            Child = new TextBlock
            {
                Text = text,
                Foreground = (System.Windows.Media.Brush)new BrushConverter().ConvertFromString(fgHex)!,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold
            }
        };
    }

    private void SetEditMode(bool editing)
    {
        _isEditing = editing;
        ClickableWordsScroll.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditOriginalPanel.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        BtnToggleEdit.Content = editing ? "📖 点词模式" : "✏️ 编辑";
    }

    private void BtnToggleEdit_Click(object sender, RoutedEventArgs e)
    {
        SetEditMode(!_isEditing);
        if (_isEditing) OriginalTextBox.Focus();
    }

    private void BtnSpeakOrig_Click(object sender, RoutedEventArgs e)
    {
        var text = OriginalTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(text))
            SpeechService.Speak(text.Length > 200 ? text[..200] : text, uk: false);
    }

    private void BtnSpeakUs_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWordDetail != null) SpeechService.Speak(_activeWordDetail.Word, uk: false);
    }

    private void BtnSpeakUk_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWordDetail != null) SpeechService.Speak(_activeWordDetail.Word, uk: true);
    }

    private void BtnSaveRichWord_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWordDetail == null) return;
        var d = _activeWordDetail;
        var phonetic = !string.IsNullOrEmpty(d.UsPhonetic) ? d.UsPhonetic : d.UkPhonetic;
        var tag = d.Tags.Count > 0 ? string.Join("/", d.Tags.Take(3)) : (d.SourceDicts.FirstOrDefault() ?? "查词生词");
        var phraseSummary = string.Join("；", d.Phrases.Take(3).Select(p => $"{p.Phrase}({p.Translation})"));

        _dictService.AddOrUpdateVocab(
            d.Word,
            phonetic,
            d.FlatTranslation,
            OriginalTextBox.Text.Trim(),
            tag,
            phraseSummary);

        ShowToast($"⭐ 已收藏「{d.Word}」（含音标、短语与当前例句）到生词本");
    }

    private void BtnCloseDictCard_Click(object sender, RoutedEventArgs e)
    {
        RichDictCard.Visibility = Visibility.Collapsed;
        SyncDictRowVisibility();
    }

    private void BtnSaveVocab_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWordDetail != null && RichDictCard.Visibility == Visibility.Visible)
        {
            BtnSaveRichWord_Click(sender, e);
            return;
        }
        var orig = OriginalTextBox.Text.Trim();
        var trans = TranslatedTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(orig)) return;

        _dictService.AddOrUpdateVocab(
            orig,
            _currentResult?.Phonetic ?? "",
            trans,
            "",
            _currentResult?.WordTag ?? "截图生词");
        ShowToast($"⭐ 已收藏「{(orig.Length > 24 ? orig[..24] + "..." : orig)}」到生词本");
    }

    private void ShowToast(string msg)
    {
        ToastText.Text = msg;
        ToastText.Visibility = Visibility.Visible;
    }

    private async void BtnRetranslate_Click(object sender, RoutedEventArgs e)
    {
        var text = OriginalTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        SetEditMode(false);
        SpeedBadge.Text = "正在重新翻译...";
        var res = await _translateService.TranslateAsync(text, 0, SelectedSourceLang, SelectedTargetLang);
        if (!_isClosing) ShowResult(res);
    }

    private void OriginalTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            BtnRetranslate_Click(sender, e);
        }
    }

    private void BtnCopyOrig_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(OriginalTextBox.Text))
        {
            BitmapHelper.SafeSetClipboardText(OriginalTextBox.Text);
            ShowToast("已复制原文");
        }
    }

    private void BtnCopyTrans_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(TranslatedTextBox.Text))
        {
            BitmapHelper.SafeSetClipboardText(TranslatedTextBox.Text);
            ShowToast("已复制译文");
        }
    }

    private void BtnPinImg_Click(object sender, RoutedEventArgs e)
    {
        if (_capturedBitmap != null) _onPin?.Invoke((Bitmap)_capturedBitmap.Clone());
    }

    private void BtnAnnotateImg_Click(object sender, RoutedEventArgs e)
    {
        if (_capturedBitmap != null) _onAnnotate?.Invoke((Bitmap)_capturedBitmap.Clone());
    }

    private void BtnCopyImg_Click(object sender, RoutedEventArgs e)
    {
        if (_capturedBitmap != null)
        {
            BitmapHelper.CopyBitmapToClipboard(_capturedBitmap);
            ShowToast("已复制原截图到剪贴板（可直接 Ctrl+V）");
        }
    }

    private void BtnSaveImg_Click(object sender, RoutedEventArgs e)
    {
        if (_capturedBitmap == null) return;
        _suppressAutoHide = true;
        try
        {
            var path = BitmapHelper.SaveBitmapWithDialog(_capturedBitmap);
            if (!string.IsNullOrEmpty(path))
                ShowToast($"💾 已保存截图：{System.IO.Path.GetFileName(path)}");
        }
        finally
        {
            _suppressAutoHide = false;
        }
    }

    private void BtnLock_Click(object sender, RoutedEventArgs e)
    {
        SetKeepState(!_isKeptOnDesktop);
        ShowToast(_isKeptOnDesktop
            ? "📌 此窗口已设为保留（点击别处或再次截图翻译都不会消失）"
            : "已取消保留（点击外部或下次截屏时将自动关闭）");
    }

    private void BtnOpenMain_Click(object sender, RoutedEventArgs e) => _openMainAction();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => SafeClose();
    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isClosing && e.ButtonState == MouseButtonState.Pressed)
        {
            e.Handled = true;
            try { DragMove(); } catch { }
        }
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        var cur = source;
        while (cur != null)
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase ||
                cur is System.Windows.Controls.ComboBox ||
                cur is System.Windows.Controls.ComboBoxItem ||
                cur is System.Windows.Controls.Slider ||
                cur is System.Windows.Controls.Primitives.Thumb ||
                cur is System.Windows.Controls.Primitives.ScrollBar ||
                cur is System.Windows.Controls.GridSplitter ||
                cur is System.Windows.Controls.TextBox ||
                cur is Hyperlink)
                return true;

            if (cur is FrameworkContentElement fce)
                cur = fce.Parent;
            else if (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D)
                cur = VisualTreeHelper.GetParent(cur);
            else
                cur = LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void PopupSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isClosing || e.ButtonState != MouseButtonState.Pressed) return;
        // Drag window freely from ANY non-interactive blank area (margins, card headers, empty space around words, etc.)!
        if (!IsInteractiveSource(e.OriginalSource as DependencyObject))
        {
            try { DragMove(); } catch { }
        }
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (_isClosing || _isKeptOnDesktop || _suppressAutoHide) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_isClosing && !_isKeptOnDesktop && !_suppressAutoHide && IsLoaded && !IsActive)
                SafeClose();
        }));
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) SafeClose();
    }

    protected override void OnClosed(EventArgs e)
    {
        _capturedBitmap?.Dispose();
        base.OnClosed(e);
    }
}
