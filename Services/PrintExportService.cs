using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using SnapTrans.Models;

namespace SnapTrans.Services;

public enum PrintSheetMode
{
    BilingualTwoColumn, // 中英对照双栏背诵版
    SelfTestBlank,      // 遮挡中文自测默写版
    WithContext         // 带上下文例句精读版
}

public static class PrintExportService
{
    public static string ExportPrintableHtml(IEnumerable<VocabItem> items, PrintSheetMode mode, string title = "LycheeTrans 生词背诵表")
    {
        var list = items.ToList();
        var sb = new StringBuilder();

        string modeLabel = mode switch
        {
            PrintSheetMode.BilingualTwoColumn => "中英对照背诵版",
            PrintSheetMode.SelfTestBlank => "遮挡中文自测版",
            PrintSheetMode.WithContext => "例句精读背诵版",
            _ => "背诵版"
        };

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"UTF-8\">");
        sb.AppendLine($"<title>{WebUtility.HtmlEncode(title)} - {modeLabel}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine(@"
@page { size: A4; margin: 14mm 12mm; }
* { box-sizing: border-box; }
body { font-family: 'Microsoft YaHei', 'Segoe UI', sans-serif; color: #1f2937; margin: 0; padding: 20px; background: #f3f4f6; }
.sheet { max-width: 820px; margin: 0 auto; background: #fff; padding: 26px 30px; border-radius: 10px; box-shadow: 0 4px 20px rgba(0,0,0,.08); }
.toolbar { max-width: 820px; margin: 0 auto 14px; display: flex; justify-content: space-between; align-items: center; }
.btn { background: #2563eb; color: #fff; border: none; padding: 9px 18px; border-radius: 8px; font-size: 14px; cursor: pointer; font-weight: 600; }
.btn:hover { background: #1d4ed8; }
header { display: flex; justify-content: space-between; align-items: baseline; border-bottom: 2px solid #111827; padding-bottom: 8px; margin-bottom: 16px; }
header h1 { margin: 0; font-size: 20px; }
header .meta { font-size: 12px; color: #6b7280; }
.grid { display: grid; grid-template-columns: 1fr 1fr; gap: 10px 18px; }
.grid.single { grid-template-columns: 1fr; }
.card { border-bottom: 1px dashed #d1d5db; padding: 6px 2px 8px; break-inside: avoid; }
.row1 { display: flex; align-items: baseline; gap: 6px; flex-wrap: wrap; }
.chk { display: inline-block; width: 13px; height: 13px; border: 1.5px solid #6b7280; border-radius: 3px; margin-right: 3px; vertical-align: middle; }
.word { font-size: 15px; font-weight: 700; color: #111827; }
.phonetic { font-size: 12px; color: #6b7280; font-family: 'Segoe UI', sans-serif; }
.tag { font-size: 10px; background: #eef2ff; color: #4338ca; padding: 1px 6px; border-radius: 4px; }
.trans { font-size: 13px; color: #374151; margin-top: 3px; line-height: 1.45; }
.blank { border-bottom: 1px solid #9ca3af; height: 22px; margin-top: 4px; }
.ctx { font-size: 11.5px; color: #6b7280; margin-top: 4px; background: #f9fafb; padding: 4px 8px; border-left: 3px solid #93c5fd; }
@media print {
  body { background: #fff; padding: 0; }
  .toolbar { display: none !important; }
  .sheet { box-shadow: none; padding: 0; max-width: none; border-radius: 0; }
}
");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<div class=\"toolbar\">");
        sb.AppendLine($"  <span style=\"color:#4b5563;font-size:13px;\">已排版 {list.Count} 个单词（A4 纸张自适应，支持直接打印或另存为 PDF）</span>");
        sb.AppendLine("  <button class=\"btn\" onclick=\"window.print()\">🖨️ 立即打印 / 另存为 PDF</button>");
        sb.AppendLine("</div>");
        sb.AppendLine("<div class=\"sheet\">");
        sb.AppendLine($"<header><h1>{WebUtility.HtmlEncode(title)} · {modeLabel}</h1><div class=\"meta\">共 {list.Count} 词 · 生成于 {DateTime.Now:yyyy-MM-dd HH:mm}</div></header>");
        sb.AppendLine(mode == PrintSheetMode.WithContext ? "<div class=\"grid single\">" : "<div class=\"grid\">");

        int idx = 1;
        foreach (var item in list)
        {
            sb.AppendLine("<div class=\"card\">");
            sb.AppendLine("  <div class=\"row1\">");
            sb.AppendLine($"    <span class=\"chk\"></span><span style=\"font-size:11px;color:#9ca3af;\">{idx}.</span>");
            sb.AppendLine($"    <span class=\"word\">{WebUtility.HtmlEncode(item.Word)}</span>");
            if (!string.IsNullOrWhiteSpace(item.Phonetic))
                sb.AppendLine($"    <span class=\"phonetic\">{WebUtility.HtmlEncode(item.Phonetic)}</span>");
            if (!string.IsNullOrWhiteSpace(item.Tag))
                sb.AppendLine($"    <span class=\"tag\">{WebUtility.HtmlEncode(item.Tag)}</span>");
            sb.AppendLine("  </div>");

            if (mode == PrintSheetMode.SelfTestBlank)
            {
                sb.AppendLine("  <div class=\"blank\"></div>");
            }
            else
            {
                sb.AppendLine($"  <div class=\"trans\">{WebUtility.HtmlEncode(item.Translation).Replace("\n", "；")}</div>");
                if (!string.IsNullOrWhiteSpace(item.PhrasesSummary))
                {
                    sb.AppendLine($"  <div style=\"font-size:11.5px;color:#1d4ed8;margin-top:3px;\">短语：{WebUtility.HtmlEncode(item.PhrasesSummary)}</div>");
                }
            }

            if (mode == PrintSheetMode.WithContext && !string.IsNullOrWhiteSpace(item.Context))
            {
                sb.AppendLine($"  <div class=\"ctx\">例句/出处：{WebUtility.HtmlEncode(item.Context)}</div>");
            }

            sb.AppendLine("</div>");
            idx++;
        }

        sb.AppendLine("</div></div></body></html>");

        var outDir = Path.Combine(SettingsService.DataDir, "exports");
        Directory.CreateDirectory(outDir);
        var outFile = Path.Combine(outDir, $"vocab_sheet_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        File.WriteAllText(outFile, sb.ToString(), Encoding.UTF8);

        Process.Start(new ProcessStartInfo(outFile) { UseShellExecute = true });
        return outFile;
    }
}
