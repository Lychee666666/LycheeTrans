using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace SnapTrans.Services;

public sealed class OcrOutput
{
    public string Text { get; set; } = "";
    public List<string> Paragraphs { get; set; } = new();
    public long ElapsedMs { get; set; }
    public bool IsChinese { get; set; }
}

public class OcrService
{
    private readonly Dictionary<string, OcrEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly OcrEngine? _enEngine;
    private readonly OcrEngine? _zhEngine;

    public OcrService()
    {
        try
        {
            foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
            {
                var eng = OcrEngine.TryCreateFromLanguage(lang);
                if (eng == null) continue;
                var prefix = lang.LanguageTag.Split('-')[0].ToLowerInvariant();
                if (!_engines.ContainsKey(prefix)) _engines[prefix] = eng;
                _engines[lang.LanguageTag.ToLowerInvariant()] = eng;
            }
        }
        catch { }

        _engines.TryGetValue("en", out _enEngine);
        _engines.TryGetValue("zh", out _zhEngine);
        if (_enEngine == null)
        {
            try { _enEngine = OcrEngine.TryCreateFromUserProfileLanguages(); } catch { }
        }
    }

    public async Task<OcrOutput> RecognizeAsync(Bitmap source, string sourceLangHint = "auto")
    {
        var sw = Stopwatch.StartNew();
        if (_enEngine == null && _zhEngine == null && _engines.Count == 0) return new OcrOutput();

        using var prepared = PrepareForOcr(source);
        using var softwareBitmap = await ToSoftwareBitmapAsync(prepared);

        OcrOutput best = new();
        var hint = (sourceLangHint ?? "auto").ToLowerInvariant();

        // Explicit language selected & installed on Windows (e.g. ja, ko, fr, de, ru, zh, en)
        if (hint != "auto" && _engines.TryGetValue(hint, out var hintedEngine))
        {
            var r = await hintedEngine.RecognizeAsync(softwareBitmap);
            bool isCjk = hint is "zh" or "ja" or "ko";
            best = OcrLayout.Build(r, cjk: isCjk);
            best.IsChinese = hint == "zh";
            sw.Stop();
            best.ElapsedMs = sw.ElapsedMilliseconds;
            return best;
        }

        if (_enEngine != null)
        {
            var r = await _enEngine.RecognizeAsync(softwareBitmap);
            best = OcrLayout.Build(r, cjk: false);
        }

        // Fall back to Chinese/CJK engine when English OCR looks like garbage (e.g. Chinese/Japanese/Korean)
        if (_zhEngine != null && (_enEngine == null || OcrLayout.LooksLikeGarbage(best.Text)))
        {
            var r2 = await _zhEngine.RecognizeAsync(softwareBitmap);
            var zh = OcrLayout.Build(r2, cjk: true);
            int cjkCount = zh.Text.Count(OcrLayout.IsCjk);
            if (cjkCount >= 2 || string.IsNullOrWhiteSpace(best.Text))
            {
                best = zh;
                best.IsChinese = cjkCount > 0;
            }
        }

        sw.Stop();
        best.ElapsedMs = sw.ElapsedMilliseconds;
        return best;
    }

    /// <summary>
    /// Upscales tiny UI text, inverts light-on-dark screenshots (dark themes) and keeps the image
    /// within the OCR engine's size limit. Windows OCR is far more accurate on dark-on-light text.
    /// </summary>
    private static Bitmap PrepareForOcr(Bitmap src)
    {
        double scale = 1.0;
        if (src.Height < 60) scale = 3.0;
        else if (src.Height < 120 || src.Width < 400) scale = 2.0;

        uint maxDim = 4096;
        try { maxDim = OcrEngine.MaxImageDimension; } catch { }
        double maxScale = Math.Min(maxDim / (double)Math.Max(1, src.Width), maxDim / (double)Math.Max(1, src.Height));
        scale = Math.Min(scale, maxScale);

        int w = Math.Max(1, (int)(src.Width * scale));
        int h = Math.Max(1, (int)(src.Height * scale));
        bool invert = IsDarkBackground(src);

        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = scale > 1.0 ? InterpolationMode.HighQualityBicubic : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;

        using var attrs = new ImageAttributes();
        if (invert)
        {
            var m = new ColorMatrix(new[]
            {
                new float[] { -1, 0, 0, 0, 0 },
                new float[] { 0, -1, 0, 0, 0 },
                new float[] { 0, 0, -1, 0, 0 },
                new float[] { 0, 0, 0, 1, 0 },
                new float[] { 1, 1, 1, 0, 1 }
            });
            attrs.SetColorMatrix(m);
        }
        g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
        return dst;
    }

