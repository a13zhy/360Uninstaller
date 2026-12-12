using System.IO;
using System.Text.Json;

namespace ResidualCleaner.Core.Services;

public sealed class QuarantineEntry
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "file";
    public string Origin { get; set; } = "";
    public string Stored { get; set; } = "";
    public long Size { get; set; }
    public DateTime Time { get; set; } = DateTime.Now;
    public string Label { get; set; } = "";

    public string KindText => Kind switch
    {
        "dir" => "目录",
        "registry" => "注册表",
        "shortcut" => "快捷方式",
        _ => "文件",
    };

    public int DaysLeft => Math.Max(0, QuarantineService.KeepDays - (int)(DateTime.Now - Time).TotalDays);

    public string SizeText => Size > 0 ? AppPaths.HumanSize(Size) : "-";

    public string TimeText => Time.ToString("MM-dd HH:mm");

    public string ExpireText => DaysLeft <= 0 ? "已过期" : $"剩 {DaysLeft} 天";
}

public static class QuarantineService
{
    public const int KeepDays = 7;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Root => Path.Combine(AppPaths.LogDir, "quarantine");

    private static string ManifestPath => Path.Combine(Root, "manifest.json");

    public static List<QuarantineEntry> All()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(ManifestPath)) return new List<QuarantineEntry>();
                var text = File.ReadAllText(ManifestPath);
                return JsonSerializer.Deserialize<List<QuarantineEntry>>(text, Json) ?? new List<QuarantineEntry>();
            }
            catch { return new List<QuarantineEntry>(); }
        }
    }

    private static void Save(List<QuarantineEntry> entries)
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(entries, Json));
        }
        catch { }
    }

    public static QuarantineEntry? StashFile(string path, string kind, string label, long size)
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return null;
                var entry = new QuarantineEntry
                {
                    Id = DateTime.Now.ToString("yyyyMMddHHmmss") + "_" + Guid.NewGuid().ToString("N")[..6],
                    Kind = kind,
                    Origin = path,
                    Size = size,
                    Label = string.IsNullOrEmpty(label) ? Path.GetFileName(path.TrimEnd('\\')) : label,
                };
                var bucket = Path.Combine(Root, DateTime.Now.ToString("yyyyMMdd"));
                var target = Path.Combine(bucket, entry.Id);
                Directory.CreateDirectory(bucket);

                if (Directory.Exists(path))
                {
                    if (!MoveDirectory(path, target)) return null;
                }
                else
                {
                    File.Move(path, target, true);
                }
                entry.Stored = target;

                var list = All();
                list.Add(entry);
                Save(list);
                return entry;
            }
            catch { return null; }
        }
    }

    public static void RegisterRegistry(string keyPath, string regFile)
    {
        if (string.IsNullOrEmpty(regFile) || !File.Exists(regFile)) return;
        lock (Gate)
        {
            var list = All();
            list.Add(new QuarantineEntry
            {
                Id = "reg_" + Guid.NewGuid().ToString("N")[..8],
                Kind = "registry",
                Origin = keyPath,
                Stored = regFile,
                Label = keyPath,
            });
            Save(list);
        }
    }

    public static (bool Ok, string Detail) Restore(QuarantineEntry entry)
    {
        lock (Gate)
        {
            if (entry.Kind == "registry")
            {
                if (!File.Exists(entry.Stored)) return (false, "备份文件已丢失");
                var (code, _) = ProcessService.Run("reg", new[] { "import", entry.Stored }, 30);
                if (code != 0) return (false, "导入被系统拒绝（可能需要管理员权限）");
                var all = All();
                all.RemoveAll(e => e.Id == entry.Id);
                Save(all);
                return (true, "注册表项已还原");
            }

            if (!File.Exists(entry.Stored) && !Directory.Exists(entry.Stored)) return (false, "隔离文件已丢失");
            if (File.Exists(entry.Origin) || Directory.Exists(entry.Origin)) return (false, "原位置已有同名文件，请先移走再还原");

            try
            {
                var parent = Path.GetDirectoryName(entry.Origin);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                if (Directory.Exists(entry.Stored))
                {
                    if (!MoveDirectory(entry.Stored, entry.Origin)) return (false, "还原失败，目标磁盘不可写");
                }
                else
                {
                    File.Move(entry.Stored, entry.Origin, false);
                }

                var all = All();
                all.RemoveAll(e => e.Id == entry.Id);
                Save(all);
                return (true, "已还原到原位置");
            }
            catch (Exception ex)
            {
                return (false, "还原失败：" + ex.Message);
            }
        }
    }

    public static void Remove(QuarantineEntry entry)
    {
        lock (Gate)
        {
            try
            {
                if (entry.Kind != "registry")
                {
                    if (Directory.Exists(entry.Stored)) Directory.Delete(entry.Stored, true);
                    else if (File.Exists(entry.Stored)) File.Delete(entry.Stored);
                }
            }
            catch { }

            var all = All();
            all.RemoveAll(e => e.Id == entry.Id);
            Save(all);
        }
    }

    public static int PurgeExpired(Action<string>? log = null)
    {
        var list = All();
        var expired = list.Where(e => (DateTime.Now - e.Time).TotalDays > KeepDays).ToList();
        foreach (var entry in expired)
        {
            Remove(entry);
            log?.Invoke($"隔离区已到期清理：{entry.Label}");
        }
        return expired.Count;
    }

    public static long TotalSize() => All().Where(e => e.Kind != "registry").Sum(e => e.Size);

    private static bool MoveDirectory(string source, string target)
    {
        try
        {
            Directory.Move(source, target);
            return true;
        }
        catch (IOException)
        {
            try
            {
                CopyDirectory(source, target);
                Directory.Delete(source, true);
                return true;
            }
            catch { return false; }
        }
        catch { return false; }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            var dest = Path.Combine(target, Path.GetFileName(file));
            File.Copy(file, dest, true);
            try { File.SetLastWriteTime(dest, File.GetLastWriteTime(file)); } catch { }
        }
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }
}