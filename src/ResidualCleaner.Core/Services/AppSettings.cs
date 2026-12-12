using System.IO;
using System.Text.Json;

namespace ResidualCleaner.Core.Services;

public sealed class SettingsData
{
    public bool AutoCheckUpdate { get; set; } = true;
}

public static class AppSettings
{
    private static readonly string FilePath = Path.Combine(AppPaths.LogDir, "settings.json");
    private static SettingsData _data = Load();

    public static bool AutoCheckUpdate
    {
        get => _data.AutoCheckUpdate;
        set { _data.AutoCheckUpdate = value; Save(); }
    }

    private static SettingsData Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<SettingsData>(json);
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new SettingsData();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}