using System.IO;
using System.Text;
using ResidualCleaner.Core.Data;
using ResidualCleaner.Core.Models;

namespace ResidualCleaner.Core.Services;

public sealed class ReportRow
{
    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public string Before { get; set; } = "";
    public string After { get; set; } = "";
    public string Result { get; set; } = "";
}

public static class ReportService
{
    public static string ReportsRoot => Path.Combine(AppPaths.LogDir, "reports");

    public static (string Folder, string Csv, string Html, List<ReportRow> Rows) Build(
        IReadOnlyList<AppDefinition> apps,
        IReadOnlyList<CleanItem> before,
        IReadOnlyList<CleanItem> after,
        EngineResult? engine)
    {
        var rows = new List<ReportRow>();
        var categories = new[] { "dir", "file", "shortcut", "registry", "service", "task" };
        var afterKeys = after.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var beforeKeys = before.Select(i => i.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var item in before.Where(i => categories.Contains(i.Kind)))
        {
            var alive = afterKeys.Contains(item.Key);
            rows.Add(new ReportRow
            {
                Category = CategoryName(item.Kind),
                Name = item.Label,
                Target = item.Target,
                Before = item.Size > 0 ? AppPaths.HumanSize(item.Size) : "存在",
                After = alive ? "仍存在" : "已清除",
                Result = alive ? "未清理干净" : "已清理",
            });
        }

        foreach (var item in after.Where(i => categories.Contains(i.Kind) && !beforeKeys.Contains(i.Key)))
        {
            rows.Add(new ReportRow
            {
                Category = CategoryName(item.Kind),
                Name = item.Label,
                Target = item.Target,
                Before = "不存在",
                After = "新出现",
                Result = "疑似写回",
            });
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var folder = Path.Combine(ReportsRoot, stamp);
        Directory.CreateDirectory(folder);

        var names = string.Join(" / ", apps.Select(a => a.Name).Take(6));
        if (apps.Count > 6) names += " 等 " + apps.Count + " 款";

        var csv = Path.Combine(folder, "对比报告.csv");
        var sb = new StringBuilder();
        sb.AppendLine("分类,项目,路径或键值,卸载前,卸载后,结果");
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", Escape(r.Category), Escape(r.Name), Escape(r.Target), Escape(r.Before), Escape(r.After), Escape(r.Result)));
        File.WriteAllText(csv, sb.ToString(), new UTF8Encoding(true));

        var html = Path.Combine(folder, "对比报告.html");
        File.WriteAllText(html, BuildHtml(names, apps.Count, rows, engine), new UTF8Encoding(true));
        return (folder, csv, html, rows);
    }

    private static string BuildHtml(string names, int appCount, List<ReportRow> rows, EngineResult? engine)
    {
        var ok = engine?.Ok ?? 0;
        var fail = engine?.Fail ?? 0;
        var freed = engine?.Freed ?? 0;
        var table = new StringBuilder();
        foreach (var group in rows.GroupBy(r => r.Category))
        {
            table.Append($"<h2>{group.Key}<span>{group.Count()} 项</span></h2><table><thead><tr><th>项目</th><th>路径 / 键值</th><th>卸载前</th><th>卸载后</th><th>结果</th></tr></thead><tbody>");
            foreach (var r in group)
            {
                var tone = r.Result.Contains("未") || r.Result.Contains("写回") ? "warn" : "ok";
                table.Append($"<tr><td>{H(r.Name)}</td><td class=\"mono\">{H(r.Target)}</td><td>{H(r.Before)}</td><td>{H(r.After)}</td><td class=\"{tone}\">{H(r.Result)}</td></tr>");
            }
            table.Append("</tbody></table>");
        }

        return $@"<!DOCTYPE html>
<html lang=""zh-CN""><head><meta charset=""utf-8"" />
<title>残留清理者 · 卸载对比报告 {DateTime.Now:yyyy-MM-dd HH:mm}</title>
<style>
*{{box-sizing:border-box}}
body{{margin:0;padding:40px 48px;font-family:""Segoe UI"",""Microsoft YaHei"",sans-serif;background:#f5f7fa;color:#1b2330}}
header{{margin-bottom:24px}}
h1{{font-size:22px;margin:0 0 6px}}
.meta{{color:#64748b;font-size:12px}}
.sum{{display:flex;gap:12px;margin:20px 0 26px}}
.card{{flex:1;background:#fff;border:1px solid #e6eaf1;border-radius:10px;padding:14px 16px}}
.card b{{display:block;font-size:20px;margin-bottom:2px}}
.card span{{font-size:11px;color:#64748b}}
h2{{font-size:14px;margin:26px 0 8px}}
h2 span{{font-weight:400;color:#94a3b8;font-size:11px;margin-left:8px}}
table{{width:100%;border-collapse:collapse;background:#fff;border:1px solid #e6eaf1;border-radius:10px;overflow:hidden;font-size:12px}}
th,td{{text-align:left;padding:8px 10px;border-bottom:1px solid #eef2f7;vertical-align:top}}
th{{background:#f8fafc;color:#64748b;font-weight:600;font-size:11px}}
tr:last-child td{{border-bottom:none}}
.mono{{font-family:Consolas,monospace;color:#475569;word-break:break-all}}
.ok{{color:#12805c}}.warn{{color:#b4690e}}
footer{{margin-top:28px;color:#94a3b8;font-size:11px}}
</style></head><body>
<header><h1>卸载对比报告</h1>
<div class=""meta"">目标：{H(names)} · 生成时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss} · 共 {appCount} 款</div></header>
<div class=""sum"">
<div class=""card""><b>{ok}</b><span>已清理项</span></div>
<div class=""card""><b>{fail}</b><span>未处理项</span></div>
<div class=""card""><b>{AppPaths.HumanSize(freed)}</b><span>释放空间</span></div>
<div class=""card""><b>{rows.Count(r => r.Result.Contains("未") || r.Result.Contains("写回"))}</b><span>仍存在 / 写回</span></div>
</div>
{table}
<footer>本报告由 残留清理者 {AppPaths.AppVersion} 生成。删除项已进入隔离区，7 天内可在软件内一键还原。</footer>
</body></html>";
    }

    private static string CategoryName(string kind) => kind switch
    {
        "dir" => "文件与目录",
        "file" => "文件与目录",
        "shortcut" => "快捷方式",
        "registry" => "注册表",
        "service" => "服务",
        "task" => "计划任务",
        _ => "其他",
    };

    private static string Escape(string text)
    {
        var t = (text ?? "").Replace("\"", "\"\"");
        return t.Contains(',') || t.Contains('"') || t.Contains('\n') ? $"\"{t}\"" : t;
    }

    private static string H(string text) => System.Net.WebUtility.HtmlEncode(text ?? "");
}
