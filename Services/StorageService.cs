using System.IO;
using System.Text.Json;
using HoangIDM.Models;

namespace HoangIDM.Services;

public static class StorageService
{
    public static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HoangIDM");

    public static readonly string PartsRootDir = Path.Combine(AppDataDir, "parts");
    private static readonly string DownloadsFile = Path.Combine(AppDataDir, "downloads.json");
    private static readonly string SettingsFile = Path.Combine(AppDataDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppSettings LoadSettings()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            if (File.Exists(SettingsFile))
            {
                var json = File.ReadAllText(SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.DefaultDownloadFolder))
                        loaded.DefaultDownloadFolder = new AppSettings().DefaultDownloadFolder;
                    Directory.CreateDirectory(loaded.DefaultDownloadFolder);
                    return loaded;
                }
            }
        }
        catch { }

        var defaults = new AppSettings();
        Directory.CreateDirectory(defaults.DefaultDownloadFolder);
        return defaults;
    }

    public static void SaveSettings(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch { }
    }

    public static List<DownloadItem> LoadDownloads()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            if (File.Exists(DownloadsFile))
            {
                var json = File.ReadAllText(DownloadsFile);
                var list = JsonSerializer.Deserialize<List<DownloadItem>>(json, JsonOptions) ?? new();
                foreach (var item in list)
                {
                    if (item.Status == DownloadStatus.Downloading)
                        item.Status = DownloadStatus.Paused;
                }
                return list;
            }
        }
        catch { }
        return new List<DownloadItem>();
    }

    public static void SaveDownloads(IEnumerable<DownloadItem> items)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            File.WriteAllText(DownloadsFile, JsonSerializer.Serialize(items.ToList(), JsonOptions));
        }
        catch { }
    }

    public static string GetPartsDir(string itemId) => Path.Combine(PartsRootDir, itemId);

    public static void DeleteParts(string itemId)
    {
        try
        {
            var dir = GetPartsDir(itemId);
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch { }
    }
}
