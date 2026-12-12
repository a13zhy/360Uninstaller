using System.Text.Json;
using System.Text.Json.Serialization;
using ResidualCleaner.Core.Models;

namespace ResidualCleaner.Core.Services;

public static class RuleLibrary
{
    public const string RemoteUrl = "https://raw.githubusercontent.com/a13zhy/ResidualCleaner/main/rules/apps.json";
    private const int TtlHours = 12;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private static string Dir => Path.Combine(AppPaths.LogDir, "rules");
    private static string CacheFile => Path.Combine(Dir, "apps.json");

    private static RulePack _pack = new();

    public static int Version => _pack.Version;

    public static int ExtraCount { get; private set; }

    public sealed class RulePack
    {
        public int Version { get; set; }
        public string Updated { get; set; } = "";
        public List<AppRule> Apps { get; set; } = new();
    }

    public sealed class AppRule
    {
        public string Key { get; set; } = "";
        public List<string> Keywords { get; set; } = new();
        public List<string> Dirs { get; set; } = new();
        public List<string> Regs { get; set; } = new();
        public List<string> Tasks { get; set; } = new();
        public List<string> Processes { get; set; } = new();
        public List<string> Services { get; set; } = new();
        public List<string> Shortcuts { get; set; } = new();
    }

    public static void LoadLocal()
    {
        try
        {
            if (!File.Exists(CacheFile)) return;
            var text = File.ReadAllText(CacheFile);
            _pack = JsonSerializer.Deserialize<RulePack>(text, Json) ?? new RulePack();
        }
        catch { _pack = new RulePack(); }
    }

    public static async Task<(bool Updated, string Message)> RefreshAsync()
    {
        try
        {
            var stale = !File.Exists(CacheFile) || DateTime.Now - File.GetLastWriteTime(CacheFile) > TimeSpan.FromHours(TtlHours);
            if (!stale) return (false, $"规则库 v{Version} 已是最近 {TtlHours} 小时内的版本");

            using var req = new HttpRequestMessage(HttpMethod.Get, RemoteUrl);
            req.Headers.UserAgent.ParseAdd("ResidualCleaner/" + AppPaths.AppVersion);
            using var res = await Http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return (false, "远端不可达（HTTP " + (int)res.StatusCode + "），继续使用本地规则");

            var text = await res.Content.ReadAsStringAsync();
            var pack = JsonSerializer.Deserialize<RulePack>(text, Json);
            if (pack == null || pack.Apps.Count == 0) return (false, "内容无效，继续使用本地规则");

            Directory.CreateDirectory(Dir);
            File.WriteAllText(CacheFile, text);
            _pack = pack;
            return (true, $"已更新至 v{pack.Version}（{pack.Apps.Count} 组特征）");
        }
        catch (Exception ex)
        {
            return (false, "更新失败：" + ex.Message);
        }
    }

    public static void Apply(List<AppDefinition> apps)
    {
        ExtraCount = 0;
        if (_pack.Apps.Count == 0) return;

        foreach (var rule in _pack.Apps)
        {
            var target = apps.FirstOrDefault(a => string.Equals(a.Key, rule.Key, StringComparison.OrdinalIgnoreCase));
            if (target == null) continue;
            ExtraCount += Merge(target.Keywords, rule.Keywords);
            ExtraCount += Merge(target.Dirs, rule.Dirs.Select(AppPaths.Expand));
            ExtraCount += Merge(target.Regs, rule.Regs);
            ExtraCount += Merge(target.Tasks, rule.Tasks);
            ExtraCount += Merge(target.Processes, rule.Processes);
            ExtraCount += Merge(target.Services, rule.Services);
            ExtraCount += Merge(target.Shortcuts, rule.Shortcuts);
        }
    }

    private static int Merge(List<string> target, IEnumerable<string> extra)
    {
        var added = 0;
        foreach (var value in extra)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (target.Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase))) continue;
            target.Add(value);
            added++;
        }
        return added;
    }
}


