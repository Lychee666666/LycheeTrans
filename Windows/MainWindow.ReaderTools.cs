using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using SnapTrans.Services;

namespace SnapTrans.Windows;

public partial class MainWindow
{
    // ===== Full-Document Search State =====
    private List<PdfSearchMatch> _pdfSearchMatches = new();
    private List<int> _textSearchOffsets = new();
    private int _readerSearchIndex = -1;
    private string _readerLastSearchQuery = "";

    // ===== PDF Annotation State =====
    private readonly PdfAnnotationService _annotService = new();
    private string _activeAnnotTool = "Highlight"; // Highlight | AreaHighlight | Strikethrough | Underline | Squiggly | FreeText | TextBox | StickyNote | Ink | Eraser | RectShape | EllipseShape | ArrowShape
    private string _activeAnnotColor = "#FDE047";
    private bool _annotDrawing;
    private PdfPageSlot? _annotActiveSlot;
    private System.Windows.Point _annotStartPt;
    private int _annotStartWordIdx = -1;
    private int _annotStartBlockId = -1;
    private List<System.Windows.Point> _annotInkPts = new();

    // ===== PDF Page Management State =====
    private readonly HashSet<int> _selectedPdfPages = new();
    private readonly Dictionary<int, Border> _pageThumbBorders = new();
    private int _thumbLoadSeq;

    private bool IsAnnotateModeActive =>
        _docReader.IsLoaded && _docReader.Kind == ReaderDocKind.Pdf && ReaderModeAnnotate?.IsChecked == true;

    private bool IsPagesModeActive =>
        _docReader.IsLoaded && _docReader.Kind == ReaderDocKind.Pdf && ReaderModePages?.IsChecked == true;

