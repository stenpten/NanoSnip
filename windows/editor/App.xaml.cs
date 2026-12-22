using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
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
        bool standalone = e.Args.Length == 1 && e.Args[0] == "--standalone";
        try
        {
            if (standalone)
                await CaptureAsync(ScreenCaptureService.Desktop, null, null);
            else if (e.Args.Length == 2 && e.Args[0] == "--pipe" && e.Args[1].StartsWith("NanoSnip_", StringComparison.Ordinal))
                await ServeAsync(e.Args[1]);
        }
        catch (Exception ex)
        {
            if (standalone) MessageBox.Show(ex.Message, "NanoSnip");
            Shutdown(1);
            return;
        }
        Shutdown();
    }

    // One connection owns one operation. The idle deadline is only live between sessions.
    private static async Task ServeAsync(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        while (true)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, security);
            using (var idle = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                try { await pipe.WaitForConnectionAsync().WithCancellation(idle.Token); }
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
            string? request;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                request = await reader.ReadLineAsync().WithCancellation(timeout.Token);
            var args = (request ?? "").Split(' ');
            switch (args[0])
            {
                case "Shutdown" when args.Length == 1:
                    await writer.WriteLineAsync("Done");
                    return false;
                case "Capture" when args.Length == 6 && args[1].StartsWith(@"Local\NanoSnip_Frame_", StringComparison.Ordinal):
                    var bounds = new DesktopBounds(int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]));
                    var message = await CaptureAsync(bounds, args[1], writer);
                    await writer.WriteLineAsync("Done " + message);
                    break;
                case "Settings" when args.Length == 2:
                    await writer.WriteLineAsync("Ready");
                    var settings = SettingsService.Load();
                    settings.AutoStart = args[1] == "1";
                    async Task<string> RequestAsync(string command)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(command == "CheckUpdate" ? 10 : 5));
                        await writer.WriteLineAsync(command).WithCancellation(timeout.Token);
                        return await reader.ReadLineAsync().WithCancellation(timeout.Token) ?? throw new EndOfStreamException();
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
            await writer.WriteLineAsync("Error " + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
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
            if (layout.Status == TaskStatus.RanToCompletion) overlay.SetWindowLayout(layout.Result);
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
