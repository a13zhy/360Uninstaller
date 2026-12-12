using System.Globalization;
using ResidualCleaner.Core.Data;
using ResidualCleaner.Core.Models;
using ResidualCleaner.Core.Services;

var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
var command = (argv.FirstOrDefault() ?? "help").ToLowerInvariant();

bool Has(string flag) => argv.Any(a => string.Equals(a, "--" + flag, StringComparison.OrdinalIgnoreCase));
string Opt(string name) =>
    argv.Where(a => a.StartsWith("--" + name + "=", StringComparison.OrdinalIgnoreCase))
        .Select(a => a[(name.Length + 3)..])
        .FirstOrDefault() ?? "";

List<AppDefinition> Apps()
{
    var list = AppCatalog.Apps();
    RuleLibrary.LoadLocal();
    RuleLibrary.Apply(list);
    return list;
}

string Size(long bytes) => bytes > 0 ? AppPaths.HumanSize(bytes) : "-";

string Pad(string text, int width)
{
    var visual = 0;
    foreach (var ch in text) visual += ch > 0x7F ? 2 : 1;
    if (visual > width)
    {
        var builder = new System.Text.StringBuilder();
        var used = 0;
        foreach (var ch in text)
        {
            var w = ch > 0x7F ? 2 : 1;
            if (used + w > width - 2) break;
            builder.Append(ch);
            used += w;
        }
        return builder.Append('…').ToString() + new string(' ', Math.Max(0, width - used - 2));
    }
    return text + new string(' ', width - visual);
}

int Fail(string message)
{
    Console.WriteLine(message);
    return 1;
}

