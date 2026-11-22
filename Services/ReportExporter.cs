using System.IO;
using System.Net;
using System.Text;
using DiskClean.Models;

namespace DiskClean.Services;

public sealed record ReportFiles(string CsvPath, string HtmlPath);

public static class ReportExporter
{
    public static ReportFiles Export(
        ScanResult result,
        IReadOnlyList<CleanupTarget> selection,
        string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var csv = Path.Combine(outputDir, $"DiskClean_{stamp}.csv");
        var html = Path.Combine(outputDir, $"DiskClean_{stamp}.html");

        WriteCsv(csv, result, selection);
        WriteHtml(html, result, selection);
        return new ReportFiles(csv, html);
    }

    private static void WriteCsv(string path, ScanResult r, IReadOnlyList<CleanupTarget> selection)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("区段,名称/路径,大小(字节),大小,文件数,修改时间,类别,保护状态");
        writer.WriteLine($"摘要,扫描根目录,{r.TotalBytes},{FormatHelper.FormatBytes(r.TotalBytes)},{r.Files.Count},,,{CsvCell(r.RootPath)}");
        writer.WriteLine($"摘要,目录数,,,{r.DirectoryCount},,,");
        writer.WriteLine($"摘要,不可访问项,,,{r.ErrorCount},,,");
        writer.WriteLine($"摘要,受保护文件,{r.ProtectedBytes},{FormatHelper.FormatBytes(r.ProtectedBytes)},{r.ProtectedCount},,,");
        writer.WriteLine($"摘要,重复文件可释放,{r.DuplicateWastedBytes},{FormatHelper.FormatBytes(r.DuplicateWastedBytes)},{r.Duplicates.Count},,,");
        writer.WriteLine($"摘要,耗时,,,,{r.Elapsed.TotalSeconds:F1}s,,");
        writer.WriteLine();

        writer.WriteLine("目录占用,路径,大小(字节),大小,文件数,,,");
        foreach (var d in r.Directories)
            writer.WriteLine($"目录占用,{CsvCell(d.DisplayName)},{d.Size},{d.SizeText},{d.FileCount},,,");
        writer.WriteLine();

        writer.WriteLine("类型分布,扩展名,大小(字节),大小,文件数,,,");
        foreach (var e in r.Extensions)
            writer.WriteLine($"类型分布,{CsvCell(e.Extension)},{e.Size},{e.SizeText},{e.FileCount},,,");
        writer.WriteLine();

        writer.WriteLine("大文件,路径,大小(字节),大小,,修改时间,类别,保护状态");
        foreach (var f in r.Files.OrderByDescending(f => f.Size).Take(200))
            writer.WriteLine($"大文件,{CsvCell(f.FullPath)},{f.Size},{FormatHelper.FormatBytes(f.Size)}," +
                             $",{FormatHelper.FormatDate(f.LastWriteTimeUtc)},{CsvCell(f.Category)},{CsvCell(f.ProtectionReason ?? "可清理")}");
        writer.WriteLine();

        writer.WriteLine("重复文件组,路径,大小(字节),大小,,组大小,类别,校验");
        foreach (var g in r.Duplicates.Take(100))
        foreach (var f in g.Files)
            writer.WriteLine($"重复文件组,{CsvCell(f.FullPath)},{g.Size},{g.SizeText}," +
                             $",{g.Files.Count},{CsvCell(f.Category)},{(g.IsVerified ? "SHA256 已校验" : "疑似，未全量校验")}");
        writer.WriteLine();

