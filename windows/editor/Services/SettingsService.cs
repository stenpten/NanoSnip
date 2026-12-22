using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using NanoSnip.Models;

namespace NanoSnip.Services;

public static class SettingsService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NanoSnip");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "settings.json");

    internal static AppSettings Deserialize(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var settings = (AppSettings?)new DataContractJsonSerializer(typeof(AppSettings)).ReadObject(stream)
            ?? new AppSettings();
        // A previously selected folder may need to be recreated on the next capture.
        if (string.IsNullOrWhiteSpace(settings.LastSaveDirectory))
            settings.LastSaveDirectory = AppSettings.DefaultDirectory;
        return settings;
    }

    internal static string Serialize(AppSettings settings)
    {
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(stream, settings);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static AppSettings Load() => LoadFrom(ConfigPath);

    internal static AppSettings LoadFrom(string path)
    {
        try
        {
            if (File.Exists(path)) return Deserialize(File.ReadAllText(path));
        }
        catch (Exception) { /* A missing or malformed file must not prevent capture. */ }
        return new AppSettings();
    }

    public static bool Save(AppSettings settings) => SaveTo(ConfigPath, settings);

    internal static bool SaveTo(string path, AppSettings settings)
    {
        string temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, Serialize(settings));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            return true;
        }
        catch (Exception) { return false; }
    }
}
