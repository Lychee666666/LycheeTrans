using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace SnapTrans.Services;

/// <summary>
/// Real PDF page manipulation powered by PDFsharp (Rotate, Delete, Extract, Split, Insert Blank/PDF, Replace, Crop).
/// Uses atomic temp-file writes so source files are never corrupted.
/// </summary>
public static class PdfPageEditService
{
    private static PdfDocument OpenForModifyViaMemory(string pdfPath)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        var ms = new MemoryStream(bytes);
        return PdfReader.Open(ms, PdfDocumentOpenMode.Modify);
    }

    private static PdfDocument OpenForImportViaMemory(string pdfPath)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        var ms = new MemoryStream(bytes);
        return PdfReader.Open(ms, PdfDocumentOpenMode.Import);
    }

    private static void AtomicSave(PdfDocument doc, string targetPath)
    {
        var tmp = targetPath + ".lycheetmp";
        doc.Save(tmp);
        File.Copy(tmp, targetPath, overwrite: true);
        try { File.Delete(tmp); } catch { }
    }

    public static (bool Ok, string Message) RotatePages(string pdfPath, IReadOnlyList<int> pageIndices, int deltaDegrees)
    {
        try
        {
            using var doc = OpenForModifyViaMemory(pdfPath);
            int count = 0;
            foreach (var idx in pageIndices.Distinct())
            {
                if (idx >= 0 && idx < doc.PageCount)
                {
                    var p = doc.Pages[idx];
                    p.Rotate = ((p.Rotate + deltaDegrees) % 360 + 360) % 360;
                    count++;
                }
            }
            if (count == 0) return (false, "未选中有效页面");
            AtomicSave(doc, pdfPath);
            return (true, $"已将 {count} 页{(deltaDegrees > 0 ? "向右" : "向左")}旋转 90° 并保存");
        }
        catch (Exception ex)
        {
            return (false, $"旋转页面失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) DeletePages(string pdfPath, IReadOnlyList<int> pageIndices)
    {
        try
        {
            using var doc = OpenForModifyViaMemory(pdfPath);
            var valid = pageIndices.Distinct().Where(i => i >= 0 && i < doc.PageCount).OrderByDescending(i => i).ToList();
            if (valid.Count == 0) return (false, "未选中有效页面");
            if (valid.Count >= doc.PageCount) return (false, "不能删除文档的全部页面，至少需要保留 1 页");

            foreach (var idx in valid)
                doc.Pages.RemoveAt(idx);

            AtomicSave(doc, pdfPath);
            return (true, $"已删除 {valid.Count} 页，当前剩余 {doc.PageCount} 页");
        }
        catch (Exception ex)
        {
            return (false, $"删除页面失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) ExtractPages(string pdfPath, IReadOnlyList<int> pageIndices, string destPdfPath)
    {
        try
        {
            using var src = OpenForImportViaMemory(pdfPath);
            using var outDoc = new PdfDocument();
            var valid = pageIndices.Distinct().Where(i => i >= 0 && i < src.PageCount).OrderBy(i => i).ToList();
            if (valid.Count == 0) return (false, "未选中有效页面");

            foreach (var idx in valid)
                outDoc.AddPage(src.Pages[idx]);

            outDoc.Save(destPdfPath);
            return (true, $"已成功提取 {valid.Count} 页到：{Path.GetFileName(destPdfPath)}");
        }
        catch (Exception ex)
        {
            return (false, $"提取页面失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) SplitPdfByChunkSize(string pdfPath, int pagesPerFile, string destFolder)
    {
        try
        {
            Directory.CreateDirectory(destFolder);
            using var src = OpenForImportViaMemory(pdfPath);
            string baseName = Path.GetFileNameWithoutExtension(pdfPath);
            pagesPerFile = Math.Clamp(pagesPerFile, 1, Math.Max(1, src.PageCount));

            int part = 0;
            for (int start = 0; start < src.PageCount; start += pagesPerFile)
            {
                part++;
                int end = Math.Min(src.PageCount, start + pagesPerFile);
                using var outDoc = new PdfDocument();
                for (int i = start; i < end; i++)
                    outDoc.AddPage(src.Pages[i]);
                var outPath = Path.Combine(destFolder, $"{baseName}_part{part}_p{start + 1}-{end}.pdf");
                outDoc.Save(outPath);
            }
            return (true, $"已将 {src.PageCount} 页拆分为 {part} 个 PDF 文件（保存至 {destFolder}）");
        }
        catch (Exception ex)
        {
            return (false, $"拆分 PDF 失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) SplitPdfAtPage(string pdfPath, int splitAfterZeroBased, string destFolder)
    {
        try
        {
            Directory.CreateDirectory(destFolder);
            using var src = OpenForImportViaMemory(pdfPath);
            if (src.PageCount < 2) return (false, "文档只有 1 页，无法拆分");
            int splitPoint = Math.Clamp(splitAfterZeroBased + 1, 1, src.PageCount - 1);
            string baseName = Path.GetFileNameWithoutExtension(pdfPath);

            using (var doc1 = new PdfDocument())
            {
                for (int i = 0; i < splitPoint; i++) doc1.AddPage(src.Pages[i]);
                doc1.Save(Path.Combine(destFolder, $"{baseName}_前半部分_p1-{splitPoint}.pdf"));
            }
            using (var doc2 = new PdfDocument())
            {
                for (int i = splitPoint; i < src.PageCount; i++) doc2.AddPage(src.Pages[i]);
                doc2.Save(Path.Combine(destFolder, $"{baseName}_后半部分_p{splitPoint + 1}-{src.PageCount}.pdf"));
            }
            return (true, $"已从第 {splitPoint} 页后拆分为 2 个 PDF（p1-{splitPoint} 与 p{splitPoint + 1}-{src.PageCount}）");
        }
        catch (Exception ex)
        {
            return (false, $"拆分 PDF 失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) InsertBlankPage(string pdfPath, int insertAfterIndex)
    {
        try
        {
            using var doc = OpenForModifyViaMemory(pdfPath);
            int refIdx = Math.Clamp(insertAfterIndex, 0, Math.Max(0, doc.PageCount - 1));
            int insertPos = Math.Clamp(insertAfterIndex + 1, 0, doc.PageCount);
            var blank = doc.Pages.Insert(insertPos);
            if (doc.PageCount > 1)
            {
                var refPage = doc.Pages[refIdx];
                blank.Width = refPage.Width;
                blank.Height = refPage.Height;
            }
            AtomicSave(doc, pdfPath);
            return (true, $"已在第 {insertPos} 页后插入空白页（共 {doc.PageCount} 页）");
        }
        catch (Exception ex)
        {
            return (false, $"插入空白页失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) InsertPagesFromPdf(string pdfPath, int insertAfterIndex, string sourcePdfPath)
    {
        try
        {
            using var doc = OpenForModifyViaMemory(pdfPath);
            using var src = OpenForImportViaMemory(sourcePdfPath);
            int insertPos = Math.Clamp(insertAfterIndex + 1, 0, doc.PageCount);
            for (int i = 0; i < src.PageCount; i++)
            {
                doc.Pages.Insert(insertPos + i, src.Pages[i]);
            }
            AtomicSave(doc, pdfPath);
            return (true, $"已从「{Path.GetFileName(sourcePdfPath)}」插入 {src.PageCount} 页（当前共 {doc.PageCount} 页）");
        }
        catch (Exception ex)
        {
            return (false, $"插入 PDF 页面失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) ReplacePagesFromPdf(string pdfPath, IReadOnlyList<int> pageIndices, string sourcePdfPath)
    {
        try
        {
            using var doc = OpenForModifyViaMemory(pdfPath);
            using var src = OpenForImportViaMemory(sourcePdfPath);
            if (src.PageCount == 0) return (false, "用于替换的 PDF 没有页面");

            var valid = pageIndices.Distinct().Where(i => i >= 0 && i < doc.PageCount).OrderBy(i => i).ToList();
            if (valid.Count == 0) return (false, "未选中要替换的页面");

            int insertAt = valid[0];
            foreach (var idx in valid.OrderByDescending(i => i))
                doc.Pages.RemoveAt(idx);

            for (int i = 0; i < src.PageCount; i++)
                doc.Pages.Insert(insertAt + i, src.Pages[i]);

            AtomicSave(doc, pdfPath);
            return (true, $"已将选中的 {valid.Count} 页替换为「{Path.GetFileName(sourcePdfPath)}」的 {src.PageCount} 页");
        }
        catch (Exception ex)
        {
            return (false, $"替换页面失败：{ex.Message}");
        }
    }

    public static (bool Ok, string Message) CropPages(string pdfPath, IReadOnlyList<int> pageIndices, double leftPct, double topPct, double rightPct, double bottomPct)
    {
        try
        {
            using var doc = OpenForModifyViaMemory(pdfPath);
            int count = 0;
            foreach (var idx in pageIndices.Distinct())
            {
                if (idx < 0 || idx >= doc.PageCount) continue;
                var page = doc.Pages[idx];
                var box = page.CropBox.IsZero ? page.MediaBox : page.CropBox;
                double w = box.Width;
                double h = box.Height;
                double x1 = box.X1 + w * Math.Clamp(leftPct, 0, 0.4);
                double x2 = box.X2 - w * Math.Clamp(rightPct, 0, 0.4);
                // PDF Y axis grows upward: Y1 is bottom, Y2 is top
                double y1 = box.Y1 + h * Math.Clamp(bottomPct, 0, 0.4);
                double y2 = box.Y2 - h * Math.Clamp(topPct, 0, 0.4);
                if (x2 - x1 > 40 && y2 - y1 > 40)
                {
                    page.CropBox = new PdfRectangle(new PdfSharp.Drawing.XPoint(x1, y1), new PdfSharp.Drawing.XPoint(x2, y2));
                    count++;
                }
            }
            if (count == 0) return (false, "未选中有效页面或裁剪区域过小");
            AtomicSave(doc, pdfPath);
            return (true, $"已成功裁剪 {count} 页白边并保存");
        }
        catch (Exception ex)
        {
            return (false, $"裁剪页面失败：{ex.Message}");
        }
    }
}
