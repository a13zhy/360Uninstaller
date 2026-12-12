using System.IO;
using System.Text.Json;
using ResidualCleaner.Core.Data;
using ResidualCleaner.Core.Models;

namespace ResidualCleaner.Core.Services;

public sealed class RevivalWatch
{
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
}

public static class RevivalGuard
{
    public const int WatchHours = 24;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string WatchPath => Path.Combine(AppPaths.LogDir, "revival.json");

    public static List<RevivalWatch> Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(WatchPath)) return new List<RevivalWatch>();
                var list = JsonSerializer.Deserialize<List<RevivalWatch>>(File.ReadAllText(WatchPath), Json) ?? new List<RevivalWatch>();
                return list.Where(w => (DateTime.Now - w.Created).TotalHours <= WatchHours).ToList();
            }
            catch { return new List<RevivalWatch>(); }
        }
    }

    private static void Save(List<RevivalWatch> list)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            File.WriteAllText(WatchPath, JsonSerializer.Serialize(list, Json));
        }
        catch { }
    }

    public static int Register(EngineResult? engine, IEnumerable<AppDefinition> apps)
    {
        if (engine == null) return 0;
        var list = Load();
        var keys = list.Select(w => w.Kind + "|" + w.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in engine.Rows.Where(r => r.Ok))
        {
            if (row.Kind is not ("dir" or "registry" or "task" or "service")) continue;
            if (!keys.Add(row.Kind + "|" + row.Target)) continue;
            list.Add(new RevivalWatch
            {
                Kind = row.Kind,
                Target = row.Target,
                Label = row.Label,
                Created = DateTime.Now,
            });
        }
        Save(list);
        return list.Count;
    }

    public static List<CleanItem> Detect()
    {
        var list = Load();
        var hits = new List<CleanItem>();
        foreach (var watch in list)
        {
            var alive = watch.Kind switch
            {
                "dir" => Directory.Exists(watch.Target),
                "registry" => RegistryService.KeyExists(watch.Target),
                "task" => TaskExists(watch.Target),
                "service" => ServiceExists(watch.Target),
                _ => false,
            };
            if (!alive) continue;
            hits.Add(new CleanItem
            {
                Kind = watch.Kind,
                Target = watch.Target,
                Label = watch.Label,
                AppName = "被写回",
                Size = watch.Kind == "dir" ? AppPaths.PathSize(watch.Target) : 0,
            });
        }
        return hits;
    }

    public static void Clear()
    {
        lock (Gate)
        {
            try { if (File.Exists(WatchPath)) File.Delete(WatchPath); } catch { }
        }
    }

    private static bool TaskExists(string name)
    {
        var (code, _) = ProcessService.Run("schtasks", new[] { "/query", "/tn", name }, 10);
        return code == 0;
    }

    private static bool ServiceExists(string name)
    {
        var (code, _) = ProcessService.Run("sc", new[] { "query", name }, 10);
        return code == 0;
    }
}