    private static bool IsDarkBackground(Bitmap bmp)
    {
        try
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                var buffer = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);

                int stepX = Math.Max(1, bmp.Width / 48);
                int stepY = Math.Max(1, bmp.Height / 48);
                long sum = 0;
                int n = 0, darkCount = 0;
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    int row = y * stride;
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        int i = row + x * 4;
                        int lum = (buffer[i + 2] * 299 + buffer[i + 1] * 587 + buffer[i] * 114) / 1000;
                        sum += lum;
                        if (lum < 100) darkCount++;
                        n++;
                    }
                }
                if (n == 0) return false;
                // Dark theme = mostly dark pixels (text is a small fraction of the area).
                return darkCount > n * 0.55 && sum / n < 120;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
        catch
        {
            return false;
        }
    }

    private static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        var bytes = ms.ToArray();

        using var ras = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
    }
}

/// <summary>
/// Rebuilds a clean reading-order text layout from raw Windows OCR output:
/// - removes icon glyphs that OCR reports as separate junk lines or junk leading tokens
///   (the cause of "each icon takes one or two lines before the real text"),
/// - re-orders lines row by row (top to bottom, left to right), merging pieces of the same visual row,
/// - merges soft-wrapped lines into paragraphs so the translation stays aligned,
/// - fixes the spaces Windows OCR inserts between Chinese characters.
/// </summary>
internal static class OcrLayout
{
    private sealed class LWord
    {
        public string Text = "";
        public double X, Y, W, H;
        public double R => X + W;
    }

    private sealed class LLine
    {
        public int Order;
        public List<LWord> Words = new();
        public string Prefix = "";
        public double X, Y, R, B;
        public double H => B - Y;
        public double W => R - X;
        public double CenterY => (Y + B) / 2;

        public void Recalc()
        {
            X = Words.Min(w => w.X);
            Y = Words.Min(w => w.Y);
            R = Words.Max(w => w.R);
            B = Words.Max(w => w.Y + w.H);
        }
    }

    private sealed class LRow
    {
        public List<LLine> Lines = new();
        public string Text = "";
        public double X, Y, R, B;
        public double H => B - Y;
        public double W => R - X;
    }

