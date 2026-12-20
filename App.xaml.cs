using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using NanoSnip.Services;
using NanoSnip.UI;

namespace NanoSnip;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (e.Args is ["--standalone"])
                await CaptureAsync(ScreenCaptureService.Desktop, null, null);
            else if (e.Args is ["--pipe", var name] && name.StartsWith("NanoSnip_", StringComparison.Ordinal))
                await ServeAsync(name);
        }
        catch (Exception ex)
        {
            if (e.Args is ["--standalone"]) MessageBox.Show(ex.Message, "NanoSnip");
            Shutdown(1);
            return;
        }
        Shutdown();
    }

    // One connection owns one operation. The idle deadline is only live between sessions.
    private static async Task ServeAsync(string name)
    {
        while (true)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using (var idle = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                try { await pipe.WaitForConnectionAsync(idle.Token); }
                catch (OperationCanceledException) { return; }
            }
            try
            {
                if (!await HandleRequestAsync(pipe)) return;
            }
            catch (IOException) { return; }
        }
    }

    private static async Task<bool> HandleRequestAsync(Stream pipe)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true, NewLine = "\n" };
        try
        {
            string? request = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            switch (request?.Split(' '))
            {
                case ["Shutdown"]:
                    await writer.WriteLineAsync("Done");
                    return false;
                case ["Capture", var mapping, var x, var y, var width, var height]
                    when mapping.StartsWith(@"Local\NanoSnip_Frame_", StringComparison.Ordinal):
                    var bounds = new DesktopBounds(int.Parse(x), int.Parse(y), int.Parse(width), int.Parse(height));
                    var message = await CaptureAsync(bounds, mapping, writer);
                    await writer.WriteLineAsync("Done " + message);
                    break;
                case ["Settings", var enabled]:
                    await writer.WriteLineAsync("Ready");
                    var settings = SettingsService.Load();
                    settings.AutoStart = enabled == "1";
                    async Task<string> RequestAsync(string command)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(command == "CheckUpdate" ? 10 : 5));
                        await writer.WriteLineAsync(command.AsMemory(), timeout.Token);
                        return await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
                    }
                    var window = new SettingsWindow(settings, RequestAsync);
                    window.ShowDialog();
                    await window.PendingCheck;
                    await writer.WriteLineAsync("Done");
                    break;
                default:
                    throw new InvalidDataException("无效的请求");
            }
        }
        catch (Exception ex)
        {
            await writer.WriteLineAsync("Error " + ex.Message.ReplaceLineEndings(" "));
        }
        return true;
    }

    private static async Task<string> CaptureAsync(DesktopBounds bounds, string? mapping, StreamWriter? writer)
    {
        var layout = Task.Run(() =>
        {
            var detector = new WindowDetectorService();
            detector.CaptureWindowLayout(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            return detector;
        });
        using var frame = await Task.Run(() => mapping == null
            ? ScreenCaptureService.CaptureVirtualScreen(bounds)
            : ScreenCaptureService.FromMapping(mapping, bounds));
        OverlayWindow? overlay = null;
        try
        {
            if (writer != null) await writer.WriteLineAsync("Taken");
            overlay = new OverlayWindow(frame, SettingsService.Load());
            var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            overlay.Closed += (_, _) => closed.TrySetResult(overlay.Status);
            if (layout.IsCompletedSuccessfully) overlay.SetWindowLayout(layout.Result);
            else _ = AttachLayoutAsync(layout, new WeakReference<OverlayWindow>(overlay));
            overlay.Show();
            return await closed.Task;
        }
        finally
        {
            if (overlay?.IsVisible == true) overlay.Close();
        }
    }

    private static async Task AttachLayoutAsync(Task<WindowDetectorService> layout, WeakReference<OverlayWindow> target)
    {
        try
        {
            var result = await layout;
            if (target.TryGetTarget(out var window) && window.IsVisible) window.SetWindowLayout(result);
        }
        catch (Exception) { /* Free selection remains available if window enumeration fails. */ }
    }
}