switch (command)
{
    case "help":
    case "--help":
    case "-h":
        Console.WriteLine("""
        残留清理者 · 命令行

          rc scan [--brand=360|2345|tn|ks] [--size]   扫描本机存在的目标软件及其残留
          rc entries                                  列出注册表里的相关卸载项
          rc clean --app=<key> [--yes]                清理某个软件的残留（默认只预览）
          rc q [--restore=<id>] [--purge]             隔离区：列出 / 还原 / 清理过期
          rc rules [--update]                         规则库：查看版本 / 立即更新

        示例：
          rc scan --size
          rc clean --app=360safe
          rc clean --app=360safe --yes
        """);
        return 0;

    case "entries":
    {
        var scanner = new Scanner();
        var entries = scanner.UninstallEntries();
        if (entries.Count == 0) return Fail("注册表里没有找到相关卸载项。");
        Console.WriteLine(Pad("名称", 30) + Pad("版本", 14) + "安装位置");
        foreach (var e in entries)
            Console.WriteLine(Pad(e.Name, 30) + Pad(e.Version, 14) + e.InstallLocation);
        Console.WriteLine($"\n共 {entries.Count} 项");
        return 0;
    }

    case "scan":
    {
        var brand = Opt("brand");
        var withSize = Has("size");
        var apps = Apps().Where(a => brand.Length == 0 || MatchBrand(a, brand)).ToList();
        if (apps.Count == 0) return Fail("没有匹配的软件，--brand 可选 360 / 2345 / tn / ks。");

        var scanner = new Scanner();
        var found = 0;
        long total = 0;
        Console.WriteLine(Pad("软件", 26) + Pad("品牌", 8) + Pad("条目", 6) + "占用");
        foreach (var app in apps)
        {
            List<CleanItem> items;
            try { items = scanner.ScanApp(app, withSize); }
            catch (Exception ex) { Console.WriteLine(Pad(app.Name, 26) + "扫描失败：" + ex.Message); continue; }
            if (items.Count == 0) continue;
            found++;
            var size = items.Sum(i => i.Size);
            total += size;
            Console.WriteLine(Pad(app.Name, 26) + Pad(app.Brand.Length > 0 ? app.Brand : AppCatalog.BrandOf(app), 8) + Pad(items.Count.ToString(), 6) + Size(size));
        }
        Console.WriteLine($"\n命中 {found} 款，合计 {Size(total)}（.NET {Environment.Version}，{RuntimeInformationText()}）");
        if (!withSize) Console.WriteLine("提示：加 --size 会统计目录体积，速度慢一些。");
        return 0;
    }

    case "clean":
    {
        var key = Opt("app");
        if (key.Length == 0) return Fail("缺少 --app=<key>，可先用 rc scan 查看键名。");
        var apps = Apps();
        var app = apps.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
        if (app == null) return Fail($"清单里没有 {key}，可用键名：" + string.Join(", ", apps.Select(a => a.Key)));

        var scanner = new Scanner();
        var before = scanner.ScanApp(app, true);
        if (before.Count == 0) return Fail($"{app.Name} 没有检测到残留。");

        var sensitive = before.Where(IsUserData).ToList();
        var target = before.Where(i => !IsUserData(i)).ToList();

        Console.WriteLine($"{app.Name} 残留 {before.Count} 项，合计 {Size(before.Sum(i => i.Size))}");
        foreach (var item in before)
            Console.WriteLine("  " + Pad(item.KindLabel, 8) + Pad(item.Label, 66) + Pad(item.SizeText, 10) + (IsUserData(item) ? "含用户数据" : ""));

        if (sensitive.Count > 0 && !Has("allow-user-data"))
        {
            Console.WriteLine($"\n其中 {sensitive.Count} 项位于用户数据目录（聊天记录、文档等），默认不清理。");
            Console.WriteLine("确认要一并删除请加 --allow-user-data。");
        }

        if (!Has("yes"))
        {
            Console.WriteLine("\n以上为预览。确认清理请加 --yes，文件会先进入隔离区，7 天内可还原。");
            return 0;
        }

        if (target.Count == 0) return Fail("没有可清理的条目（剩下的都属于用户数据）。");

        var engine = new CleanerEngine(msg => Console.WriteLine("  " + msg));
        var result = engine.CleanItems(target);
        var after = scanner.ScanApp(app, true);
        var report = ReportService.Build(new[] { app }, target, after, result);

        Console.WriteLine($"\n清理完成：成功 {result.Ok}，失败 {result.Fail}，释放 {Size(result.Freed)}，待重启删除 {result.Pending}");
        Console.WriteLine($"报告：{report.Html}");
        Console.WriteLine($"还原：rc q --restore=<id>");
        return result.Fail > 0 ? 2 : 0;
    }

    case "q":
    {
        if (Has("purge"))
        {
            var removed = QuarantineService.PurgeExpired(Console.WriteLine);
            Console.WriteLine($"已清理过期条目 {removed} 个。");
            return 0;
        }

        var entries = QuarantineService.All();
        var restore = Opt("restore");
        if (restore.Length > 0)
        {
            var hit = entries.FirstOrDefault(e => e.Id.StartsWith(restore, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return Fail("没有找到该隔离条目。");
            var (ok, detail) = QuarantineService.Restore(hit);
            return ok ? 0 : Fail("还原失败：" + detail);
        }

        if (entries.Count == 0)
        {
            Console.WriteLine("隔离区为空。");
            return 0;
        }
        Console.WriteLine(Pad("ID", 10) + Pad("类型", 8) + Pad("时间", 14) + Pad("大小", 10) + Pad("剩余", 8) + "原路径");
        foreach (var e in entries.OrderByDescending(e => e.Time))
            Console.WriteLine(Pad(e.Id[..Math.Min(8, e.Id.Length)], 10) + Pad(e.KindText, 8) + Pad(e.TimeText, 14) + Pad(e.SizeText, 10) + Pad(e.ExpireText, 8) + e.Origin);
        Console.WriteLine($"\n共 {entries.Count} 项，占用 {Size(QuarantineService.TotalSize())}，保留 {QuarantineService.KeepDays} 天。");
        return 0;
    }

    case "rules":
    {
        Apps();
        if (Has("update"))
        {
            var (updated, message) = await RuleLibrary.RefreshAsync();
            Console.WriteLine((updated ? "已更新：" : "未更新：") + message);
        }
        Console.WriteLine($"规则库 v{RuleLibrary.Version}，附加特征 {RuleLibrary.ExtraCount} 条，远端 {RuleLibrary.RemoteUrl}");
        return 0;
    }

    default:
        return Fail($"未知命令 {command}，运行 rc help 查看用法。");
}

static bool IsUserData(CleanItem item)
{
    var path = item.Target.Replace('/', '\\');
    string[] markers =
    {
        "\\Documents\\", "\\Desktop\\", "\\Downloads\\", "\\Pictures\\",
        "WeChat Files", "WeChat Files\\", "xwechat_files", "\\Tencent\\QQ\\Users",
        "360UserData", "\\AppData\\Roaming\\Tencent\\WeChat",
    };
    return markers.Any(m => path.Contains(m, StringComparison.OrdinalIgnoreCase));
}

static bool MatchBrand(AppDefinition app, string brand)
{
    var b = app.Brand.Length > 0 ? app.Brand : AppCatalog.BrandOf(app);
    return brand.ToLowerInvariant() switch
    {
        "360" => b is "360",
        "2345" => b is "2345",
        "tn" or "tencent" or "腾讯" => b is "tn" or "腾讯",
        "ks" or "kingsoft" or "金山" => b is "ks" or "金山",
        _ => b.Equals(brand, StringComparison.OrdinalIgnoreCase),
    };
}

static string RuntimeInformationText() =>
    CultureInfo.CurrentCulture.Name + " / " + Environment.OSVersion.VersionString;