    private static readonly HashSet<string> AllowedShortWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "i", "an", "am", "as", "at", "be", "by", "do", "go", "he", "if", "in", "is", "it", "me", "my",
        "no", "of", "ok", "on", "or", "so", "to", "up", "us", "we", "id", "ui", "ai", "pc", "tv", "vs", "hi", "ox"
    };

    private static readonly Regex ListMarkerRegex = new(@"^(\d{1,3}[.)、]|[•·◦▪●○■□▶►\-–—*])$", RegexOptions.Compiled);
    private static readonly Regex WordLikeRegex = new(@"^[\(\[""'“‘]?[A-Za-z][A-Za-z'’\-]*[.,:;!?\)\]""'”’]*$|^[\d.,:%$€£¥+\-/]+$", RegexOptions.Compiled);

    public static bool IsCjk(char c) =>
        (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0xAC00 && c <= 0xD7AF);

    private static bool IsCjkPunct(char c) => "，。！？；：、“”‘’（）《》【】…—·「」".IndexOf(c) >= 0;

    private static bool IsSymbolOnly(string s) => s.Length > 0 && !s.Any(char.IsLetterOrDigit);

    private static int AlnumCount(string s) => s.Count(char.IsLetterOrDigit);

    public static bool LooksLikeGarbage(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        var tokens = text.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;
        int good = tokens.Count(t => WordLikeRegex.IsMatch(t));
        return good < tokens.Length * 0.55;
    }

    public static OcrOutput Build(OcrResult result, bool cjk)
    {
        var lines = new List<LLine>();
        int order = 0;
        foreach (var ol in result.Lines)
        {
            var line = new LLine { Order = order++ };
            foreach (var ow in ol.Words)
            {
                var t = (ow.Text ?? "").Trim();
                if (t.Length == 0) continue;
                var r = ow.BoundingRect;
                line.Words.Add(new LWord { Text = t, X = r.X, Y = r.Y, W = r.Width, H = r.Height });
            }
            if (line.Words.Count == 0) continue;
            line.Words.Sort((a, b) => a.X.CompareTo(b.X));
            line.Recalc();
            lines.Add(line);
        }

        if (lines.Count == 0) return new OcrOutput();

        double medianH = Median(lines.Select(l => l.H));
        if (medianH <= 0) medianH = 12;

        // A. Clean junk tokens inside each line (icons glued to the start/end of a text line).
        foreach (var line in lines) CleanLineTokens(line, cjk);
        lines.RemoveAll(l => l.Words.Count == 0);
        foreach (var l in lines) l.Recalc();

        // B. Remove standalone icon lines (an icon that OCR reported as its own "line").
        RemoveIconLines(lines, cjk);
        if (lines.Count == 0) return new OcrOutput();

        // C. Group into visual rows and pick reading order.
        var rows = BuildRows(lines, medianH, cjk);

        // D. Merge soft-wrapped rows into paragraphs.
        var paragraphs = BuildParagraphs(rows, medianH, cjk);

        return new OcrOutput
        {
            Paragraphs = paragraphs,
            Text = string.Join("\n", paragraphs)
        };
    }

    private static bool IsJunkToken(string t)
    {
        if (IsSymbolOnly(t)) return true;
        if (AlnumCount(t) <= 2 && !AllowedShortWords.Contains(t.Trim('.', ',', ':', ';')) && !t.All(char.IsDigit))
        {
            // Single CJK char could be a real word in Chinese; only treat Latin/odd glyphs as junk.
            return !t.Any(IsCjk);
        }
        return false;
    }

    private static void CleanLineTokens(LLine line, bool cjk)
    {
        if (line.Words.Count == 0) return;
        double lineH = Median(line.Words.Select(w => w.H));

        // Leading junk (icons / list markers / bullets) separated from the text by a visible gap.
        for (int guard = 0; guard < 3 && line.Words.Count >= 2; guard++)
        {
            var w0 = line.Words[0];
            var w1 = line.Words[1];
            double gap = w1.X - w0.R;
            bool marker = ListMarkerRegex.IsMatch(w0.Text);
            bool junk = IsSymbolOnly(w0.Text) || (IsJunkToken(w0.Text) && gap > lineH * 0.6);
            bool digitsOnly = w0.Text.All(char.IsDigit) && gap > lineH * 1.2;

            if (marker)
            {
                line.Prefix = char.IsDigit(w0.Text[0]) ? w0.Text.TrimEnd('、') + " " : "• ";
                if (line.Prefix.EndsWith(". ") == false && char.IsDigit(w0.Text[0]) && !w0.Text.EndsWith(")"))
                    line.Prefix = w0.Text.TrimEnd('.', '、') + ". ";
                line.Words.RemoveAt(0);
            }
            else if (junk || digitsOnly)
            {
                line.Words.RemoveAt(0);
            }
            else
            {
                break;
            }
        }

        // Single-token line that is only a symbol (stray icon) -> drop entirely.
        if (line.Words.Count == 1 && IsSymbolOnly(line.Words[0].Text) && line.Prefix.Length == 0)
        {
            line.Words.Clear();
            return;
        }

        // Trailing symbol junk (chevrons ">", "›", "»" etc.) far away from the text.
        for (int guard = 0; guard < 2 && line.Words.Count >= 2; guard++)
        {
            var last = line.Words[^1];
            var prev = line.Words[^2];
            double gap = last.X - prev.R;
            if (IsSymbolOnly(last.Text) && gap > lineH * 1.2 && !".,;:!?)]}\"'…".Contains(last.Text[0]))
                line.Words.RemoveAt(line.Words.Count - 1);
            else
                break;
        }
    }

    private static string LineText(LLine line, bool cjk)
    {
        var sb = new StringBuilder(line.Prefix);
        for (int i = 0; i < line.Words.Count; i++)
        {
            var t = line.Words[i].Text;
            if (i > 0 && NeedsSpace(sb, t)) sb.Append(' ');
            sb.Append(t);
        }
        return sb.ToString().Trim();
    }

    private static bool NeedsSpace(StringBuilder sb, string next)
    {
        if (sb.Length == 0 || next.Length == 0) return false;
        char a = sb[^1];
        char b = next[0];
        if (char.IsWhiteSpace(a)) return false;
        if ((IsCjk(a) || IsCjkPunct(a)) && (IsCjk(b) || IsCjkPunct(b))) return false;
        if (IsCjkPunct(a) || IsCjkPunct(b)) return false;
        return true;
    }

    private static double VerticalOverlapRatio(double y1, double b1, double y2, double b2)
    {
        double overlap = Math.Min(b1, b2) - Math.Max(y1, y2);
        double minH = Math.Min(b1 - y1, b2 - y2);
        if (minH <= 0) return 0;
        return overlap / minH;
    }

    private static void RemoveIconLines(List<LLine> lines, bool cjk)
    {
        var remove = new HashSet<LLine>();
        foreach (var l in lines)
        {
            var text = LineText(l, cjk);
            bool symbolOnly = IsSymbolOnly(text);
            bool tinyJunk = symbolOnly || (l.Words.Count == 1 && IsJunkToken(l.Words[0].Text));
            if (!tinyJunk) continue;

            if (symbolOnly)
            {
                remove.Add(l);
                continue;
            }

            // A short junk token sitting just left/right of a real text line on the same row is an icon.
            double maxGap = Math.Max(l.H, 10) * 6;
            bool hasNeighbour = lines.Any(o =>
                o != l &&
                !ReferenceEquals(o, l) &&
                VerticalOverlapRatio(l.Y, l.B, o.Y, o.B) >= 0.45 &&
                ((o.X >= l.X + l.W * 0.5 && o.X - l.R <= maxGap) || (o.R <= l.R - l.W * 0.5 && l.X - o.R <= maxGap)) &&
                AlnumCount(LineText(o, cjk)) >= 3);

            if (hasNeighbour) remove.Add(l);
        }
        lines.RemoveAll(remove.Contains);
    }

    private static List<LRow> BuildRows(List<LLine> lines, double medianH, bool cjk)
    {
        // Detect multi-column prose (two article columns side by side) -> keep OCR's own column order.
        var sorted = lines.OrderBy(l => l.CenterY).ToList();
        var rowGroups = new List<List<LLine>>();
        foreach (var l in sorted)
        {
            var target = rowGroups.LastOrDefault();
            if (target != null)
            {
                double ty = target.Min(x => x.Y), tb = target.Max(x => x.B);
                if (VerticalOverlapRatio(ty, tb, l.Y, l.B) >= 0.5)
                {
                    target.Add(l);
                    continue;
                }
            }
            rowGroups.Add(new List<LLine> { l });
        }

        var multi = rowGroups.Where(g => g.Count >= 2).ToList();
        int proseMulti = multi.Count(g => g.All(x => x.Words.Count >= 4 && x.W > medianH * 8));
        bool columnMode = proseMulti >= 2 && proseMulti >= multi.Count * 0.5;

        var rows = new List<LRow>();
        if (columnMode)
        {
            foreach (var l in lines.OrderBy(x => x.Order))
            {
                rows.Add(new LRow { Lines = { l }, Text = LineText(l, cjk), X = l.X, Y = l.Y, R = l.R, B = l.B });
            }
            return rows;
        }

        foreach (var g in rowGroups)
        {
            g.Sort((a, b) => a.X.CompareTo(b.X));
            var sb = new StringBuilder();
            for (int i = 0; i < g.Count; i++)
            {
                var t = LineText(g[i], cjk);
                if (t.Length == 0) continue;
                if (sb.Length > 0)
                {
                    double gap = g[i].X - g[i - 1].R;
                    if (gap > medianH * 2.5) sb.Append("    ");
                    else if (NeedsSpace(sb, t)) sb.Append(' ');
                }
                sb.Append(t);
            }
            var text = sb.ToString().Trim();
            if (text.Length == 0) continue;
            rows.Add(new LRow
            {
                Lines = g,
                Text = text,
                X = g.Min(x => x.X),
                Y = g.Min(x => x.Y),
                R = g.Max(x => x.R),
                B = g.Max(x => x.B)
            });
        }
        return rows;
    }

    private static List<string> BuildParagraphs(List<LRow> rows, double medianH, bool cjk)
    {
        var result = new List<string>();
        if (rows.Count == 0) return result;

        double maxW = rows.Max(r => r.W);
        var current = new StringBuilder(rows[0].Text);
        var prev = rows[0];

        for (int i = 1; i < rows.Count; i++)
        {
            var row = rows[i];
            string prevText = current.ToString();
            char last = prevText.Length > 0 ? prevText[^1] : ' ';
            char first = row.Text.Length > 0 ? row.Text[0] : ' ';

            double vGap = row.Y - prev.B;
            bool closeVertically = vGap < Math.Max(prev.H, row.H) * 0.9;
            bool sameIndent = Math.Abs(row.X - prev.X) < medianH * 1.5;
            bool prevIsWide = prev.W >= maxW * 0.6;
            bool prevEndsSentence = ".!?:。！？：;；".IndexOf(last) >= 0;
            bool rowIsListItem = Regex.IsMatch(row.Text, @"^(\d{1,3}[.)、]\s|•\s)");
            bool singleLine = row.Lines.Count == 1 && prev.Lines.Count == 1;

            bool merge;
            if (cjk && (IsCjk(last) || IsCjk(first)))
            {
                merge = singleLine && closeVertically && sameIndent && prev.W >= maxW * 0.85 && !prevEndsSentence && !rowIsListItem;
            }
            else
            {
                bool continues = char.IsLower(first) || last == ',' || last == '-' || (char.IsLetter(last) && char.IsLower(first));
                merge = singleLine && closeVertically && sameIndent && prevIsWide && !prevEndsSentence && !rowIsListItem && continues;
            }

            if (merge)
            {
                if (last == '-' && char.IsLower(first))
                {
                    current.Append(row.Text);
                }
                else
                {
                    if (NeedsSpace(current, row.Text)) current.Append(' ');
                    current.Append(row.Text);
                }
            }
            else
            {
                result.Add(current.ToString().Trim());
                current.Clear();
                current.Append(row.Text);
            }
            prev = row;
        }
        result.Add(current.ToString().Trim());
        return result.Where(p => p.Length > 0).ToList();
    }

    private static double Median(IEnumerable<double> values)
    {
        var arr = values.Where(v => v > 0).OrderBy(v => v).ToArray();
        if (arr.Length == 0) return 0;
        return arr.Length % 2 == 1 ? arr[arr.Length / 2] : (arr[arr.Length / 2 - 1] + arr[arr.Length / 2]) / 2;
    }
}