    // ===== Global Shortcuts inside MainWindow (Ctrl+F, Ctrl+Z, Ctrl+Y) =====
    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (PageReader.Visibility != Visibility.Visible || !_docReader.IsLoaded || ReaderEmptyState.Visibility == Visibility.Visible)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.F)
            {
                e.Handled = true;
                OpenReaderSearchBar();
            }
            else if (e.Key == Key.Z && !(Keyboard.FocusedElement is System.Windows.Controls.TextBox))
            {
                if (_annotService.Undo())
                {
                    e.Handled = true;
                    RenderCurrentPageAnnotations();
                    ReaderSpeedText.Text = "↶ 已撤销上一步注释";
                }
            }
            else if (e.Key == Key.Y && !(Keyboard.FocusedElement is System.Windows.Controls.TextBox))
            {
                if (_annotService.Redo())
                {
                    e.Handled = true;
                    RenderCurrentPageAnnotations();
                    ReaderSpeedText.Text = "↷ 已重做注释";
                }
            }
        }
    }

    // =========================================================================
    // 1. FULL-DOCUMENT SEARCH (Ctrl+F across ALL PDF pages / Word / TXT)
    // =========================================================================
    private void OpenReaderSearchBar()
    {
        ReaderSearchBar.Visibility = Visibility.Visible;
        ReaderSearchBox.Focus();
        ReaderSearchBox.SelectAll();
    }

    private void ClearReaderSearchState()
    {
        _pdfSearchMatches.Clear();
        _textSearchOffsets.Clear();
        _readerSearchIndex = -1;
        _readerLastSearchQuery = "";
        if (ReaderSearchCountText != null) ReaderSearchCountText.Text = "";
        if (ReaderSearchBar != null) ReaderSearchBar.Visibility = Visibility.Collapsed;
        ClearAllPdfOverlays();
    }

    private void BtnReaderToggleSearch_Click(object sender, RoutedEventArgs e)
    {
        if (ReaderSearchBar.Visibility == Visibility.Visible)
            ClearReaderSearchState();
        else
            OpenReaderSearchBar();
    }

    private void BtnReaderSearchClose_Click(object sender, RoutedEventArgs e) => ClearReaderSearchState();

    private void ReaderSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ReaderSearchBox.Text))
        {
            _pdfSearchMatches.Clear();
            _textSearchOffsets.Clear();
            _readerSearchIndex = -1;
            _readerLastSearchQuery = "";
            ReaderSearchCountText.Text = "";
            ClearAllPdfOverlays();
        }
    }

    private async void ReaderSearchBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ClearReaderSearchState();
        }
        else if (e.Key == Key.Enter || e.Key == Key.Return)
        {
            e.Handled = true;
            bool prev = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            await ExecuteOrStepReaderSearchAsync(stepDelta: prev ? -1 : 1);
        }
    }

    private async void BtnReaderSearchRun_Click(object sender, RoutedEventArgs e) =>
        await ExecuteOrStepReaderSearchAsync(stepDelta: 1);

    private async void BtnReaderSearchNext_Click(object sender, RoutedEventArgs e) =>
        await ExecuteOrStepReaderSearchAsync(stepDelta: 1);

    private async void BtnReaderSearchPrev_Click(object sender, RoutedEventArgs e) =>
        await ExecuteOrStepReaderSearchAsync(stepDelta: -1);

    private async Task ExecuteOrStepReaderSearchAsync(int stepDelta)
    {
        if (!_docReader.IsLoaded) return;
        var q = ReaderSearchBox.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(q))
        {
            ReaderSearchCountText.Text = "请输入关键词";
            return;
        }

        // If user is in Page Thumbnail mode, switch back to Reading view to show matched text!
        if (IsPagesModeActive)
            ReaderModePage.IsChecked = true;

        bool isPdfPageMode = _docReader.Kind == ReaderDocKind.Pdf && ReaderModeText.IsChecked != true;
        bool isNewQuery = !string.Equals(q, _readerLastSearchQuery, StringComparison.OrdinalIgnoreCase);

        if (isPdfPageMode)
        {
            if (isNewQuery || _pdfSearchMatches.Count == 0)
            {
                ReaderSearchCountText.Text = "全文搜索中...";
                _readerLastSearchQuery = q;
                _pdfSearchMatches = await _docReader.SearchPdfAllPagesAsync(q);
                if (_pdfSearchMatches.Count == 0)
                {
                    _readerSearchIndex = -1;
                    ReaderSearchCountText.Text = "0 / 0（全文无匹配）";
                    ClearAllPdfOverlays();
                    return;
                }
                int firstAtOrAfter = _pdfSearchMatches.FindIndex(m => m.PageIndex >= _readerPageIndex);
                _readerSearchIndex = firstAtOrAfter >= 0 ? firstAtOrAfter : 0;
            }
            else
            {
                _readerSearchIndex = (_readerSearchIndex + stepDelta + _pdfSearchMatches.Count) % _pdfSearchMatches.Count;
            }
            await NavigateToActivePdfSearchMatchAsync();
        }
        else
        {
            var full = ReaderTextViewer.Text ?? "";
            if (isNewQuery || _textSearchOffsets.Count == 0)
            {
                _readerLastSearchQuery = q;
                _textSearchOffsets.Clear();
                int pos = 0;
                while (pos < full.Length)
                {
                    int idx = full.IndexOf(q, pos, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;
                    _textSearchOffsets.Add(idx);
                    pos = idx + Math.Max(1, q.Length);
                }
                _readerSearchIndex = _textSearchOffsets.Count > 0 ? 0 : -1;
            }
            else
            {
                _readerSearchIndex = (_readerSearchIndex + stepDelta + _textSearchOffsets.Count) % _textSearchOffsets.Count;
            }

            if (_textSearchOffsets.Count == 0 || _readerSearchIndex < 0)
            {
                ReaderSearchCountText.Text = "0 / 0（全文无匹配）";
                return;
            }

            int offset = _textSearchOffsets[_readerSearchIndex];
            ReaderSearchCountText.Text = $"{_readerSearchIndex + 1} / {_textSearchOffsets.Count}";
            ReaderTextViewer.Focus();
            ReaderTextViewer.Select(offset, q.Length);
            int line = ReaderTextViewer.GetLineIndexFromCharacterIndex(offset);
            if (line >= 0) ReaderTextViewer.ScrollToLine(line);
        }
    }

    private async Task NavigateToActivePdfSearchMatchAsync()
    {
        if (_readerSearchIndex < 0 || _readerSearchIndex >= _pdfSearchMatches.Count) return;
        var match = _pdfSearchMatches[_readerSearchIndex];
        ReaderSearchCountText.Text = $"{_readerSearchIndex + 1} / {_pdfSearchMatches.Count}（第 {match.PageIndex + 1} 页）";

        if (match.PageIndex < 0 || match.PageIndex >= _pdfPageSlots.Count) return;
        var slot = _pdfPageSlots[match.PageIndex];
        _readerPageIndex = match.PageIndex;
        ReaderPageText.Text = $"{match.PageIndex + 1} / {_docReader.PageCount}";

        // Scroll ReaderPdfScroll smoothly straight to the matched page + exact phrase coordinates!
        if (match.NormRects.Count > 0)
        {
            var first = match.NormRects[0];
            double imgW = Math.Max(1, slot.DipWidth);
            double imgH = Math.Max(1, slot.DipHeight);
            ReaderPdfScroll.UpdateLayout();
            double hostLeft = Math.Max(0, (ReaderPdfScroll.ViewportWidth - 12 - imgW) * 0.5) + 6;
            double matchCenterX = hostLeft + (first.X + first.Width * 0.5) * imgW;
            double matchCenterY = 6 + slot.TopY + (first.Y + first.Height * 0.5) * imgH;
            ReaderPdfScroll.ScrollToHorizontalOffset(Math.Max(0, matchCenterX - ReaderPdfScroll.ViewportWidth * 0.5));
            ReaderPdfScroll.ScrollToVerticalOffset(Math.Max(0, matchCenterY - ReaderPdfScroll.ViewportHeight * 0.42));
        }
        else
        {
            ScrollToPdfPage(match.PageIndex, immediate: true);
        }

        await EnsureVisiblePdfPagesRenderedAsync(forceReRender: false);
        foreach (var s in _pdfPageSlots)
            DrawSlotSearchHighlights(s);
    }

    private void DrawSlotSearchHighlights(PdfPageSlot slot)
    {
        if (slot.OverlayCanvas == null) return;
        slot.OverlayCanvas.Children.Clear();
        if (_pdfSearchMatches.Count == 0) return;
        double w = Math.Max(1, slot.OverlayCanvas.Width);
        double h = Math.Max(1, slot.OverlayCanvas.Height);

        for (int i = 0; i < _pdfSearchMatches.Count; i++)
        {
            var m = _pdfSearchMatches[i];
            if (m.PageIndex != slot.PageIndex) continue;
            bool isActive = (i == _readerSearchIndex);

            foreach (var nr in m.NormRects)
            {
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Fill = isActive
                        ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(135, 255, 149, 0))
                        : new SolidColorBrush(System.Windows.Media.Color.FromArgb(85, 250, 204, 21)),
                    Stroke = isActive ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(234, 88, 12)) : null,
                    StrokeThickness = isActive ? 1.6 : 0,
                    Width = Math.Max(4, nr.Width * w + 4),
                    Height = Math.Max(4, nr.Height * h + 2),
                    RadiusX = 2.5,
                    RadiusY = 2.5
                };
                Canvas.SetLeft(rect, Math.Max(0, nr.X * w - 2));
                Canvas.SetTop(rect, Math.Max(0, nr.Y * h - 1));
                slot.OverlayCanvas.Children.Add(rect);
            }
        }
    }

    // =========================================================================
    // 2. ZHIYUN-STYLE PDF ANNOTATIONS (11 Real Vector Tools + Persistence)
    // =========================================================================
    private void InitAnnotColorSwatches()
    {
        if (AnnotColorPanel == null) return;
        AnnotColorPanel.Children.Clear();
        var colors = new[] { "#FDE047", "#4ADE80", "#38BDF8", "#F472B6", "#EF4444", "#A855F7" };
        foreach (var hex in colors)
        {
            bool sel = string.Equals(hex, _activeAnnotColor, StringComparison.OrdinalIgnoreCase);
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var dot = new Border
            {
                Width = 17, Height = 17,
                CornerRadius = new CornerRadius(8.5),
                Margin = new Thickness(2, 0, 2, 0),
                Background = new SolidColorBrush(c),
                BorderBrush = sel ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 119, 255)) : new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 128, 128, 128)),
                BorderThickness = new Thickness(sel ? 2.2 : 1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"注释颜色 {hex}"
            };
            var captured = hex;
            dot.MouseLeftButtonDown += (_, _) =>
            {
                _activeAnnotColor = captured;
                InitAnnotColorSwatches();
            };
            AnnotColorPanel.Children.Add(dot);
        }

        var pickBtn = new System.Windows.Controls.Button
        {
            Content = "🎨",
            ToolTip = "自定义任意注释颜色",
            Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(3, 0, 0, 0),
            FontSize = 11.5,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        pickBtn.Style = (Style)FindResource("GhostToolButton");
        pickBtn.Click += (_, _) =>
        {
            var cur = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_activeAnnotColor);
            using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(cur.R, cur.G, cur.B) };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _activeAnnotColor = ThemeService.ToHex(System.Windows.Media.Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                InitAnnotColorSwatches();
            }
        };
        AnnotColorPanel.Children.Add(pickBtn);
    }

    private void AnnotTool_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton rb && rb.Tag is string tool)
        {
            _activeAnnotTool = tool;
            // Smart default color when switching between highlight (yellow) and ink/lines/shapes (red/blue)
            if (tool is "Strikethrough" or "Squiggly" or "Ink" or "RectShape" or "EllipseShape" or "ArrowShape" && _activeAnnotColor == "#FDE047")
            {
                _activeAnnotColor = "#EF4444";
                InitAnnotColorSwatches();
            }
            else if (tool is "Highlight" or "AreaHighlight" && _activeAnnotColor == "#EF4444")
            {
                _activeAnnotColor = "#FDE047";
                InitAnnotColorSwatches();
            }
        }
    }

    private void BtnAnnotUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_annotService.Undo())
        {
            RenderCurrentPageAnnotations();
            ReaderSpeedText.Text = "↶ 已撤销注释";
        }
    }

    private void BtnAnnotRedo_Click(object sender, RoutedEventArgs e)
    {
        if (_annotService.Redo())
        {
            RenderCurrentPageAnnotations();
            ReaderSpeedText.Text = "↷ 已重做注释";
        }
    }

    private void BtnAnnotClearPage_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded) return;
        _annotService.ClearPage(_readerPageIndex);
        RenderCurrentPageAnnotations();
        ReaderSpeedText.Text = $"🗑 已清空第 {_readerPageIndex + 1} 页注释（按 Ctrl+Z 可撤销）";
    }

    private void BtnReaderSaveDoc_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded) return;
        _annotService.Save();
        if (_docReader.Kind == ReaderDocKind.Pdf)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "另存为 PDF 副本（所有注释也已自动保存）",
                Filter = "PDF 文件 (*.pdf)|*.pdf",
                FileName = System.IO.Path.GetFileNameWithoutExtension(_docReader.FileName) + "_已保存.pdf"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    File.Copy(_docReader.FilePath, dlg.FileName, overwrite: true);
                    ReaderSpeedText.Text = $"💾 已保存注释与 PDF 副本：{System.IO.Path.GetFileName(dlg.FileName)}";
                }
                catch (Exception ex)
                {
                    System.Windows.MessageBox.Show($"保存失败：{ex.Message}", "保存提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else
            {
                ReaderSpeedText.Text = "💾 全部页面注释已自动保存";
            }
        }
    }

    private bool HandleAnnotMouseDown(PdfPageSlot slot, System.Windows.Point pt)
    {
        if (!IsAnnotateModeActive) return false;
        if (Keyboard.IsKeyDown(Key.Space)) return false; // Space+Drag always pans even in Annotate mode!

        double w = Math.Max(1, slot.OverlayCanvas.Width);
        double h = Math.Max(1, slot.OverlayCanvas.Height);
        double nx = Math.Clamp(pt.X / w, 0, 1);
        double ny = Math.Clamp(pt.Y / h, 0, 1);

        if (_activeAnnotTool == "Eraser")
        {
            _annotDrawing = true;
            _annotActiveSlot = slot;
            slot.HostGrid.CaptureMouse();
            EraseAtNormPoint(slot, nx, ny);
            return true;
        }

        if (_activeAnnotTool is "FreeText" or "TextBox" or "StickyNote")
        {
            OpenInlineAnnotTextInput(slot, nx, ny, _activeAnnotTool);
            return true;
        }

        _annotDrawing = true;
        _annotActiveSlot = slot;
        _annotStartPt = pt;
        var words = GetSlotWords(slot);
        _annotStartWordIdx = _activeAnnotTool is "Highlight" or "Strikethrough" or "Underline" or "Squiggly"
            ? DocumentReaderService.FindNearestWordIndex(words, nx, ny, requireDirectHit: false)
            : -1;
        _annotStartBlockId = (_annotStartWordIdx >= 0 && _annotStartWordIdx < words.Count)
            ? words[_annotStartWordIdx].BlockId
            : -1;
        _annotInkPts = new List<System.Windows.Point> { pt };
        slot.OverlayCanvas.Children.Clear();
        slot.HostGrid.CaptureMouse();
        return true;
    }

    private bool HandleAnnotMouseMove(PdfPageSlot slot, System.Windows.Point cur)
    {
        if (!IsAnnotateModeActive) return false;
        double w = Math.Max(1, slot.OverlayCanvas.Width);
        double h = Math.Max(1, slot.OverlayCanvas.Height);

        if (!_annotDrawing || _annotActiveSlot != slot)
        {
            slot.HostGrid.Cursor = _activeAnnotTool switch
            {
                "Eraser" => System.Windows.Input.Cursors.Cross,
                "Highlight" or "Strikethrough" or "Underline" or "Squiggly" => System.Windows.Input.Cursors.IBeam,
                _ => System.Windows.Input.Cursors.Cross
            };
            return true;
        }

        double nx = Math.Clamp(cur.X / w, 0, 1);
        double ny = Math.Clamp(cur.Y / h, 0, 1);

        if (_activeAnnotTool == "Eraser")
        {
            EraseAtNormPoint(slot, nx, ny);
            return true;
        }

        slot.OverlayCanvas.Children.Clear();
        var col = ParseAnnotColor(_activeAnnotColor);

        if (_activeAnnotTool == "Ink")
        {
            if (_annotInkPts.Count == 0 || (cur - _annotInkPts[^1]).Length > 2.5)
                _annotInkPts.Add(cur);
            var poly = new Polyline
            {
                Stroke = new SolidColorBrush(col),
                StrokeThickness = 2.4,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            foreach (var p in _annotInkPts) poly.Points.Add(p);
            slot.OverlayCanvas.Children.Add(poly);
            return true;
        }

        double x1 = Math.Clamp(Math.Min(_annotStartPt.X, cur.X), 0, w);
        double y1 = Math.Clamp(Math.Min(_annotStartPt.Y, cur.Y), 0, h);
        double x2 = Math.Clamp(Math.Max(_annotStartPt.X, cur.X), 0, w);
        double y2 = Math.Clamp(Math.Max(_annotStartPt.Y, cur.Y), 0, h);

        if (_activeAnnotTool is "Highlight" or "Strikethrough" or "Underline" or "Squiggly")
        {
            var words = GetSlotWords(slot);
            int endIdx = DocumentReaderService.FindNearestWordIndex(words, nx, ny, requireDirectHit: false, preferredBlockId: _annotStartBlockId);
            if (_annotStartWordIdx >= 0 && endIdx >= 0)
            {
                var (_, matched) = DocumentReaderService.ExtractLinearSelection(words, _annotStartWordIdx, endIdx, false);
                var strips = DocumentReaderService.MergeWordsIntoLineRects(matched);
                foreach (var sr in strips)
                {
                    var r = new System.Windows.Shapes.Rectangle
                    {
                        Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(100, col.R, col.G, col.B)),
                        Width = Math.Max(3, sr.Width * w),
                        Height = Math.Max(3, sr.Height * h),
                        RadiusX = 2, RadiusY = 2
                    };
                    Canvas.SetLeft(r, sr.X * w);
                    Canvas.SetTop(r, sr.Y * h);
                    slot.OverlayCanvas.Children.Add(r);
                }
            }
            return true;
        }

        if (_activeAnnotTool == "AreaHighlight")
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(95, col.R, col.G, col.B)),
                Stroke = new SolidColorBrush(col),
                StrokeThickness = 1,
                Width = Math.Max(2, x2 - x1),
                Height = Math.Max(2, y2 - y1)
            };
            Canvas.SetLeft(r, x1); Canvas.SetTop(r, y1);
            slot.OverlayCanvas.Children.Add(r);
        }
        else if (_activeAnnotTool == "RectShape")
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(col),
                StrokeThickness = 2.2,
                Width = Math.Max(2, x2 - x1),
                Height = Math.Max(2, y2 - y1)
            };
            Canvas.SetLeft(r, x1); Canvas.SetTop(r, y1);
            slot.OverlayCanvas.Children.Add(r);
        }
        else if (_activeAnnotTool == "EllipseShape")
        {
            var el = new Ellipse
            {
                Stroke = new SolidColorBrush(col),
                StrokeThickness = 2.2,
                Width = Math.Max(2, x2 - x1),
                Height = Math.Max(2, y2 - y1)
            };
            Canvas.SetLeft(el, x1); Canvas.SetTop(el, y1);
            slot.OverlayCanvas.Children.Add(el);
        }
        else if (_activeAnnotTool == "ArrowShape")
        {
            DrawArrowOnCanvas(slot.OverlayCanvas, _annotStartPt, cur, col, 2.2);
        }
        return true;
    }

    private bool HandleAnnotMouseUp(PdfPageSlot slot, System.Windows.Point cur)
    {
        if (!_annotDrawing || _annotActiveSlot != slot) return false;
        _annotDrawing = false;
        _annotActiveSlot = null;
        if (slot.HostGrid.IsMouseCaptured) slot.HostGrid.ReleaseMouseCapture();
        slot.OverlayCanvas.Children.Clear();

        if (_activeAnnotTool == "Eraser") return true;

        double w = Math.Max(1, slot.OverlayCanvas.Width);
        double h = Math.Max(1, slot.OverlayCanvas.Height);

        if (_activeAnnotTool == "Ink")
        {
            if (_annotInkPts.Count >= 2)
            {
                _annotService.Add(new PdfAnnotationItem
                {
                    PageIndex = slot.PageIndex,
                    Type = PdfAnnotationType.Ink,
                    ColorHex = _activeAnnotColor,
                    StrokeWidth = 2.4,
                    Points = _annotInkPts.Select(p => new NormPointDto { X = Math.Clamp(p.X / w, 0, 1), Y = Math.Clamp(p.Y / h, 0, 1) }).ToList()
                });
                RenderSlotAnnotations(slot);
            }
            return true;
        }

        double x1 = Math.Clamp(Math.Min(_annotStartPt.X, cur.X), 0, w);
        double y1 = Math.Clamp(Math.Min(_annotStartPt.Y, cur.Y), 0, h);
        double x2 = Math.Clamp(Math.Max(_annotStartPt.X, cur.X), 0, w);
        double y2 = Math.Clamp(Math.Max(_annotStartPt.Y, cur.Y), 0, h);
        if (x2 - x1 < 4 && y2 - y1 < 4) return true;

        if (_activeAnnotTool is "Highlight" or "Strikethrough" or "Underline" or "Squiggly")
        {
            double nx = Math.Clamp(cur.X / w, 0, 1);
            double ny = Math.Clamp(cur.Y / h, 0, 1);
            var words = GetSlotWords(slot);
            int endIdx = DocumentReaderService.FindNearestWordIndex(words, nx, ny, requireDirectHit: false, preferredBlockId: _annotStartBlockId);
            List<NormRectDto> rects;
            if (_annotStartWordIdx >= 0 && endIdx >= 0)
            {
                var (_, matched) = DocumentReaderService.ExtractLinearSelection(words, _annotStartWordIdx, endIdx, false);
                rects = DocumentReaderService.MergeWordsIntoLineRects(matched)
                    .Select(sr => new NormRectDto { X = sr.X, Y = sr.Y, W = sr.Width, H = sr.Height })
                    .ToList();
            }
            else
            {
                rects = new List<NormRectDto> { new() { X = x1 / w, Y = y1 / h, W = (x2 - x1) / w, H = (y2 - y1) / h } };
            }

            var type = _activeAnnotTool switch
            {
                "Strikethrough" => PdfAnnotationType.Strikethrough,
                "Underline" => PdfAnnotationType.Underline,
                "Squiggly" => PdfAnnotationType.Squiggly,
                _ => PdfAnnotationType.Highlight
            };
            _annotService.Add(new PdfAnnotationItem
            {
                PageIndex = slot.PageIndex,
                Type = type,
                ColorHex = _activeAnnotColor,
                Rects = rects
            });
            RenderSlotAnnotations(slot);
            return true;
        }

        if (_activeAnnotTool == "ArrowShape")
        {
            _annotService.Add(new PdfAnnotationItem
            {
                PageIndex = slot.PageIndex,
                Type = PdfAnnotationType.ArrowShape,
                ColorHex = _activeAnnotColor,
                StrokeWidth = 2.2,
                Points = new List<NormPointDto>
                {
                    new() { X = Math.Clamp(_annotStartPt.X / w, 0, 1), Y = Math.Clamp(_annotStartPt.Y / h, 0, 1) },
                    new() { X = Math.Clamp(cur.X / w, 0, 1), Y = Math.Clamp(cur.Y / h, 0, 1) }
                }
            });
            RenderSlotAnnotations(slot);
            return true;
        }

        var boxType = _activeAnnotTool switch
        {
            "AreaHighlight" => PdfAnnotationType.AreaHighlight,
            "EllipseShape" => PdfAnnotationType.EllipseShape,
            _ => PdfAnnotationType.RectShape
        };
        _annotService.Add(new PdfAnnotationItem
        {
            PageIndex = slot.PageIndex,
            Type = boxType,
            ColorHex = _activeAnnotColor,
            StrokeWidth = 2.2,
            Rects = new List<NormRectDto> { new() { X = x1 / w, Y = y1 / h, W = (x2 - x1) / w, H = (y2 - y1) / h } }
        });
        RenderSlotAnnotations(slot);
        return true;
    }

    private void EraseAtNormPoint(PdfPageSlot slot, double nx, double ny)
    {
        var hit = _annotService.HitTest(slot.PageIndex, nx, ny);
        if (hit != null)
        {
            _annotService.RemoveById(hit.Id);
            RenderSlotAnnotations(slot);
        }
    }

    private void OpenInlineAnnotTextInput(PdfPageSlot slot, double nx, double ny, string toolKind, PdfAnnotationItem? existing = null)
    {
        string title = toolKind switch
        {
            "StickyNote" => "添加 / 编辑批注便签",
            "TextBox" => "添加 / 编辑文本框注释",
            _ => "添加 / 编辑打字机文字注释"
        };
        var text = PromptSimpleTextDialog(title, "请输入批注内容：", existing?.Text ?? "");
        if (text == null) return;
        text = text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        if (existing != null)
        {
            _annotService.UpdateText(existing.Id, text);
        }
        else
        {
            var t = toolKind switch
            {
                "StickyNote" => PdfAnnotationType.StickyNote,
                "TextBox" => PdfAnnotationType.TextBox,
                _ => PdfAnnotationType.FreeText
            };
            _annotService.Add(new PdfAnnotationItem
            {
                PageIndex = slot.PageIndex,
                Type = t,
                ColorHex = _activeAnnotColor == "#FDE047" && t == PdfAnnotationType.FreeText ? "#DC2626" : _activeAnnotColor,
                Text = text,
                Rects = new List<NormRectDto> { new() { X = nx, Y = ny, W = 0.04, H = 0.04 } }
            });
        }
        RenderSlotAnnotations(slot);
    }

    private void RenderCurrentPageAnnotations()
    {
        foreach (var s in _pdfPageSlots)
        {
            if (s.PageImage.Source != null || s.PageIndex == _readerPageIndex)
                RenderSlotAnnotations(s);
        }
    }

    private void RenderSlotAnnotations(PdfPageSlot slot)
    {
        var layer = slot.AnnotCanvas;
        if (layer == null) return;
        layer.Children.Clear();
        double w = Math.Max(1, layer.Width);
        double h = Math.Max(1, layer.Height);
        if (w <= 2 || h <= 2) return;

        var items = _annotService.GetForPage(slot.PageIndex);
        foreach (var item in items)
        {
            var col = ParseAnnotColor(item.ColorHex);
            switch (item.Type)
            {
                case PdfAnnotationType.Highlight:
                case PdfAnnotationType.AreaHighlight:
                    foreach (var r in item.Rects)
                    {
                        var rect = new System.Windows.Shapes.Rectangle
                        {
                            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(92, col.R, col.G, col.B)),
                            Width = Math.Max(3, r.W * w),
                            Height = Math.Max(3, r.H * h),
                            RadiusX = 2, RadiusY = 2,
                            IsHitTestVisible = false
                        };
                        Canvas.SetLeft(rect, r.X * w);
                        Canvas.SetTop(rect, r.Y * h);
                        layer.Children.Add(rect);
                    }
                    break;

                case PdfAnnotationType.Strikethrough:
                    foreach (var r in item.Rects)
                    {
                        double cy = (r.Y + r.H * 0.52) * h;
                        layer.Children.Add(new Line
                        {
                            X1 = r.X * w, Y1 = cy, X2 = (r.X + r.W) * w, Y2 = cy,
                            Stroke = new SolidColorBrush(col),
                            StrokeThickness = 1.8,
                            IsHitTestVisible = false
                        });
                    }
                    break;

                case PdfAnnotationType.Underline:
                    foreach (var r in item.Rects)
                    {
                        double by = (r.Y + r.H) * h;
                        layer.Children.Add(new Line
                        {
                            X1 = r.X * w, Y1 = by, X2 = (r.X + r.W) * w, Y2 = by,
                            Stroke = new SolidColorBrush(col),
                            StrokeThickness = 1.8,
                            IsHitTestVisible = false
                        });
                    }
                    break;

                case PdfAnnotationType.Squiggly:
                    foreach (var r in item.Rects)
                    {
                        double startX = r.X * w, endX = (r.X + r.W) * w;
                        double baseY = (r.Y + r.H) * h;
                        var wave = new Polyline
                        {
                            Stroke = new SolidColorBrush(col),
                            StrokeThickness = 1.5,
                            IsHitTestVisible = false
                        };
                        double step = 3.0;
                        bool up = true;
                        for (double x = startX; x <= endX; x += step)
                        {
                            wave.Points.Add(new System.Windows.Point(x, baseY + (up ? -1.4 : 1.4)));
                            up = !up;
                        }
                        layer.Children.Add(wave);
                    }
                    break;

                case PdfAnnotationType.Ink:
                    if (item.Points.Count >= 2)
                    {
                        var poly = new Polyline
                        {
                            Stroke = new SolidColorBrush(col),
                            StrokeThickness = Math.Max(1.6, item.StrokeWidth),
                            StrokeLineJoin = PenLineJoin.Round,
                            StrokeStartLineCap = PenLineCap.Round,
                            StrokeEndLineCap = PenLineCap.Round,
                            IsHitTestVisible = false
                        };
                        foreach (var p in item.Points)
                            poly.Points.Add(new System.Windows.Point(p.X * w, p.Y * h));
                        layer.Children.Add(poly);
                    }
                    break;

                case PdfAnnotationType.RectShape:
                    foreach (var r in item.Rects)
                    {
                        var rect = new System.Windows.Shapes.Rectangle
                        {
                            Stroke = new SolidColorBrush(col),
                            StrokeThickness = Math.Max(1.6, item.StrokeWidth),
                            Width = Math.Max(4, r.W * w),
                            Height = Math.Max(4, r.H * h),
                            IsHitTestVisible = false
                        };
                        Canvas.SetLeft(rect, r.X * w);
                        Canvas.SetTop(rect, r.Y * h);
                        layer.Children.Add(rect);
                    }
                    break;

                case PdfAnnotationType.EllipseShape:
                    foreach (var r in item.Rects)
                    {
                        var el = new Ellipse
                        {
                            Stroke = new SolidColorBrush(col),
                            StrokeThickness = Math.Max(1.6, item.StrokeWidth),
                            Width = Math.Max(4, r.W * w),
                            Height = Math.Max(4, r.H * h),
                            IsHitTestVisible = false
                        };
                        Canvas.SetLeft(el, r.X * w);
                        Canvas.SetTop(el, r.Y * h);
                        layer.Children.Add(el);
                    }
                    break;

                case PdfAnnotationType.ArrowShape:
                    if (item.Points.Count >= 2)
                    {
                        var p1 = new System.Windows.Point(item.Points[0].X * w, item.Points[0].Y * h);
                        var p2 = new System.Windows.Point(item.Points[1].X * w, item.Points[1].Y * h);
                        DrawArrowOnCanvas(layer, p1, p2, col, Math.Max(1.8, item.StrokeWidth));
                    }
                    break;

                case PdfAnnotationType.FreeText:
                    if (item.Rects.Count > 0)
                    {
                        var r = item.Rects[0];
                        var captured = item;
                        var tb = new TextBlock
                        {
                            Text = item.Text,
                            Foreground = new SolidColorBrush(col),
                            FontSize = Math.Clamp(13 * _readerZoom, 10, 26),
                            FontWeight = FontWeights.SemiBold,
                            MaxWidth = Math.Max(160, w * 0.45),
                            TextWrapping = TextWrapping.Wrap,
                            Cursor = System.Windows.Input.Cursors.Hand,
                            ToolTip = "点击编辑文字注释"
                        };
                        tb.MouseLeftButtonDown += (_, ev) =>
                        {
                            ev.Handled = true;
                            if (IsAnnotateModeActive && _activeAnnotTool == "Eraser")
                            {
                                _annotService.RemoveById(captured.Id);
                                RenderSlotAnnotations(slot);
                            }
                            else
                            {
                                OpenInlineAnnotTextInput(slot, r.X, r.Y, "FreeText", captured);
                            }
                        };
                        Canvas.SetLeft(tb, r.X * w);
                        Canvas.SetTop(tb, r.Y * h);
                        layer.Children.Add(tb);
                    }
                    break;

                case PdfAnnotationType.TextBox:
                    if (item.Rects.Count > 0)
                    {
                        var r = item.Rects[0];
                        var captured = item;
                        var box = new Border
                        {
                            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 255, 253, 235)),
                            BorderBrush = new SolidColorBrush(col),
                            BorderThickness = new Thickness(1.6),
                            CornerRadius = new CornerRadius(5),
                            Padding = new Thickness(7, 4, 7, 4),
                            MaxWidth = Math.Max(180, w * 0.42),
                            Cursor = System.Windows.Input.Cursors.Hand,
                            ToolTip = "点击编辑文本框注释",
                            Child = new TextBlock
                            {
                                Text = item.Text,
                                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                                FontSize = Math.Clamp(12 * _readerZoom, 9.5, 22),
                                TextWrapping = TextWrapping.Wrap
                            }
                        };
                        box.MouseLeftButtonDown += (_, ev) =>
                        {
                            ev.Handled = true;
                            if (IsAnnotateModeActive && _activeAnnotTool == "Eraser")
                            {
                                _annotService.RemoveById(captured.Id);
                                RenderSlotAnnotations(slot);
                            }
                            else
                            {
                                OpenInlineAnnotTextInput(slot, r.X, r.Y, "TextBox", captured);
                            }
                        };
                        Canvas.SetLeft(box, r.X * w);
                        Canvas.SetTop(box, r.Y * h);
                        layer.Children.Add(box);
                    }
                    break;

                case PdfAnnotationType.StickyNote:
                    if (item.Rects.Count > 0)
                    {
                        var r = item.Rects[0];
                        var captured = item;
                        var badge = new Border
                        {
                            Background = new SolidColorBrush(col),
                            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 15, 23, 42)),
                            BorderThickness = new Thickness(1.2),
                            CornerRadius = new CornerRadius(7),
                            Width = 24, Height = 24,
                            Cursor = System.Windows.Input.Cursors.Hand,
                            ToolTip = $"💬 批注便签（点击编辑）：\n{item.Text}",
                            Child = new TextBlock
                            {
                                Text = "💬",
                                FontSize = 12,
                                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                                VerticalAlignment = VerticalAlignment.Center
                            }
                        };
                        badge.MouseLeftButtonDown += (_, ev) =>
                        {
                            ev.Handled = true;
                            if (IsAnnotateModeActive && _activeAnnotTool == "Eraser")
                            {
                                _annotService.RemoveById(captured.Id);
                                RenderSlotAnnotations(slot);
                            }
                            else
                            {
                                OpenInlineAnnotTextInput(slot, r.X, r.Y, "StickyNote", captured);
                            }
                        };
                        Canvas.SetLeft(badge, Math.Max(0, r.X * w - 12));
                        Canvas.SetTop(badge, Math.Max(0, r.Y * h - 12));
                        layer.Children.Add(badge);
                    }
                    break;
            }
        }
    }

    private static void DrawArrowOnCanvas(Canvas canvas, System.Windows.Point p1, System.Windows.Point p2, System.Windows.Media.Color col, double thickness)
    {
        var brush = new SolidColorBrush(col);
        canvas.Children.Add(new Line
        {
            X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y,
            Stroke = brush, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false
        });
        double angle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
        double headLen = 11;
        var a1 = new System.Windows.Point(p2.X - headLen * Math.Cos(angle - 0.45), p2.Y - headLen * Math.Sin(angle - 0.45));
        var a2 = new System.Windows.Point(p2.X - headLen * Math.Cos(angle + 0.45), p2.Y - headLen * Math.Sin(angle + 0.45));
        var head = new Polygon { Fill = brush, IsHitTestVisible = false };
        head.Points.Add(p2); head.Points.Add(a1); head.Points.Add(a2);
        canvas.Children.Add(head);
    }

    private static System.Windows.Media.Color ParseAnnotColor(string hex) =>
        ThemeService.TryParseColor(hex, out var c) ? c : System.Windows.Media.Color.FromRgb(253, 224, 71);

    // =========================================================================
    // 3. ZHIYUN-STYLE PDF PAGE MANAGER (Thumbnail Grid + 8 Real PDFsharp Ops)
    // =========================================================================
    private Task RefreshPageThumbnailsAsync()
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf || ReaderPagesThumbWrap == null) return Task.CompletedTask;
        int seq = ++_thumbLoadSeq;
        ReaderPagesThumbWrap.Children.Clear();
        _pageThumbBorders.Clear();

        if (_selectedPdfPages.Count == 0 || _selectedPdfPages.All(p => p >= _docReader.PageCount))
        {
            _selectedPdfPages.Clear();
            _selectedPdfPages.Add(Math.Clamp(_readerPageIndex, 0, Math.Max(0, _docReader.PageCount - 1)));
        }
        UpdatePagesSelectionText();

        for (int i = 0; i < _docReader.PageCount; i++)
        {
            if (seq != _thumbLoadSeq) return Task.CompletedTask;
            int pageIdx = i;
            var img = new System.Windows.Controls.Image
            {
                Width = 148,
                Height = 200,
                Stretch = Stretch.Uniform,
                UseLayoutRounding = true
            };

            var card = new Border
            {
                Width = 168,
                Margin = new Thickness(0, 0, 14, 14),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(2),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgCard");

            var sp = new StackPanel();
            var paper = new Border
            {
                Background = System.Windows.Media.Brushes.White,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(2),
                Child = img
            };
            sp.Children.Add(paper);

            var label = new TextBlock
            {
                Text = $"第 {pageIdx + 1} 页",
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 7, 0, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            sp.Children.Add(label);
            card.Child = sp;

            card.MouseLeftButtonDown += async (_, ev) =>
            {
                if (ev.ClickCount == 2)
                {
                    _readerPageIndex = pageIdx;
                    ReaderModePage.IsChecked = true;
                    await ShowPdfPageAsync(pageIdx);
                    return;
                }
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    if (!_selectedPdfPages.Remove(pageIdx)) _selectedPdfPages.Add(pageIdx);
                }
                else
                {
                    if (_selectedPdfPages.Count == 1 && _selectedPdfPages.Contains(pageIdx)) return;
                    _selectedPdfPages.Clear();
                    _selectedPdfPages.Add(pageIdx);
                }
                RefreshPageThumbSelectionVisuals();
            };

            _pageThumbBorders[pageIdx] = card;
            ReaderPagesThumbWrap.Children.Add(card);
            RefreshSingleThumbBorder(pageIdx, card);

            // Render crisp thumbnail asynchronously via Chromium PDFium
            _ = Task.Run(async () =>
            {
                var bmp = await _docReader.RenderPdfThumbnailAsync(pageIdx, 240);
                if (bmp != null && seq == _thumbLoadSeq)
                    _ = Dispatcher.BeginInvoke(() => img.Source = bmp);
            });
        }
        return Task.CompletedTask;
    }

    private void RefreshSingleThumbBorder(int pageIdx, Border card)
    {
        bool sel = _selectedPdfPages.Contains(pageIdx);
        card.SetResourceReference(Border.BorderBrushProperty, sel ? "AccentBlue" : "BorderSubtle");
        card.SetResourceReference(Border.BackgroundProperty, sel ? "BgNavSelected" : "BgCard");
    }

    private void RefreshPageThumbSelectionVisuals()
    {
        foreach (var kv in _pageThumbBorders)
            RefreshSingleThumbBorder(kv.Key, kv.Value);
        UpdatePagesSelectionText();
    }

    private void UpdatePagesSelectionText()
    {
        if (PagesSelectionInfo == null) return;
        PagesSelectionInfo.Text = $"已选 {_selectedPdfPages.Count} / {_docReader.PageCount} 页";
    }

    private void CmbPageQuickSelect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !_docReader.IsLoaded || CmbPageQuickSelect.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString() ?? "manual";
        if (tag == "manual") return;

        _selectedPdfPages.Clear();
        switch (tag)
        {
            case "all":
                for (int i = 0; i < _docReader.PageCount; i++) _selectedPdfPages.Add(i);
                break;
            case "odd":
                for (int i = 0; i < _docReader.PageCount; i += 2) _selectedPdfPages.Add(i);
                break;
            case "even":
                for (int i = 1; i < _docReader.PageCount; i += 2) _selectedPdfPages.Add(i);
                break;
            case "current":
                _selectedPdfPages.Add(Math.Clamp(_readerPageIndex, 0, Math.Max(0, _docReader.PageCount - 1)));
                break;
            case "none":
                break;
        }
        RefreshPageThumbSelectionVisuals();
        CmbPageQuickSelect.SelectedIndex = 0;
    }

    private List<int> GetSelectedPagesOrCurrent()
    {
        if (_selectedPdfPages.Count > 0)
            return _selectedPdfPages.OrderBy(x => x).ToList();
        return new List<int> { Math.Clamp(_readerPageIndex, 0, Math.Max(0, _docReader.PageCount - 1)) };
    }

    private async Task ReloadPdfAfterPageEditAsync(string statusMsg, int preferPageIndex)
    {
        string path = _docReader.FilePath;
        var (ok, _) = await _docReader.LoadFileAsync(path);
        if (!ok) return;
        _readerPageIndex = Math.Clamp(preferPageIndex, 0, Math.Max(0, _docReader.PageCount - 1));
        _selectedPdfPages.RemoveWhere(p => p >= _docReader.PageCount);
        if (_selectedPdfPages.Count == 0) _selectedPdfPages.Add(_readerPageIndex);
        ReaderPagesStatusText.Text = $"✅ {statusMsg}";
        ReaderSpeedText.Text = statusMsg;
        await BuildContinuousPdfSlotsAsync(_readerPageIndex);
        if (IsPagesModeActive)
            await RefreshPageThumbnailsAsync();
    }

    private async void BtnPageRotateLeft_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        var (ok, msg) = await Task.Run(() => PdfPageEditService.RotatePages(_docReader.FilePath, pages, -90));
        if (ok) await ReloadPdfAfterPageEditAsync(msg, pages[0]);
        else System.Windows.MessageBox.Show(msg, "旋转失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void BtnPageRotateRight_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        var (ok, msg) = await Task.Run(() => PdfPageEditService.RotatePages(_docReader.FilePath, pages, 90));
        if (ok) await ReloadPdfAfterPageEditAsync(msg, pages[0]);
        else System.Windows.MessageBox.Show(msg, "旋转失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void BtnPageDelete_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        var confirm = System.Windows.MessageBox.Show(
            $"确定永久删除选中的 {pages.Count} 页吗？（页码：{string.Join(", ", pages.Select(p => p + 1))}）",
            "删除 PDF 页面", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var (ok, msg) = await Task.Run(() => PdfPageEditService.DeletePages(_docReader.FilePath, pages));
        if (ok) await ReloadPdfAfterPageEditAsync(msg, Math.Max(0, pages[0] - 1));
        else System.Windows.MessageBox.Show(msg, "删除失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void BtnPageExtract_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"提取选中的 {pages.Count} 页保存为新 PDF",
            Filter = "PDF 文件 (*.pdf)|*.pdf",
            FileName = $"{System.IO.Path.GetFileNameWithoutExtension(_docReader.FileName)}_提取{pages.Count}页.pdf"
        };
        if (dlg.ShowDialog() != true) return;
        var (ok, msg) = await Task.Run(() => PdfPageEditService.ExtractPages(_docReader.FilePath, pages, dlg.FileName));
        ReaderPagesStatusText.Text = ok ? $"✅ {msg}" : $"⚠️ {msg}";
        System.Windows.MessageBox.Show(msg, ok ? "提取成功" : "提取失败", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnPageSplit_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        int splitAt = pages[0];

        var menu = new ContextMenu();
        var m1 = new MenuItem { Header = $"✂️ 从第 {splitAt + 1} 页后一分为二（前 {splitAt + 1} 页 + 剩余页）" };
        m1.Click += async (_, _) => await RunSplitPdfAsync(mode: "at", param: splitAt);
        var m2 = new MenuItem { Header = "📄 每 1 页拆分为独立单页 PDF" };
        m2.Click += async (_, _) => await RunSplitPdfAsync(mode: "chunk", param: 1);
        var m3 = new MenuItem { Header = "📑 按自定义页数拆分（例如每 5 页一个文件）..." };
        m3.Click += async (_, _) =>
        {
            var s = PromptSimpleTextDialog("按页数拆分 PDF", "每个拆分文件包含多少页？（输入正整数）：", "5");
            if (int.TryParse(s, out int n) && n >= 1)
                await RunSplitPdfAsync(mode: "chunk", param: n);
        };
        menu.Items.Add(m1); menu.Items.Add(m2); menu.Items.Add(m3);
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    private async Task RunSplitPdfAsync(string mode, int param)
    {
        using var fbd = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择拆分后 PDF 文件的保存文件夹",
            SelectedPath = System.IO.Path.GetDirectoryName(_docReader.FilePath) ?? ""
        };
        if (fbd.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        var (ok, msg) = await Task.Run(() => mode == "at"
            ? PdfPageEditService.SplitPdfAtPage(_docReader.FilePath, param, fbd.SelectedPath)
            : PdfPageEditService.SplitPdfByChunkSize(_docReader.FilePath, param, fbd.SelectedPath));
        ReaderPagesStatusText.Text = ok ? $"✅ {msg}" : $"⚠️ {msg}";
        System.Windows.MessageBox.Show(msg, ok ? "拆分成功" : "拆分失败", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnPageInsert_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        int afterIdx = pages[^1];

        var menu = new ContextMenu();
        var mBlank = new MenuItem { Header = $"📄 在第 {afterIdx + 1} 页后插入空白页" };
        mBlank.Click += async (_, _) =>
        {
            var (ok, msg) = await Task.Run(() => PdfPageEditService.InsertBlankPage(_docReader.FilePath, afterIdx));
            if (ok) await ReloadPdfAfterPageEditAsync(msg, afterIdx + 1);
            else System.Windows.MessageBox.Show(msg, "插入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        var mPdf = new MenuItem { Header = $"📂 从其他 PDF 插入页面到第 {afterIdx + 1} 页后..." };
        mPdf.Click += async (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "选择要插入的 PDF 文件", Filter = "PDF 文件 (*.pdf)|*.pdf" };
            if (dlg.ShowDialog() != true) return;
            var (ok, msg) = await Task.Run(() => PdfPageEditService.InsertPagesFromPdf(_docReader.FilePath, afterIdx, dlg.FileName));
            if (ok) await ReloadPdfAfterPageEditAsync(msg, afterIdx + 1);
            else System.Windows.MessageBox.Show(msg, "插入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        };

        menu.Items.Add(mBlank);
        menu.Items.Add(mPdf);
        menu.PlacementTarget = BtnPageInsert;
        menu.IsOpen = true;
    }

    private async void BtnPageReplace_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"选择用于替换第 {string.Join(",", pages.Select(p => p + 1))} 页的新 PDF",
            Filter = "PDF 文件 (*.pdf)|*.pdf"
        };
        if (dlg.ShowDialog() != true) return;
        var (ok, msg) = await Task.Run(() => PdfPageEditService.ReplacePagesFromPdf(_docReader.FilePath, pages, dlg.FileName));
        if (ok) await ReloadPdfAfterPageEditAsync(msg, pages[0]);
        else System.Windows.MessageBox.Show(msg, "替换失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BtnPageCrop_Click(object sender, RoutedEventArgs e)
    {
        if (!_docReader.IsLoaded || _docReader.Kind != ReaderDocKind.Pdf) return;
        var pages = GetSelectedPagesOrCurrent();

        var menu = new ContextMenu();
        var mLight = new MenuItem { Header = "✂️ 轻度裁白边（四周各裁 5%）" };
        mLight.Click += async (_, _) => await RunCropAsync(pages, 0.05, 0.05, 0.05, 0.05);

        var mMed = new MenuItem { Header = "✂️ 学术论文标准去白边（左右 8%、上下 6%）" };
        mMed.Click += async (_, _) => await RunCropAsync(pages, 0.08, 0.06, 0.08, 0.06);

        var mCustom = new MenuItem { Header = "📐 自定义四周裁剪百分比（左,上,右,下）..." };
        mCustom.Click += async (_, _) =>
        {
            var inp = PromptSimpleTextDialog("自定义裁剪白边", "输入 左,上,右,下 裁剪百分比（0~40，逗号分隔）：", "8,6,8,6");
            if (string.IsNullOrWhiteSpace(inp)) return;
            var parts = inp.Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 &&
                double.TryParse(parts[0], out double l) && double.TryParse(parts[1], out double t) &&
                double.TryParse(parts[2], out double r) && double.TryParse(parts[3], out double b))
            {
                await RunCropAsync(pages, l / 100.0, t / 100.0, r / 100.0, b / 100.0);
            }
        };

        menu.Items.Add(mLight);
        menu.Items.Add(mMed);
        menu.Items.Add(mCustom);
        menu.PlacementTarget = BtnPageCrop;
        menu.IsOpen = true;
    }

    private async Task RunCropAsync(List<int> pages, double l, double t, double r, double b)
    {
        var (ok, msg) = await Task.Run(() => PdfPageEditService.CropPages(_docReader.FilePath, pages, l, t, r, b));
        if (ok) await ReloadPdfAfterPageEditAsync(msg, pages[0]);
        else System.Windows.MessageBox.Show(msg, "裁剪失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // Compact theme-aware modal text prompt dialog (for FreeText / StickyNote / Custom Split / Custom Crop)
    private string? PromptSimpleTextDialog(string title, string prompt, string defaultValue)
    {
        var win = new Window
        {
            Title = title,
            Width = 420,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize
        };
        win.SetResourceReference(Window.BackgroundProperty, "BgCard");
        win.SetResourceReference(Window.ForegroundProperty, "TextPrimary");

        var grid = new Grid { Margin = new Thickness(18) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = new TextBlock { Text = prompt, FontSize = 13, Margin = new Thickness(0, 0, 0, 8) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        Grid.SetRow(lbl, 0);

        var tb = new System.Windows.Controls.TextBox
        {
            Text = defaultValue,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8, 6, 8, 6),
            FontSize = 13.5,
            Margin = new Thickness(0, 0, 0, 12)
        };
        tb.SetResourceReference(System.Windows.Controls.TextBox.BackgroundProperty, "BgInput");
        tb.SetResourceReference(System.Windows.Controls.TextBox.ForegroundProperty, "TextPrimary");
        tb.SetResourceReference(System.Windows.Controls.TextBox.BorderBrushProperty, "BorderStrong");
        Grid.SetRow(tb, 1);

        var btnBar = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var btnCancel = new System.Windows.Controls.Button { Content = "取消", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        var btnOk = new System.Windows.Controls.Button { Content = "确定", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 6, 16, 6) };
        btnCancel.Click += (_, _) => { win.DialogResult = false; win.Close(); };
        btnOk.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btnBar.Children.Add(btnCancel);
        btnBar.Children.Add(btnOk);
        Grid.SetRow(btnBar, 2);

        tb.PreviewKeyDown += (_, ev) =>
        {
            if (ev.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                ev.Handled = true;
                win.DialogResult = true;
                win.Close();
            }
            else if (ev.Key == Key.Escape)
            {
                ev.Handled = true;
                win.DialogResult = false;
                win.Close();
            }
        };

        grid.Children.Add(lbl);
        grid.Children.Add(tb);
        grid.Children.Add(btnBar);
        win.Content = grid;
        win.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };

        return win.ShowDialog() == true ? tb.Text : null;
    }
}
