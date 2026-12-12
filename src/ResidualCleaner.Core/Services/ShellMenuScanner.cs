using System.IO;
using ResidualCleaner.Core.Data;
using ResidualCleaner.Core.Models;

namespace ResidualCleaner.Core.Services;

public static class ShellMenuScanner
{
    private const int DefaultLimit = 60;

    private static readonly string[] VerbScopes =
    {
        "*", "AllFilesystemObjects", "Directory", "Directory\\Background", "Drive", "Folder",
    };

    private static readonly string[] HandlerScopes =
    {
        "*", "AllFilesystemObjects", "Folder", "Directory", "Directory\\Background", "Drive",
    };

    private static readonly HashSet<string> SystemHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "mshta.exe",
        "dllhost.exe", "regsvr32.exe",
    };

    public static List<CleanItem> Scan(int limit = DefaultLimit)
    {
        var items = new List<CleanItem>();
        foreach (var hive in new[] { "HKCU", "HKLM" })
        {
            var classes = hive == "HKCU" ? @"Software\Classes" : @"SOFTWARE\Classes";
            foreach (var scope in VerbScopes)
            {
                if (items.Count >= limit) break;
                ScanVerbs(hive, $@"{classes}\{scope}\shell", scope, items);
            }
            foreach (var scope in HandlerScopes)
            {
                if (items.Count >= limit) break;
                ScanHandlers($@"{classes}\{scope}\shellex\ContextMenuHandlers", scope, items);
            }
            if (items.Count >= limit) break;
        }

        return items
            .GroupBy(i => i.Target, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    private static void ScanVerbs(string hive, string shell, string scope, List<CleanItem> items)
    {
        if (items.Count >= DefaultLimit * 3) return;
        foreach (var verb in RegistryService.ListSubkeys(shell))
        {
            var path = $@"{shell}\{verb}";
            var values = RegistryService.ReadValues(path);
            var display = DisplayName(values, verb);
            var command = RegistryService.ReadValues(path + @"\command").TryGetValue("", out var c) ? c : "";
            var exe = ResolveExecutable(command);
            var brand = AppCatalog.ShellMenuBrand($"{verb} {display} {command}");
            var stale = exe != null && !File.Exists(exe) && !Directory.Exists(exe);
            if (!stale && !(string.IsNullOrWhiteSpace(command) && brand.Length > 0 && exe == null)) continue;
            if (!stale && !string.IsNullOrWhiteSpace(command)) continue;
            if (exe != null && !IsThirdPartyPath(exe)) continue;

            items.Add(new CleanItem
            {
                Kind = "menu",
                Target = path,
                Label = $"{ScopeLabel(scope)} · {display}",
                AppName = "右键菜单",
                IconHint = brand,
            });
            items[^1].Extra["hive"] = hive;
            items[^1].Extra["command"] = ShortenCommand(command);
        }
    }

    private static void ScanHandlers(string handlers, string scope, List<CleanItem> items)
    {
        foreach (var name in RegistryService.ListSubkeys(handlers))
        {
            var path = $@"{handlers}\{name}";
            var values = RegistryService.ReadValues(path);
            if (!values.TryGetValue("", out var clsid)) clsid = "";
            clsid = clsid.Trim();
            var dll = HandlerDll(clsid);
            var stale = dll.Length == 0 || !File.Exists(dll);
            if (!stale) continue;

            var brand = AppCatalog.ShellMenuBrand($"{name} {clsid} {dll}");
            items.Add(new CleanItem
            {
                Kind = "menu",
                Target = path,
                Label = $"{ScopeLabel(scope)} · {name}",
                AppName = "右键菜单",
                IconHint = brand,
            });
            items[^1].Extra["clsid"] = clsid;
            items[^1].Extra["dll"] = ShortenCommand(dll);
        }
    }

    private static string HandlerDll(string clsid)
    {
        if (clsid.Length == 0) return "";
        foreach (var root in new[] { @"HKCU\Software\Classes\CLSID", @"HKLM\SOFTWARE\Classes\CLSID", @"HKLM\SOFTWARE\Classes\WOW6432Node\CLSID" })
        {
            var values = RegistryService.ReadValues($@"{root}\{clsid}\InprocServer32");
            if (values.TryGetValue("", out var dll) && !string.IsNullOrWhiteSpace(dll))
                return Environment.ExpandEnvironmentVariables(dll.Trim().Trim('"'));
        }
        return "";
    }

    private static string DisplayName(Dictionary<string, string> values, string verb)
    {
        foreach (var key in new[] { "", "MUIVerb" })
        {
            if (!values.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) continue;
            var text = raw.Trim();
            if (text.StartsWith('@')) continue;
            if (text.StartsWith("@{", StringComparison.Ordinal)) continue;
            return text;
        }
        return verb;
    }

    private static string? ResolveExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var text = command.Trim();
        string token;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            token = end > 1 ? text[1..end] : text.Trim('"');
        }
        else
        {
            var space = text.IndexOf(' ');
            token = space > 0 ? text[..space] : text;
        }

        token = Environment.ExpandEnvironmentVariables(token).Trim().Replace('/', '\\');
        if (token.Length == 0) return null;
        var file = Path.GetFileName(token);
        if (SystemHosts.Contains(file)) return null;
        if (!token.Contains(':')) return null;
        if (!token.Contains('\\')) return null;
        return token;
    }

    private static bool IsThirdPartyPath(string path)
    {
        var roots = new[]
        {
            AppPaths.ProgramFiles, AppPaths.ProgramFilesX86, AppPaths.ProgramData,
            AppPaths.LocalAppData, AppPaths.AppData, AppPaths.UserProfile,
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            if (path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string ScopeLabel(string scope) => scope switch
    {
        "*" => "所有文件",
        "AllFilesystemObjects" => "文件与文件夹",
        "Directory" => "文件夹",
        "Directory\\Background" => "文件夹空白处",
        "Drive" => "磁盘",
        "Folder" => "目录",
        _ => scope,
    };

    private static string ShortenCommand(string text)
    {
        var t = (text ?? "").Trim();
        return t.Length <= 90 ? t : t[..87] + "…";
    }
}