        writer.WriteLine("清理清单,路径,大小(字节),大小,,修改时间,类别,保护状态");
        foreach (var t in selection)
            writer.WriteLine($"清理清单,{CsvCell(t.FullPath)},{t.Size},{FormatHelper.FormatBytes(t.Size)}," +
                             $",,{CsvCell(t.Reason)},待确认");
    }

    private static string CsvCell(string? value)
    {
        var v = value ?? "";
        return v.Contains(',') || v.Contains('"') || v.Contains('\n')
            ? "\"" + v.Replace("\"", "\"\"") + "\""
            : v;
    }

    private static void WriteHtml(string path, ScanResult r, IReadOnlyList<CleanupTarget> selection)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.AppendLine("<title>DiskClean 磁盘分析报告</title><style>");
        sb.AppendLine("""
            :root{color-scheme:dark}*{box-sizing:border-box}
            body{margin:0;padding:32px;background:#0b1120;color:#e6edf7;font:14px/1.6 "Segoe UI","Microsoft YaHei",sans-serif}
            h1{margin:0 0 4px;font-size:26px;background:linear-gradient(90deg,#38bdf8,#a78bfa);-webkit-background-clip:text;background-clip:text;color:transparent}
            h2{font-size:17px;margin:32px 0 12px;color:#7dd3fc;border-left:3px solid #38bdf8;padding-left:10px}
            .sub{color:#94a3b8;margin-bottom:24px}
            .cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:14px}
            .card{background:#131f35;border:1px solid #22304b;border-radius:12px;padding:16px}
            .card .k{color:#94a3b8;font-size:12px}.card .v{font-size:22px;font-weight:600;margin-top:6px}
            table{width:100%;border-collapse:collapse;background:#111c30;border-radius:10px;overflow:hidden}
            th,td{padding:9px 12px;text-align:left;border-bottom:1px solid #1e2b44;font-size:13px}
            th{background:#182742;color:#93c5fd;font-weight:600}td.num{text-align:right;white-space:nowrap}
            .path{font-family:Consolas,monospace;color:#cbd5e1;word-break:break-all}
            .bar{height:7px;background:#1e293b;border-radius:4px;overflow:hidden;margin-top:5px}
            .bar>i{display:block;height:100%;background:linear-gradient(90deg,#38bdf8,#8b5cf6)}
            .warn{background:#3b1720;border:1px solid #7f1d1d;color:#fecaca;padding:14px;border-radius:10px;margin:18px 0}
            code{background:#1e293b;padding:2px 6px;border-radius:4px;color:#a5b4fc}
            footer{margin-top:36px;color:#64748b;font-size:12px}
            """);
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>DiskClean · 磁盘空间分析报告</h1>");
        sb.AppendLine($"<div class=\"sub\">扫描目录 <code>{H(r.RootPath)}</code> · 生成时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss} · 耗时 {r.Elapsed.TotalSeconds:F1}s</div>");

        sb.AppendLine("<div class=\"cards\">");
        Card(sb, "扫描文件数", r.Files.Count.ToString("N0"));
        Card(sb, "总占用", FormatHelper.FormatBytes(r.TotalBytes));
        Card(sb, "目录数", r.DirectoryCount.ToString("N0"));
        Card(sb, "受保护文件", $"{r.ProtectedCount:N0} / {FormatHelper.FormatBytes(r.ProtectedBytes)}");
        Card(sb, "重复文件可释放", FormatHelper.FormatBytes(r.DuplicateWastedBytes));
        Card(sb, "清单待清理", $"{selection.Count:N0} / {FormatHelper.FormatBytes(selection.Sum(s => s.Size))}");
        sb.AppendLine("</div>");

        sb.AppendLine("<div class=\"warn\"><strong>安全说明：</strong>本报告仅为只读分析结果，未删除任何文件。" +
                      "桌面 / 文档 / 下载 / 图片、AppData、配置与凭据目录、系统文件、符号链接及近期活跃文件均已标记为受保护，禁止纳入清理。" +
                      "清理默认移入回收站（可还原，但需清空回收站才释放空间）；也可显式开启「直接删除」模式永久删除，" +
                      "该模式不可恢复且需输入专用确认词。每批最多 10 个文件，逐文件校验。" +
                      "重复检测默认跳过小于 4KB 的碎片文件（清理收益远低于读取成本），可在配置栏设为 0 全量检测。</div>");

        sb.AppendLine("<h2>目录占用 Top 30</h2><table><tr><th>目录</th><th>大小</th><th>占比</th><th>文件数</th></tr>");
        foreach (var d in r.Directories.Take(30))
            sb.AppendLine($"<tr><td class=\"path\">{H(d.DisplayName)}</td><td class=\"num\">{d.SizeText}</td>" +
                          $"<td style=\"width:180px\">{d.RatioPercent}%<div class=\"bar\"><i style=\"width:{Math.Min(100, d.RatioPercent):F1}%\"></i></div></td>" +
                          $"<td class=\"num\">{d.FileCountText}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>文件类型分布 Top 20</h2><table><tr><th>扩展名</th><th>大小</th><th>占比</th><th>文件数</th></tr>");
        foreach (var e in r.Extensions.Take(20))
            sb.AppendLine($"<tr><td>{H(e.Extension)}</td><td class=\"num\">{e.SizeText}</td>" +
                          $"<td style=\"width:180px\">{e.RatioPercent}%<div class=\"bar\"><i style=\"width:{Math.Min(100, e.RatioPercent):F1}%\"></i></div></td>" +
                          $"<td class=\"num\">{e.FileCountText}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>最大文件 Top 30</h2><table><tr><th>路径</th><th>大小</th><th>修改时间</th><th>保护状态</th></tr>");
        foreach (var f in r.Files.OrderByDescending(f => f.Size).Take(30))
            sb.AppendLine($"<tr><td class=\"path\">{H(f.FullPath)}</td><td class=\"num\">{FormatHelper.FormatBytes(f.Size)}</td>" +
                          $"<td class=\"num\">{FormatHelper.FormatDate(f.LastWriteTimeUtc)}</td><td>{H(f.ProtectionReason ?? "可清理")}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>重复文件组 Top 30</h2><table><tr><th>单文件大小</th><th>副本数</th><th>可释放</th><th>校验</th></tr>");
        foreach (var g in r.Duplicates.Take(30))
            sb.AppendLine($"<tr><td class=\"num\">{g.SizeText}</td><td class=\"num\">{g.Files.Count}</td>" +
                          $"<td class=\"num\">{g.WastedText}</td><td>{(g.IsVerified ? "SHA256" : "疑似（未全量校验）")}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<h2>当前清理清单</h2><table><tr><th>路径</th><th>大小</th><th>原因</th></tr>");
        if (selection.Count == 0)
            sb.AppendLine("<tr><td colspan=\"3\">（未选择任何文件）</td></tr>");
        foreach (var t in selection.Take(500))
            sb.AppendLine($"<tr><td class=\"path\">{H(t.FullPath)}</td><td class=\"num\">{FormatHelper.FormatBytes(t.Size)}</td><td>{H(t.Reason)}</td></tr>");
        sb.AppendLine("</table>");

        sb.AppendLine("<footer>DiskClean · .NET 10 / Avalonia 12 · 扫描阶段全程只读，清理需二次确认、先备份、后入回收站。</footer>");
        sb.AppendLine("</body></html>");

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void Card(StringBuilder sb, string key, string value)
        => sb.AppendLine($"<div class=\"card\"><div class=\"k\">{H(key)}</div><div class=\"v\">{H(value)}</div></div>");

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
}
