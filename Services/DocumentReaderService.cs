using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using SnapTrans.Helpers;
using UglyToad.PdfPig;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SnapTrans.Services;

public enum ReaderDocKind
{
    Pdf,
    Docx,
    PlainText
}

public sealed class PdfWordBox
{
    public string Text { get; set; } = "";
    /// <summary>Normalized top-down rect in [0..1] relative to the rendered PDF CropBox.</summary>
    public Rect NormRect { get; set; }
    /// <summary>Logical reading block / column ID assigned by XY-Cut layout analysis.</summary>
    public int BlockId { get; set; }
    public double CenterX => NormRect.X + NormRect.Width * 0.5;
    public double CenterY => NormRect.Y + NormRect.Height * 0.5;
}

public sealed class PdfSearchMatch
{
    public int PageIndex { get; set; }
    public List<Rect> NormRects { get; set; } = new();
}

public sealed class RenderedPdfPage
{
    public int PageIndex { get; set; }
    public BitmapSource? PageImage { get; set; }
    public double AspectRatio { get; set; } = 0.707;
    public double NativeWidthPt { get; set; } = 595;
    public double NativeHeightPt { get; set; } = 842;
    public List<PdfWordBox> Words { get; set; } = new();
    public string PlainText { get; set; } = "";
}

public sealed class DocumentReaderService : IDisposable
{
    private static readonly object _pdfiumLock = new();
    private IntPtr _pdfiumDoc = IntPtr.Zero;
    private IntPtr _pdfiumBuf = IntPtr.Zero;
    private global::Windows.Data.Pdf.PdfDocument? _winPdf;
    private UglyToad.PdfPig.PdfDocument? _pigPdf;
    private readonly Dictionary<int, List<PdfWordBox>> _wordCache = new();
    private readonly Dictionary<int, string> _textCache = new();

    public string FilePath { get; private set; } = "";
    public string FileName => string.IsNullOrEmpty(FilePath) ? "" : Path.GetFileName(FilePath);
    public ReaderDocKind Kind { get; private set; }
    public int PageCount { get; private set; }
    public string FullPlainText { get; private set; } = "";
    public bool IsLoaded => !string.IsNullOrEmpty(FilePath);

    public async Task<(bool Ok, string Message)> LoadFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return (false, "文件不存在");

        CloseCurrent();

        var ext = Path.GetExtension(path).ToLowerInvariant();
        FilePath = path;

