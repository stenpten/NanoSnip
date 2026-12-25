using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using NanoSnip.Models;
using NanoSnip.Services;
using NanoSnip.UI;

internal static partial class Program
{
    private static void CaptureSettings()
    {
        var legacy = SettingsService.Deserialize("{\"HotkeyModifiers\":0,\"HotkeyKey\":90,\"ColorFormat\":\"RGB\"}");
        Check(legacy.SuppressInFullscreen && !legacy.AutoSaveCapture && legacy.LastSaveDirectory == AppSettings.DefaultDirectory &&
              legacy.DefaultSaveFormat == "png" && legacy.HotkeyKey == Key.F1 && legacy.ColorFormat == "RGB",
              "legacy Go settings defaults");
        var empty = SettingsService.Deserialize("{}");
        Check(empty.HotkeyModifiers == (ModifierKeys.Control | ModifierKeys.Shift) && empty.HotkeyKey == Key.A,
              "missing hotkey defaults");
        var settings = new AppSettings { AutoSaveCapture = true, LastSaveDirectory = @"D:\截图 目录\子目录",
            DefaultSaveFormat = "jpg", AutoStart = true, ColorFormat = "RGB", SuppressInFullscreen = false };
        var json = SettingsService.Serialize(settings);
        var copy = SettingsService.Deserialize(json);
        Check(json.Contains("\"HotkeyKey\":44") && json.Contains("\"HotkeyModifiers\":6") &&
              json.Contains("\"AutoSaveCapture\":true") && copy.AutoSaveCapture &&
              json.Contains("\"SuppressInFullscreen\":false") && !copy.SuppressInFullscreen &&
              copy.LastSaveDirectory == settings.LastSaveDirectory && copy.DefaultSaveFormat == "jpg" &&
              copy.AutoStart && copy.ColorFormat == "RGB", "numeric Go schema and missing directory round trip");
        var window = new SettingsWindow(copy, _ => Task.FromResult("OK"));
        Check(window.AutoSaveCheck.IsChecked == true && window.SaveDirectoryBox.Text == settings.LastSaveDirectory &&
              window.FormatCombo.SelectedIndex == 1 && window.SuppressInFullscreenCheck.IsChecked == false, "reopen save preferences");
        window.Close();
        Pass("legacy defaults, numeric JSON schema, custom path and preferences round trip");

        var root = Path.Combine(Path.GetTempPath(), "NanoSnip-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        try
        {
            Check(SettingsService.SaveTo(path, settings), "first save");
            var loaded = SettingsService.LoadFrom(path);
            Check(loaded.AutoSaveCapture && loaded.LastSaveDirectory == settings.LastSaveDirectory &&
                  File.ReadAllBytes(path)[0] == '{', "missing custom directory or UTF-8 BOM");
            loaded.AutoSaveCapture = false;
            Check(SettingsService.SaveTo(path, loaded), "replace settings");
            var updated = SettingsService.LoadFrom(path);
            Check(!updated.AutoSaveCapture && updated.LastSaveDirectory == settings.LastSaveDirectory &&
                  !File.Exists(path + ".tmp"), "setting not persisted or temporary file left behind");
            Pass("create and atomically replace settings.json without a BOM or lost directory");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static async Task AutoSave()
    {
        string root = Path.Combine(Path.GetTempPath(), "NanoSnip-" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(root, "我的 截图", "子目录");
        var timestamp = new DateTime(2026, 2, 3, 4, 5, 6);
        const string stem = "NanoSnip_20260203_040506";
        var settings = new AppSettings { LastSaveDirectory = folder };
        using var screen = Screen(60, 40, (x, y) => (byte)(x + y));
        var bitmap = await AnnotationRenderer.RenderSelectionAsync(screen, new Rect(2, 2, 16, 12), 1.5, 1.5, []);
        int copies = 0;
        byte[] clipboard = [];
        string Copy() => CaptureOutput.Copy(bitmap, settings, timestamp, data =>
        {
            Check(data.ContainsImage() && data.GetImage().PixelWidth == 24, "clipboard bitmap");
            clipboard = ((MemoryStream)data.GetData("PNG")).ToArray();
            copies++;
        });
        try
        {
            Check(Copy().Contains("已复制") && copies == 1 && !Directory.Exists(root), "disabled wrote a file");
            Pass("default completion copies without creating any directory");

            settings.AutoSaveCapture = true;
            string png = Path.Combine(folder, stem + ".png");
            Check(Copy().Contains(stem + ".png") && copies == 2 && File.ReadAllBytes(png).SequenceEqual(clipboard),
                  "PNG differs from clipboard or missing directory");
            using (var stream = File.OpenRead(png))
            {
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                Check(frame.PixelWidth == 24 && frame.PixelHeight == 18 && Blue(frame, 0, 0) == 6, "PNG crop changed");
            }
            Check(Copy().Contains(stem + "_1.png") && File.Exists(Path.Combine(folder, stem + "_1.png")),
                  "same-second capture overwritten");
            Pass("automatic nested directory creation, clipboard-identical PNG and same-second collision");

            settings.DefaultSaveFormat = "jpg";
            Check(Copy().Contains(stem + ".jpg"), "JPEG output missing");
            using (var stream = File.OpenRead(Path.Combine(folder, stem + ".jpg")))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Check(decoder is JpegBitmapDecoder && decoder.Frames[0].PixelWidth == 24 &&
                      decoder.Frames[0].PixelHeight == 18, "JPEG format or dimensions");
            }
            Pass("JPG in existing custom directory at physical pixel dimensions");

            settings.LastSaveDirectory = png; // An existing file cannot be used as a directory.
            string status = Copy();
            Check(copies == 5 && status.Contains("已复制") && status.Contains("自动保存失败") &&
                  status.Contains(stem) && File.ReadAllBytes(png).SequenceEqual(clipboard), "partial failure: " + status);
            Pass("invalid destination reports the reason and leaves clipboard data intact");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
