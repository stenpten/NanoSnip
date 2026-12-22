using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using NanoSnip.Models;

namespace NanoSnip.Services;

internal static class CaptureOutput
{
    internal static string FileName(AppSettings settings, DateTime timestamp)
    {
        var format = string.Equals(settings.DefaultSaveFormat, "jpg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";
        return "NanoSnip_" + timestamp.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "." + format;
    }

    internal static string Copy(BitmapSource bitmap, AppSettings settings, DateTime timestamp, Action<DataObject> publish)
    {
        using var png = new MemoryStream();
        Encode(bitmap, png, jpeg: false);
        png.Position = 0;
        var data = new DataObject();
        data.SetImage(bitmap);
        data.SetData("PNG", png);
        publish(data);

        string status = $"已复制截图 ({bitmap.PixelWidth} × {bitmap.PixelHeight}) 到剪贴板";
        if (!settings.AutoSaveCapture) return status;

        try
        {
            string name = FileName(settings, timestamp);
            Directory.CreateDirectory(settings.LastSaveDirectory);
            string path = SaveNew(bitmap, png, Path.Combine(settings.LastSaveDirectory, name));
            return $"{status}，已自动保存为 {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            // Keep the successful clipboard operation separate from disk errors.
            string reason = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
            return $"{status}，自动保存失败：{reason}";
        }
    }

    private static string SaveNew(BitmapSource bitmap, MemoryStream png, string path)
    {
        var extension = Path.GetExtension(path);
        for (int index = 0; ; index++)
        {
            string candidate = index == 0 ? path : Path.ChangeExtension(path, null) + $"_{index}" + extension;
            FileStream file;
            try { file = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            // ERROR_FILE_EXISTS or ERROR_ALREADY_EXISTS. Never overwrite a previous capture.
            catch (IOException ex) when ((ex.HResult & 0xffff) is 80 or 183) { continue; }
            try
            {
                using (file)
                {
                    if (extension == ".png") png.WriteTo(file);
                    else Encode(bitmap, file, jpeg: true);
                }
                return candidate;
            }
            catch
            {
                try { File.Delete(candidate); }
                catch (Exception) { /* Preserve the original write error. */ }
                throw;
            }
        }
    }

    internal static void SaveToFile(BitmapSource bitmap, string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        Encode(bitmap, file, Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg");
    }

    private static void Encode(BitmapSource bitmap, Stream output, bool jpeg)
    {
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(output);
    }
}