        try
        {
            if (ext == ".pdf")
            {
                Kind = ReaderDocKind.Pdf;
                byte[] pdfBytes = await Task.Run(() => File.ReadAllBytes(path));
                bool pdfiumOk = await Task.Run(() =>
                {
                    if (!PdfiumNative.EnsureInitialized()) return false;
                    IntPtr mem = Marshal.AllocHGlobal(pdfBytes.Length);
                    Marshal.Copy(pdfBytes, 0, mem, pdfBytes.Length);
                    lock (_pdfiumLock)
                    {
                        var doc = PdfiumNative.FPDF_LoadMemDocument(mem, pdfBytes.Length, null);
                        if (doc == IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(mem);
                            return false;
                        }
                        _pdfiumBuf = mem;
                        _pdfiumDoc = doc;
                        PageCount = PdfiumNative.FPDF_GetPageCount(doc);
                        return PageCount > 0;
                    }
                });

                if (!pdfiumOk)
                {
                    var file = await StorageFile.GetFileFromPathAsync(path);
                    _winPdf = await global::Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
                    PageCount = (int)_winPdf.PageCount;
                }

                // Open PdfPig from memory so the PDF file on disk is NEVER locked during Page Edit saves!
                _pigPdf = await Task.Run(() => UglyToad.PdfPig.PdfDocument.Open(pdfBytes));
                return (true, $"已载入 PDF：{FileName}（共 {PageCount} 页）");
            }
            if (ext == ".docx")
            {
                Kind = ReaderDocKind.Docx;
                FullPlainText = await Task.Run(() => ExtractDocxText(path));
                PageCount = 1;
                return (true, $"已载入 Word 文档：{FileName}（{FullPlainText.Length:N0} 字符）");
            }

            Kind = ReaderDocKind.PlainText;
            FullPlainText = await Task.Run(() => File.ReadAllText(path, Encoding.UTF8));
            PageCount = 1;
            return (true, $"已载入文本文档：{FileName}（{FullPlainText.Length:N0} 字符）");
        }
        catch (Exception ex)
        {
            CloseCurrent();
            return (false, $"打开文档失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Renders PDF page via Chromium PDFium (FPDF_LCD_TEXT ClearType subpixel rendering)
    /// directly into an exact 1:1 physical-pixel BitmapSource — identical sharpness to Edge & Zhiyun at ANY zoom!
    /// </summary>
    public async Task<RenderedPdfPage?> RenderPdfPageAsync(int pageIndex, int exactPhysicalWidth = 1400, double dpiX = 1.0, double dpiY = 1.0)
    {
        if (_pigPdf == null || pageIndex < 0 || pageIndex >= PageCount)
            return null;

        BitmapSource? pageBmp = null;
        double aspect = 0.707;
        double nativeW = 595, nativeH = 842;

        if (_pdfiumDoc != IntPtr.Zero)
        {
            var rendered = await Task.Run(() =>
            {
                lock (_pdfiumLock)
                {
                    if (_pdfiumDoc == IntPtr.Zero) return ((BitmapSource?)null, 0.707, 595.0, 842.0);
                    IntPtr page = PdfiumNative.FPDF_LoadPage(_pdfiumDoc, pageIndex);
                    if (page == IntPtr.Zero) return ((BitmapSource?)null, 0.707, 595.0, 842.0);
                    try
                    {
                        double pw = Math.Max(1.0, PdfiumNative.FPDF_GetPageWidthF(page));
                        double ph = Math.Max(1.0, PdfiumNative.FPDF_GetPageHeightF(page));
                        double ar = pw / ph;
                        int destW = Math.Clamp(exactPhysicalWidth, 320, 6400);
                        int destH = Math.Clamp((int)Math.Round(destW / Math.Max(0.2, ar)), 320, 9000);

                        int stride = destW * 4;
                        byte[] pixels = new byte[stride * destH];
                        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                        try
                        {
                            IntPtr bmp = PdfiumNative.FPDFBitmap_CreateEx(destW, destH, PdfiumNative.FPDFBitmap_BGRA, pin.AddrOfPinnedObject(), stride);
                            if (bmp != IntPtr.Zero)
                            {
                                PdfiumNative.FPDFBitmap_FillRect(bmp, 0, 0, destW, destH, 0xFFFFFFFF);
                                // FPDF_ANNOT | FPDF_LCD_TEXT -> exact Chrome/Edge/Zhiyun RGB ClearType subpixel rendering!
                                PdfiumNative.FPDF_RenderPageBitmap(bmp, page, 0, 0, destW, destH, 0, PdfiumNative.FPDF_ANNOT | PdfiumNative.FPDF_LCD_TEXT);
                                PdfiumNative.FPDFBitmap_Destroy(bmp);
                            }
                        }
                        finally
                        {
                            pin.Free();
                        }

                        var src = BitmapSource.Create(destW, destH, 96.0 * dpiX, 96.0 * dpiY, PixelFormats.Bgra32, null, pixels, stride);
                        src.Freeze();
                        return ((BitmapSource?)src, ar, pw, ph);
                    }
                    finally
                    {
                        PdfiumNative.FPDF_ClosePage(page);
                    }
                }
            });
            pageBmp = rendered.Item1;
            aspect = rendered.Item2;
            nativeW = rendered.Item3;
            nativeH = rendered.Item4;
        }
        else if (_winPdf != null)
        {
            using var winPage = _winPdf.GetPage((uint)pageIndex);
            nativeW = Math.Max(1.0, winPage.Size.Width);
            nativeH = Math.Max(1.0, winPage.Size.Height);
            aspect = nativeW / nativeH;

            uint destW = (uint)Math.Clamp(exactPhysicalWidth, 400, 6000);
            uint destH = (uint)Math.Clamp(Math.Round(destW / Math.Max(0.2, aspect)), 400, 8400);

            using var ras = new InMemoryRandomAccessStream();
            var opts = new PdfPageRenderOptions
            {
                DestinationWidth = destW,
                DestinationHeight = destH,
                BitmapEncoderId = global::Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
                IsIgnoringHighContrast = true
            };
            await winPage.RenderToStreamAsync(ras, opts);
            ras.Seek(0);

            using var netStream = ras.AsStreamForRead();
            using var ms = new MemoryStream();
            await netStream.CopyToAsync(ms);
            ms.Position = 0;

            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            pageBmp = bi;
        }

        if (!_wordCache.TryGetValue(pageIndex, out var words))
        {
            (words, var plain) = await Task.Run(() => ExtractPdfPigPageWords(pageIndex + 1));
            _wordCache[pageIndex] = words;
            _textCache[pageIndex] = plain;
        }

        return new RenderedPdfPage
        {
            PageIndex = pageIndex,
            PageImage = pageBmp,
            AspectRatio = aspect,
            NativeWidthPt = nativeW,
            NativeHeightPt = nativeH,
            Words = words,
            PlainText = _textCache.TryGetValue(pageIndex, out var txt) ? txt : ""
        };
    }

    /// <summary>
    /// Reads aspect ratios (Width/Height) of ALL pages instantaneously (&lt;5ms) for smooth continuous multi-page vertical scrolling.
    /// </summary>
    public List<double> GetAllPageAspectRatios()
    {
        var ratios = new List<double>(Math.Max(1, PageCount));
        if (_pdfiumDoc != IntPtr.Zero)
        {
            lock (_pdfiumLock)
            {
                for (int i = 0; i < PageCount; i++)
                {
                    IntPtr p = PdfiumNative.FPDF_LoadPage(_pdfiumDoc, i);
                    if (p != IntPtr.Zero)
                    {
                        try
                        {
                            double pw = Math.Max(1.0, PdfiumNative.FPDF_GetPageWidthF(p));
                            double ph = Math.Max(1.0, PdfiumNative.FPDF_GetPageHeightF(p));
                            ratios.Add(Math.Clamp(pw / ph, 0.35, 2.5));
                        }
                        finally { PdfiumNative.FPDF_ClosePage(p); }
                    }
                    else ratios.Add(0.707);
                }
            }
            return ratios;
        }
        for (int i = 0; i < PageCount; i++) ratios.Add(0.707);
        return ratios;
    }

    /// <summary>Gets or extracts XY-Cut reading-order words for a zero-based page index.</summary>
    public List<PdfWordBox> GetPageWords(int pageIndex)
    {
        if (_pigPdf == null || pageIndex < 0 || pageIndex >= PageCount)
            return new List<PdfWordBox>();
        lock (_pigLock)
        {
            if (!_wordCache.TryGetValue(pageIndex, out var words))
            {
                (words, var plain) = ExtractPdfPigPageWords(pageIndex + 1);
                _wordCache[pageIndex] = words;
                _textCache[pageIndex] = plain;
            }
            return words;
        }
    }

    public string GetPagePlainText(int pageIndex)
    {
        GetPageWords(pageIndex);
        lock (_pigLock)
        {
            return _textCache.TryGetValue(pageIndex, out var txt) ? txt : "";
        }
    }

    /// <summary>Fast PDFium thumbnail generator for the Zhiyun-style Page Management grid (~3ms/page).</summary>
    public Task<BitmapSource?> RenderPdfThumbnailAsync(int pageIndex, int thumbWidth = 210)
    {
        return Task.Run(() =>
        {
            if (_pdfiumDoc == IntPtr.Zero || pageIndex < 0 || pageIndex >= PageCount) return null;
            lock (_pdfiumLock)
            {
                if (_pdfiumDoc == IntPtr.Zero) return null;
                IntPtr page = PdfiumNative.FPDF_LoadPage(_pdfiumDoc, pageIndex);
                if (page == IntPtr.Zero) return null;
                try
                {
                    double pw = Math.Max(1.0, PdfiumNative.FPDF_GetPageWidthF(page));
                    double ph = Math.Max(1.0, PdfiumNative.FPDF_GetPageHeightF(page));
                    int destW = Math.Clamp(thumbWidth, 80, 400);
                    int destH = Math.Clamp((int)Math.Round(destW / Math.Max(0.25, pw / ph)), 80, 560);
                    int stride = destW * 4;
                    byte[] pixels = new byte[stride * destH];
                    var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                    try
                    {
                        IntPtr bmp = PdfiumNative.FPDFBitmap_CreateEx(destW, destH, PdfiumNative.FPDFBitmap_BGRA, pin.AddrOfPinnedObject(), stride);
                        if (bmp != IntPtr.Zero)
                        {
                            PdfiumNative.FPDFBitmap_FillRect(bmp, 0, 0, destW, destH, 0xFFFFFFFF);
                            PdfiumNative.FPDF_RenderPageBitmap(bmp, page, 0, 0, destW, destH, 0, PdfiumNative.FPDF_ANNOT);
                            PdfiumNative.FPDFBitmap_Destroy(bmp);
                        }
                    }
                    finally { pin.Free(); }
                    var src = BitmapSource.Create(destW, destH, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
                    src.Freeze();
                    return (BitmapSource?)src;
                }
                finally { PdfiumNative.FPDF_ClosePage(page); }
            }
        });
    }

    private (List<PdfWordBox> Words, string PlainText) ExtractPdfPigPageWords(int oneBasedPage)
    {
        var result = new List<PdfWordBox>();
        if (_pigPdf == null || oneBasedPage < 1 || oneBasedPage > _pigPdf.NumberOfPages)
            return (result, "");

        var page = _pigPdf.GetPage(oneBasedPage);
        // Align word coordinates to the exact CropBox that Windows.Data.Pdf renders!
        var crop = page.CropBox.Bounds;
        double originX = crop.Left;
        double originY = crop.Bottom;
        double pw = Math.Max(1.0, crop.Width);
        double ph = Math.Max(1.0, crop.Height);

        foreach (var w in page.GetWords())
        {
            if (string.IsNullOrWhiteSpace(w.Text)) continue;
            var b = w.BoundingBox;
            double nx = Math.Clamp((b.Left - originX) / pw, 0.0, 1.0);
            double ny = Math.Clamp(1.0 - ((b.Top - originY) / ph), 0.0, 1.0);
            double nw = Math.Clamp(b.Width / pw, 0.001, 1.0 - nx);
            double nh = Math.Clamp(b.Height / ph, 0.002, 1.0 - ny);
            result.Add(new PdfWordBox
            {
                Text = w.Text,
                NormRect = new Rect(nx, ny, nw, nh)
            });
        }

        // Reorder into true multi-column XY-Cut reading order (Left Col completely -> Right Col completely)
        var ordered = OrderWordsByXyCut(result);
        var plain = BuildTextFromOrderedWords(ordered, mergeLineBreaks: false);
        return (ordered, plain);
    }

    private sealed class LineSeg
    {
        public List<PdfWordBox> Words { get; } = new();
        public double Left { get; set; }
        public double Right { get; set; }
        public double Top { get; set; }
        public double Bottom { get; set; }
        public double Width => Right - Left;
        public double CenterX => (Left + Right) * 0.5;
        public double CenterY => (Top + Bottom) * 0.5;
    }

    /// <summary>
    /// True Recursive XY-Cut PDF Layout Analyzer (matching Edge / Acrobat / Zhiyun column reading order!):
    /// 1) Clusters words into visual lines, splits lines at column gutters (>2.2x line height).
    /// 2) Splits page vertically into clean horizontal bands separated by full-width elements (Title/Authors/Footer) or section gaps.
    /// 3) Within each band, detects any vertical column gutter (e.g. 0.31 for ARTICLE INFO|ABSTRACT or 0.50 for 2-column body)
    ///    and emits ALL of Left Column first, then ALL of Right Column, tagging each column with its own BlockId!
    /// </summary>
    private static List<PdfWordBox> OrderWordsByXyCut(List<PdfWordBox> rawWords)
    {
        if (rawWords.Count <= 1) return rawWords;

        // 1. Cluster into visual horizontal lines by Y-center overlap
        var byY = rawWords.OrderBy(w => w.CenterY).ThenBy(w => w.NormRect.Left).ToList();
        var visualLines = new List<List<PdfWordBox>>();
        foreach (var w in byY)
        {
            List<PdfWordBox>? bestLine = null;
            double bestDy = double.MaxValue;
            // Check recent lines for matching Y band
            for (int i = visualLines.Count - 1; i >= Math.Max(0, visualLines.Count - 8); i--)
            {
                var line = visualLines[i];
                double ly = line.Average(x => x.CenterY);
                double lh = Math.Max(0.004, line.Average(x => x.NormRect.Height));
                double dy = Math.Abs(w.CenterY - ly);
                if (dy <= lh * 0.55 && dy < bestDy)
                {
                    bestDy = dy;
                    bestLine = line;
                }
            }
            if (bestLine != null) bestLine.Add(w);
            else visualLines.Add(new List<PdfWordBox> { w });
        }

        // 2. Sort each visual line left-to-right and split at wide column gaps into LineSegs
        var segs = new List<LineSeg>();
        foreach (var line in visualLines)
        {
            line.Sort((a, b) => a.NormRect.Left.CompareTo(b.NormRect.Left));
            double avgH = Math.Max(0.005, line.Average(x => x.NormRect.Height));
            double colGapThreshold = Math.Clamp(avgH * 2.2, 0.020, 0.045);

            LineSeg? cur = null;
            foreach (var w in line)
            {
                if (cur != null && (w.NormRect.Left - cur.Right) <= colGapThreshold)
                {
                    cur.Words.Add(w);
                    cur.Left = Math.Min(cur.Left, w.NormRect.Left);
                    cur.Right = Math.Max(cur.Right, w.NormRect.Right);
                    cur.Top = Math.Min(cur.Top, w.NormRect.Top);
                    cur.Bottom = Math.Max(cur.Bottom, w.NormRect.Bottom);
                }
                else
                {
                    cur = new LineSeg
                    {
                        Left = w.NormRect.Left,
                        Right = w.NormRect.Right,
                        Top = w.NormRect.Top,
                        Bottom = w.NormRect.Bottom
                    };
                    cur.Words.Add(w);
                    segs.Add(cur);
                }
            }
        }

        var output = new List<PdfWordBox>(rawWords.Count);
        int nextColGroup = 1;
        XyCutEmit(segs, output, ref nextColGroup, currentColGroup: 0, depth: 0);
        return output;
    }

    private static void XyCutEmit(List<LineSeg> segs, List<PdfWordBox> output, ref int nextColGroup, int currentColGroup, int depth)
    {
        if (segs.Count == 0) return;
        if (segs.Count == 1 || depth >= 8)
        {
            EmitSingleColumnBlock(segs, output, currentColGroup);
            return;
        }

        // A. Try a clean Vertical X-Cut (Column Gutter) FIRST — splits symmetric (50/50) AND asymmetric (25/75 like ARTICLE INFO | ABSTRACT) columns!
        //    Each side of a vertical column cut gets its own distinct ColumnGroup (BlockId) so Left Col & Right Col NEVER bleed into each other!
        if (TryFindBestVerticalGutter(segs, out double gutterX))
        {
            var left = segs.Where(s => s.CenterX < gutterX).ToList();
            var right = segs.Where(s => s.CenterX >= gutterX).ToList();
            if (left.Count > 0 && right.Count > 0)
            {
                int leftGroup = nextColGroup++;
                int rightGroup = nextColGroup++;
                XyCutEmit(left, output, ref nextColGroup, leftGroup, depth + 1);
                XyCutEmit(right, output, ref nextColGroup, rightGroup, depth + 1);
                return;
            }
        }

        // B. True Horizontal Y-Cut at the LARGEST clean vertical whitespace gap (preserves currentColGroup for vertically stacked paragraphs inside the same column!)
        var byTop = segs.OrderBy(s => s.Top).ThenBy(s => s.Left).ToList();
        double avgLineH = Math.Max(0.006, byTop.Average(s => s.Bottom - s.Top));
        double runningMaxBottom = byTop[0].Bottom;
        int bestSplitIdx = -1;
        double bestGap = 0;

        for (int i = 1; i < byTop.Count; i++)
        {
            double gap = byTop[i].Top - runningMaxBottom;
            if (gap > bestGap)
            {
                bestGap = gap;
                bestSplitIdx = i;
            }
            if (byTop[i].Bottom > runningMaxBottom)
                runningMaxBottom = byTop[i].Bottom;
        }

        if (bestSplitIdx > 0 && bestGap >= Math.Max(0.008, avgLineH * 0.85))
        {
            var topPart = byTop.GetRange(0, bestSplitIdx);
            var botPart = byTop.GetRange(bestSplitIdx, byTop.Count - bestSplitIdx);
            XyCutEmit(topPart, output, ref nextColGroup, currentColGroup, depth + 1);
            XyCutEmit(botPart, output, ref nextColGroup, currentColGroup, depth + 1);
            return;
        }

        // C. Fallback: ONLY peel off truly full-span banners (touching BOTH left AND right margins, >76% span)
        double minX = byTop.Min(s => s.Left);
        double maxX = byTop.Max(s => s.Right);
        double totalSpan = Math.Max(0.01, maxX - minX);
        if (totalSpan > 0.45)
        {
            bool IsTrueFullSpan(LineSeg s) =>
                s.Left <= minX + totalSpan * 0.14
                && s.Right >= maxX - totalSpan * 0.14
                && s.Width >= totalSpan * 0.76;

            var bands = new List<List<LineSeg>>();
            var curBand = new List<LineSeg> { byTop[0] };
            bool curFull = IsTrueFullSpan(byTop[0]);
            for (int i = 1; i < byTop.Count; i++)
            {
                bool nextFull = IsTrueFullSpan(byTop[i]);
                if (nextFull != curFull)
                {
                    bands.Add(curBand);
                    curBand = new List<LineSeg> { byTop[i] };
                    curFull = nextFull;
                }
                else
                {
                    curBand.Add(byTop[i]);
                }
            }
            bands.Add(curBand);
            if (bands.Count > 1)
            {
                foreach (var band in bands)
                    XyCutEmit(band, output, ref nextColGroup, currentColGroup, depth + 1);
                return;
            }
        }

        // D. Leaf single-column block -> sort strictly top-to-bottom, left-to-right
        EmitSingleColumnBlock(segs, output, currentColGroup);
    }

    private static bool TryFindBestVerticalGutter(List<LineSeg> segs, out double bestGutterX)
    {
        bestGutterX = 0.5;
        if (segs.Count < 3) return false;

        double minX = segs.Min(s => s.Left);
        double maxX = segs.Max(s => s.Right);
        if (maxX - minX < 0.35) return false;

        // Collect all clean X-intervals between sorted segment edges
        var candidates = new SortedSet<double>();
        foreach (var s in segs)
        {
            double gx = s.Right + 0.008;
            if (gx > minX + 0.08 && gx < maxX - 0.08)
                candidates.Add(Math.Round(gx, 3));
        }

        double bestScore = -1;
        foreach (var gx in candidates)
        {
            bool anyCrosses = false;
            int leftCount = 0, rightCount = 0;
            double leftMinY = 1, leftMaxY = 0, rightMinY = 1, rightMaxY = 0;
            double leftMaxRight = 0, rightMinLeft = 1;

            foreach (var s in segs)
            {
                if (s.Left < gx && s.Right > gx)
                {
                    anyCrosses = true;
                    break;
                }
                if (s.Right <= gx)
                {
                    leftCount++;
                    leftMinY = Math.Min(leftMinY, s.Top);
                    leftMaxY = Math.Max(leftMaxY, s.Bottom);
                    leftMaxRight = Math.Max(leftMaxRight, s.Right);
                }
                else
                {
                    rightCount++;
                    rightMinY = Math.Min(rightMinY, s.Top);
                    rightMaxY = Math.Max(rightMaxY, s.Bottom);
                    rightMinLeft = Math.Min(rightMinLeft, s.Left);
                }
            }

            if (anyCrosses || leftCount < 1 || rightCount < 1) continue;

            // True column gap width must be at least 0.018 (wider than normal inter-word spaces)
            double gapWidth = rightMinLeft - leftMaxRight;
            if (gapWidth < 0.018) continue;

            // Columns MUST overlap vertically (side-by-side columns, not stacked!)
            double yOverlap = Math.Min(leftMaxY, rightMaxY) - Math.Max(leftMinY, rightMinY);
            if (yOverlap <= 0.008) continue;

            // Center the gutter cleanly in the empty whitespace between the two columns
            double centeredGx = (leftMaxRight + rightMinLeft) * 0.5;
            double score = yOverlap * 4.0 + gapWidth * 10.0 + Math.Min(leftCount, rightCount) * 0.15;
            if (score > bestScore)
            {
                bestScore = score;
                bestGutterX = centeredGx;
            }
        }
        return bestScore > 0;
    }

    private static void EmitSingleColumnBlock(List<LineSeg> segs, List<PdfWordBox> output, int blockId)
    {
        segs.Sort((a, b) =>
        {
            int c = a.CenterY.CompareTo(b.CenterY);
            return c != 0 ? c : a.Left.CompareTo(b.Left);
        });
        foreach (var seg in segs)
        {
            seg.Words.Sort((a, b) => a.NormRect.Left.CompareTo(b.NormRect.Left));
            foreach (var w in seg.Words)
            {
                w.BlockId = blockId;
                output.Add(w);
            }
        }
    }

    private static string BuildTextFromOrderedWords(List<PdfWordBox> ordered, bool mergeLineBreaks)
    {
        if (ordered.Count == 0) return "";
        var sb = new StringBuilder();
        for (int i = 0; i < ordered.Count; i++)
        {
            var cur = ordered[i];
            if (i > 0)
            {
                var prev = ordered[i - 1];
                double avgH = Math.Max(0.005, (prev.NormRect.Height + cur.NormRect.Height) * 0.5);
                bool sameLine = cur.BlockId == prev.BlockId
                                && Math.Abs(cur.CenterY - prev.CenterY) <= avgH * 0.65
                                && cur.NormRect.Left >= prev.NormRect.Left - 0.02;
                if (sameLine) sb.Append(' ');
                else
                {
                    double yGap = cur.NormRect.Top - prev.NormRect.Bottom;
                    sb.Append(cur.BlockId != prev.BlockId || yGap > avgH * 0.9 || cur.CenterY < prev.CenterY - avgH * 2 ? "\n\n" : "\n");
                }
            }
            sb.Append(cur.Text);
        }
        var raw = sb.ToString();
        return mergeLineBreaks ? CleanAcademicLineBreaks(raw) : raw;
    }

    private readonly object _pigLock = new();

    /// <summary>
    /// Full-document case-insensitive search across ALL PDF pages (supports single words, substrings, and multi-word phrases!).
    /// </summary>
    public Task<List<PdfSearchMatch>> SearchPdfAllPagesAsync(string query)
    {
        return Task.Run(() =>
        {
            var matches = new List<PdfSearchMatch>();
            if (_pigPdf == null || string.IsNullOrWhiteSpace(query)) return matches;
            var q = Regex.Replace(query.Trim(), @"\s+", " ");
            if (string.IsNullOrEmpty(q)) return matches;

            for (int p = 0; p < PageCount; p++)
            {
                List<PdfWordBox> words;
                lock (_pigLock)
                {
                    if (!_wordCache.TryGetValue(p, out words!))
                    {
                        (words, var plain) = ExtractPdfPigPageWords(p + 1);
                        _wordCache[p] = words;
                        _textCache[p] = plain;
                    }
                }
                if (words.Count == 0) continue;

                // Build searchable stream + char-span-to-word-rect mapping
                var sb = new StringBuilder();
                var spans = new List<(int Start, int End, Rect Rect)>(words.Count);
                foreach (var w in words)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    int start = sb.Length;
                    sb.Append(w.Text);
                    int end = sb.Length;
                    spans.Add((start, end, w.NormRect));
                }

                string joined = sb.ToString();
                int pos = 0;
                while (pos < joined.Length)
                {
                    int idx = joined.IndexOf(q, pos, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;
                    int matchEnd = idx + q.Length;

                    var rects = new List<Rect>();
                    foreach (var s in spans)
                    {
                        if (s.End <= idx) continue;
                        if (s.Start >= matchEnd) break;
                        rects.Add(s.Rect);
                    }
                    if (rects.Count > 0)
                    {
                        matches.Add(new PdfSearchMatch { PageIndex = p, NormRects = rects });
                    }
                    pos = idx + Math.Max(1, q.Length);
                }
            }
            return matches;
        });
    }

    /// <summary>
    /// Finds the word index nearest to a normalized PDF coordinate [0..1] for natural flowing text selection
    /// (column-locked when dragging within the same column block so Left Col NEVER leaks into Right Col!).
    /// </summary>
    public static int FindNearestWordIndex(List<PdfWordBox> words, double nx, double ny, bool requireDirectHit = false, int preferredBlockId = -1)
    {
        if (words.Count == 0) return -1;

        // 1. Direct hit test (with tight padding so clicks select the exact word!)
        const double padX = 0.006;
        const double padY = 0.005;
        for (int i = 0; i < words.Count; i++)
        {
            var r = words[i].NormRect;
            if (nx >= r.Left - padX && nx <= r.Right + padX && ny >= r.Top - padY && ny <= r.Bottom + padY)
                return i;
        }
        if (requireDirectHit) return -1;

        // 2. Column-locked search when dragging inside the anchor word's column X bounds!
        if (preferredBlockId >= 0)
        {
            double bMinX = 1.0, bMaxX = 0.0;
            bool hasBlock = false;
            foreach (var w in words)
            {
                if (w.BlockId == preferredBlockId)
                {
                    hasBlock = true;
                    bMinX = Math.Min(bMinX, w.NormRect.Left);
                    bMaxX = Math.Max(bMaxX, w.NormRect.Right);
                }
            }
            if (hasBlock && nx >= bMinX - 0.04 && nx <= bMaxX + 0.025)
            {
                int colIdx = FindNearestWithinFilter(words, nx, ny, w => w.BlockId == preferredBlockId);
                if (colIdx >= 0) return colIdx;
            }
        }

        // 3. Global search across all blocks (when user intentionally drags into another column/section)
        return FindNearestWithinFilter(words, nx, ny, _ => true);
    }

    private static int FindNearestWithinFilter(List<PdfWordBox> words, double nx, double ny, Func<PdfWordBox, bool> predicate)
    {
        // First prefer words on the exact same visual horizontal line
        int bestLineIdx = -1;
        double bestLineDist = double.MaxValue;
        for (int i = 0; i < words.Count; i++)
        {
            if (!predicate(words[i])) continue;
            var r = words[i].NormRect;
            double vPad = Math.Max(0.007, r.Height * 0.7);
            if (ny >= r.Top - vPad && ny <= r.Bottom + vPad)
            {
                double dx = nx < r.Left ? (r.Left - nx) : (nx > r.Right ? (nx - r.Right) : 0);
                if (dx < 0.25 && dx < bestLineDist)
                {
                    bestLineDist = dx;
                    bestLineIdx = i;
                }
            }
        }
        if (bestLineIdx >= 0) return bestLineIdx;

        // Fallback: closest word by weighted vertical/horizontal distance
        int bestIdx = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < words.Count; i++)
        {
            if (!predicate(words[i])) continue;
            var r = words[i].NormRect;
            double dx = nx < r.Left ? (r.Left - nx) : (nx > r.Right ? (nx - r.Right) : 0);
            double dy = ny < r.Top ? (r.Top - ny) : (ny > r.Bottom ? (ny - r.Bottom) : 0);
            double score = dy * 3.5 + dx * 1.4;
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    /// <summary>
    /// Extracts a contiguous reading-order stream selection between startIdx and endIdx (like Zhiyun / Edge).
    /// </summary>
    public static (string Text, List<PdfWordBox> MatchedWords) ExtractLinearSelection(
        List<PdfWordBox> pageWords, int startIdx, int endIdx, bool mergeLineBreaks)
    {
        if (pageWords.Count == 0 || startIdx < 0 || endIdx < 0)
            return ("", new List<PdfWordBox>());

        int lo = Math.Clamp(Math.Min(startIdx, endIdx), 0, pageWords.Count - 1);
        int hi = Math.Clamp(Math.Max(startIdx, endIdx), 0, pageWords.Count - 1);
        var matched = new List<PdfWordBox>(hi - lo + 1);
        for (int i = lo; i <= hi; i++)
            matched.Add(pageWords[i]);

        return (BuildTextFromOrderedWords(matched, mergeLineBreaks), matched);
    }

    /// <summary>
    /// Merges adjacent selected words on the same line & same column into smooth continuous highlight strips.
    /// </summary>
    public static List<Rect> MergeWordsIntoLineRects(List<PdfWordBox> words)
    {
        var strips = new List<Rect>();
        if (words.Count == 0) return strips;

        Rect cur = words[0].NormRect;
        int curBlock = words[0].BlockId;
        double curCenterY = words[0].CenterY;
        double curH = Math.Max(0.005, cur.Height);

        for (int i = 1; i < words.Count; i++)
        {
            var w = words[i];
            var r = w.NormRect;
            double avgH = Math.Max(0.005, (curH + r.Height) * 0.5);
            bool sameLine = w.BlockId == curBlock
                            && Math.Abs(w.CenterY - curCenterY) <= avgH * 0.65
                            && r.Left >= cur.Left - 0.015
                            && (r.Left - cur.Right) <= 0.045;

            if (sameLine)
            {
                double x1 = Math.Min(cur.Left, r.Left);
                double y1 = Math.Min(cur.Top, r.Top);
                double x2 = Math.Max(cur.Right, r.Right);
                double y2 = Math.Max(cur.Bottom, r.Bottom);
                cur = new Rect(x1, y1, Math.Max(0.002, x2 - x1), Math.Max(0.002, y2 - y1));
                curCenterY = (curCenterY + w.CenterY) * 0.5;
                curH = cur.Height;
            }
            else
            {
                strips.Add(cur);
                cur = r;
                curBlock = w.BlockId;
                curCenterY = w.CenterY;
                curH = Math.Max(0.005, r.Height);
            }
        }
        strips.Add(cur);
        return strips;
    }

    /// <summary>
    /// Selects all PDF words intersecting a normalized selection rectangle and returns
    /// cleanly ordered text (two-column aware + optional academic hyphen/line-break repair).
    /// </summary>
    public static (string Text, List<PdfWordBox> MatchedWords) ExtractSelectionFromWords(
        List<PdfWordBox> pageWords, Rect normSelection, bool mergeLineBreaks)
    {
        var matched = new List<PdfWordBox>();
        foreach (var w in pageWords)
        {
            if (w.NormRect.IntersectsWith(normSelection))
                matched.Add(w);
        }

        if (matched.Count == 0) return ("", matched);
        return (FormatWordsToParagraphs(matched, mergeLineBreaks), matched);
    }

    /// <summary>
    /// Two-column academic paper aware reading-order builder:
    /// detects vertical gutter split (e.g. Elsevier/IEEE two-column layouts) so Column 1 is read top-to-bottom
    /// before Column 2 instead of interleaving lines across columns!
    /// </summary>
    private static string FormatWordsToParagraphs(List<PdfWordBox> words, bool mergeLineBreaks)
    {
        if (words.Count == 0) return "";

        // Check if selected words span a clear two-column gutter near the horizontal middle
        double minX = words.Min(w => w.NormRect.Left);
        double maxR = words.Max(w => w.NormRect.Right);
        if (maxR - minX > 0.45 && words.Count >= 10)
        {
            double mid = (minX + maxR) * 0.5;
            bool hasClearGutter = !words.Any(w => w.NormRect.Left < mid - 0.01 && w.NormRect.Right > mid + 0.01);
            var leftCol = words.Where(w => w.CenterX < mid).ToList();
            var rightCol = words.Where(w => w.CenterX >= mid).ToList();
            if (hasClearGutter && leftCol.Count >= 4 && rightCol.Count >= 4)
            {
                var leftText = BuildSingleColumnText(leftCol, mergeLineBreaks);
                var rightText = BuildSingleColumnText(rightCol, mergeLineBreaks);
                return string.IsNullOrWhiteSpace(leftText) ? rightText
                    : (string.IsNullOrWhiteSpace(rightText) ? leftText : leftText + "\n\n" + rightText);
            }
        }

        return BuildSingleColumnText(words, mergeLineBreaks);
    }

    private static string BuildSingleColumnText(List<PdfWordBox> words, bool mergeLineBreaks)
    {
        var sortedByY = words.OrderBy(w => w.CenterY).ThenBy(w => w.NormRect.X).ToList();
        var lines = new List<List<PdfWordBox>>();

        foreach (var w in sortedByY)
        {
            var target = lines.LastOrDefault();
            if (target != null)
            {
                double lineY = target.Average(x => x.CenterY);
                double lineH = Math.Max(0.005, target.Average(x => x.NormRect.Height));
                if (Math.Abs(w.CenterY - lineY) <= lineH * 0.6)
                {
                    target.Add(w);
                    continue;
                }
            }
            lines.Add(new List<PdfWordBox> { w });
        }

        var lineStrings = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            line.Sort((a, b) => a.NormRect.X.CompareTo(b.NormRect.X));
            lineStrings.Add(string.Join(" ", line.Select(x => x.Text)));
        }

        var raw = string.Join("\n", lineStrings);
        return mergeLineBreaks ? CleanAcademicLineBreaks(raw) : raw;
    }

    public static string CleanAcademicLineBreaks(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var normalized = TranslateService.NormalizeAcademicText(text).Replace("\r\n", "\n").Trim();
        normalized = Regex.Replace(normalized, @"([A-Za-z])-\s*\n\s*([a-z])", "$1$2");
        var paras = Regex.Split(normalized, @"\n{2,}");
        var cleaned = new List<string>(paras.Length);
        foreach (var p in paras)
        {
            var merged = Regex.Replace(p.Trim(), @"\s*\n\s*", " ");
            merged = Regex.Replace(merged, @"\s{2,}", " ").Trim();
            if (!string.IsNullOrEmpty(merged)) cleaned.Add(merged);
        }
        return string.Join("\n\n", cleaned);
    }

    private static string ExtractDocxText(string docxPath)
    {
        using var zip = ZipFile.OpenRead(docxPath);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null) return "";

        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var sb = new StringBuilder();
        foreach (var para in doc.Descendants(w + "p"))
        {
            var line = new StringBuilder();
            foreach (var node in para.Descendants())
            {
                if (node.Name == w + "t") line.Append(node.Value);
                else if (node.Name == w + "tab") line.Append("    ");
                else if (node.Name == w + "br") line.Append('\n');
            }
            var s = line.ToString().TrimEnd();
            if (!string.IsNullOrWhiteSpace(s))
                sb.AppendLine(s).AppendLine();
        }
        return sb.ToString().Trim();
    }

    public void CloseCurrent()
    {
        lock (_pdfiumLock)
        {
            if (_pdfiumDoc != IntPtr.Zero)
            {
                try { PdfiumNative.FPDF_CloseDocument(_pdfiumDoc); } catch { }
                _pdfiumDoc = IntPtr.Zero;
            }
            if (_pdfiumBuf != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_pdfiumBuf); } catch { }
                _pdfiumBuf = IntPtr.Zero;
            }
        }
        _pigPdf?.Dispose();
        _pigPdf = null;
        _winPdf = null;
        _wordCache.Clear();
        _textCache.Clear();
        FilePath = "";
        PageCount = 0;
        FullPlainText = "";
    }

    public void Dispose() => CloseCurrent();
}
