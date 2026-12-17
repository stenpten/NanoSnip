using System.IO;
using System.Text.Json;
using NanoSnip.Models;

namespace NanoSnip.Services;

public static class SettingsService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NanoSnip");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings is not null)
                {
                    if (string.IsNullOrWhiteSpace(settings.LastSaveDirectory) || !Directory.Exists(settings.LastSaveDirectory))
                    {
                        settings.LastSaveDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    }
                    return settings;
                }
            }
        }
        catch
        {
            // Fallback to default settings
        }

        return new AppSettings();
    }

    public static bool Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(ConfigPath + ".tmp", json);
            File.Move(ConfigPath + ".tmp", ConfigPath, true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
