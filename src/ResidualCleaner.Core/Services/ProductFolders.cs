using System.Diagnostics;
using System.IO;
using ResidualCleaner.Core.Data;
using ResidualCleaner.Core.Models;

namespace ResidualCleaner.Core.Services;

public sealed class ProductFolderInfo
{
    public string Path { get; init; } = "";
    public bool IsEmpty { get; init; }
    public int Files { get; init; }
    public long Size { get; init; }

    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
    public string SizeText => IsEmpty ? "空文件夹" : $"{Files} 个文件 · {AppPaths.HumanSize(Size)}";
    public string BadgeText => IsEmpty ? "空" : "有文件";
}

public static class ProductFolders
{
    private const int MaxFilesPerFolder = 40000;
    private static readonly TimeSpan StatsBudget = TimeSpan.FromSeconds(4);

    public static Task<List<ProductFolderInfo>> ScanAsync(Action<string>? log = null) =>
        Task.Run(() => Scan(log));

    public static List<ProductFolderInfo> Scan(Action<string>? log = null)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skip = AppCatalog.WalkSkipDirs();

        void Add(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string full;
            try { full = Path.GetFullPath(dir).TrimEnd('\\'); } catch { return; }
            if (full.Length <= 3) return;
            foreach (var s in skip)
                if (string.Equals(full, s, StringComparison.OrdinalIgnoreCase)) return;
            if (!seen.Add(full)) return;
            candidates.Add(full);
        }

        foreach (var dir in AppCatalog.CommonDirs()) Add(dir);

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            var root = drive.RootDirectory.FullName;
            Add(Path.Combine(root, "360"));
            Add(Path.Combine(root, "2345Soft"));

            string[] first;
            try { first = Directory.GetDirectories(root); } catch { continue; }
            foreach (var dir in first)
            {
                var name = Path.GetFileName(dir);
                if (skip.Any(s => string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), s, StringComparison.OrdinalIgnoreCase))) continue;
                if (AppCatalog.IsProductName(name)) { Add(dir); continue; }
                string[] second;
                try { second = Directory.GetDirectories(dir); } catch { continue; }
                foreach (var sub in second)
                {
                    if (!AppCatalog.IsProductName(Path.GetFileName(sub))) continue;
                    Add(sub);
                    if (candidates.Count > 80) break;
                }
            }
        }

        log?.Invoke($"在 {candidates.Count} 个候选路径里核对 360 / 2345 文件夹");
        var result = new List<ProductFolderInfo>();
        foreach (var dir in candidates)
        {
            var info = Measure(dir);
            if (info != null) result.Add(info);
        }
        result.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        log?.Invoke($"确认 {result.Count} 个 360 / 2345 文件夹（空 {result.Count(r => r.IsEmpty)} 个）");
        return result;
    }

    private static ProductFolderInfo? Measure(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var watch = Stopwatch.StartNew();
            var files = 0;
            var size = 0L;
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                try
                {
                    foreach (var f in Directory.GetFiles(current))
                    {
                        files++;
                        try { size += new FileInfo(f).Length; } catch { }
                        if (files >= MaxFilesPerFolder || watch.Elapsed > StatsBudget) break;
                    }
                    foreach (var sub in Directory.GetDirectories(current)) stack.Push(sub);
                }
                catch { }
                if (files >= MaxFilesPerFolder || watch.Elapsed > StatsBudget) break;
            }
            return new ProductFolderInfo { Path = dir, Files = files, Size = size, IsEmpty = files == 0 };
        }
        catch
        {
            return null;
        }
    }

    public static (bool Ok, string Detail) Delete(string path, Action<string>? log = null, long size = 0)
    {
        var engine = new CleanerEngine(log);
        var item = new CleanItem
        {
            Kind = "dir", Target = path, Label = Path.GetFileName(path.TrimEnd('\\')),
            AppName = "磁盘文件夹", Size = size,
        };
        var result = engine.CleanItems(new[] { item }, "删除 ");
        var row = result.Rows.FirstOrDefault();
        return (row?.Ok == true, row?.Detail ?? "未处理");
    }

    public static (int Moved, int Failed, string Detail) Migrate(string source, string targetRoot, Action<string>? log = null)
    {
        if (!Directory.Exists(source)) return (0, 0, "源文件夹已不存在");
        if (!Directory.Exists(targetRoot)) return (0, 0, "目标文件夹不存在");

        var leaf = Path.GetFileName(source.TrimEnd('\\'));
        if (string.IsNullOrWhiteSpace(leaf)) return (0, 0, "源文件夹名无效");
        var dest = Path.Combine(targetRoot, leaf);
        var index = 1;
        while (Directory.Exists(dest) || File.Exists(dest))
        {
            dest = Path.Combine(targetRoot, $"{leaf}_{index++}");
        }

        var moved = 0;
        var failed = 0;

        var stack = new Stack<(string Source, string Target)>();
        stack.Push((source, dest));
        while (stack.Count > 0)
        {
            var (src, dst) = stack.Pop();
            string[] files;
            string[] dirs;
            try { files = Directory.GetFiles(src); dirs = Directory.GetDirectories(src); }
            catch { failed++; continue; }

            foreach (var file in files)
            {
                var to = Path.Combine(dst, Path.GetFileName(file));
                try
                {
                    Directory.CreateDirectory(dst);
                    File.Move(file, to, false);
                    moved++;
                }
                catch
                {
                    try
                    {
                        Directory.CreateDirectory(dst);
                        File.Copy(file, to, true);
                        File.Delete(file);
                        moved++;
                    }
                    catch { failed++; }
                }
            }

            foreach (var dir in dirs)
            {
                stack.Push((dir, Path.Combine(dst, Path.GetFileName(dir))));
            }
        }

        if (failed == 0) PruneEmpty(source);

        log?.Invoke($"迁移 {source} → {dest}：{moved} 个文件，失败 {failed}");
        return (moved, failed, $"已迁移 {moved} 个文件到 {dest}");
    }

    static void PruneEmpty(string dir)
    {
        try
        {
            foreach (var sub in Directory.GetDirectories(dir)) PruneEmpty(sub);
            if (Directory.GetFiles(dir).Length > 0) return;
            if (Directory.GetDirectories(dir).Length > 0) return;
            var attr = File.GetAttributes(dir);
            if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(dir, attr & ~FileAttributes.ReadOnly);
            Directory.Delete(dir, false);
        }
        catch { }
    }
}