using System.IO.MemoryMappedFiles;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NanoSnip.Models;
using NanoSnip.Services;
using NanoSnip.UI;
using System.Collections.ObjectModel;

internal static partial class Program
{
    private static int passed;

    [STAThread]
    public static int Main()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        int code = 1;
        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                HotkeyRules();
                await HotkeyControls();
                HotkeySave();
                await UpdateControls();
                CaptureSettings();
                await AutoSave();
                Geometry();
                History();
                Mapping();
                await PixelGrid();
                await StrokeExport();
                await LayersAndTools();
                await FailurePreview();
                await Cancellation();
                Console.WriteLine($"PASS {passed} groups");
                code = 0;
            }
            catch (Exception err) { Console.Error.WriteLine(err); }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
        });
        Dispatcher.Run();
        return code;
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private static void Pass(string name) => Console.WriteLine($"PASS {++passed} {name}");

    private static async Task UpdateControls()
    {
        Check(!new AppSettings().CheckUpdatesOnStartup &&
              SettingsService.Deserialize("{}")?.CheckUpdatesOnStartup == false, "offline defaults");
        var json = SettingsService.Serialize(new AppSettings { CheckUpdatesOnStartup = true });
        Check(json.Contains("\"CheckUpdatesOnStartup\":true") &&
              SettingsService.Deserialize(json)?.CheckUpdatesOnStartup == true, "update opt-in");
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<string>();
        var window = new SettingsWindow(new AppSettings(), cmd =>
        {
            requests.Add(cmd);
            return cmd == "CheckUpdate" ? result.Task : Task.FromResult("OK");
        });
        Check(window.StartupUpdateCheck.IsChecked == false && requests.Count == 1 &&
              requests[0].StartsWith("CheckHotkey "), "unexpected automatic check");
        Click(window.CheckUpdateButton);
        window.RecordKey(System.Windows.Input.Key.F1, System.Windows.Input.ModifierKeys.None);
        Check(!window.CheckUpdateButton.IsEnabled && window.UpdateStatus.Text.Contains("正在检查") &&
              requests.Count == 2 && requests[1] == "CheckUpdate", "parallel pipe request");
        result.SetResult("UpdateAvailable 1.3.0 https://github.com/stenpten/NanoSnip/releases/tag/v1.3.0");
        await window.PendingCheck;
        Check(window.DownloadButton.Visibility == Visibility.Visible && window.UpdateStatus.Text.Contains("v1.3.0")
              && requests.Last() == "CheckHotkey 0 90", "missing download link or queued probe");
        window.Close();
        foreach (var (reply, expected) in new[] {
            ("UpdateLatest 1.2.0", "已是最新版"),
            ("UpdateError 请检查网络", "请检查网络"),
            ("UpdateAvailable 1.3.0 https://example.org", "检查失败") })
        {
            var dialog = new SettingsWindow(new AppSettings(), cmd => Task.FromResult(cmd == "CheckUpdate" ? reply : "OK"));
            Click(dialog.CheckUpdateButton);
            await dialog.PendingCheck;
            Check(dialog.UpdateStatus.Text.Contains(expected) && dialog.DownloadButton.Visibility == Visibility.Collapsed
                  && dialog.CheckUpdateButton.IsEnabled, "update response " + reply);
            dialog.Close();
        }
        Pass("offline defaults, opt-in serialization, async update and pipe ordering");
    }

    private static void Geometry()
    {
        Point[][] paths = [
            [new(20, 20), new(60, 20)],
            [new(60, 20), new(20, 20)],
            [new(20, 20), new(60, 20), new(60, 20), new(20, 20)],
            [new(10, 10), new(70, 70), new(10, 70), new(70, 10)]
        ];
        foreach (var path in paths)
        {
            var g = AnnotationRenderer.BuildFastStrokeClipGeometry(path, 10);
            if (path.Length == 2)
                foreach (var x in new[] {14, 26, 40, 54, 66})
                    Check(g.FillContains(new Point(x, 20)), $"cap hole x={x}");
            for (int i = 1; i < path.Length; i++)
            {
                var d = path[i] - path[i - 1];
                var normal = d.Length == 0 ? new Vector(0, 1) : new Vector(d.Y, -d.X) / d.Length;
                for (int step = 0; step <= 100; step++)
                    for (int j = -9; j <= 9; j++)
                        Check(g.FillContains(path[i-1] + d * (step / 100.0) + normal * j), $"hole {i} {step} {j}");
            }
        }
        Pass("clockwise caps, reverse, repeated and crossed strokes");
    }

    private static void History()
    {
        List<AnnotationItem> items = [];
        var history = new EditHistory();
        var stroke = new AnnotationItem { Tool = AnnotationTool.Pen };
        stroke.AddPoint(new(10, 10));
        stroke.AddPoint(new(20, 20));
        history.Execute(new AddAnnotationCommand(items, stroke));
        var points = stroke.Points;
        var text = new AnnotationItem { Tool = AnnotationTool.Text, Text = "old" };
        history.Execute(new AddAnnotationCommand(items, text));
        history.Execute(new MoveAnnotationCommand(stroke, default, new Vector(80, 50)));
        Check(stroke.HitTest(new Point(90, 60)) && !stroke.HitTest(new Point(10, 10)), "translated hit");
        history.Execute(new EditTextCommand(text, new TextStyle("new", Colors.Blue, 28)));
        history.Execute(new RemoveAnnotationCommand(items, stroke));
        Check(items.Count == 1 && items[0] == text, "remove");
        history.Undo();
        Check(items[0] == stroke && items[1] == text, "restore order");
        history.Undo();
        history.Undo();
        Check(text.Text == "old" && stroke.Offset == default, "undo text and nudge");
        history.Execute(new MoveAnnotationCommand(stroke, default, default));
        Check(history.CanRedo, "no-op discards redo");
        history.Redo();
        history.Redo();
        Check(stroke.Offset == new Vector(80, 50) && text.Text == "new" && text.FontSize == 28, "redo");
        Check(ReferenceEquals(points, stroke.Points) && points[0] == new Point(10, 10), "point sharing");
        history.Execute(new RemoveAnnotationCommand(items, text));
        Check(!history.CanRedo, "history branch");
        while (history.CanUndo) history.Undo();
        Check(items.Count == 0, "undo all");
        Pass("add, move, text, remove, order, replay, branch, immutable stroke");
    }

    private static void Mapping()
    {
        string name = @"Local\NanoSnip_Frame_" + Guid.NewGuid().ToString("N");
        CapturedScreen copy;
        using (var mapping = MemoryMappedFile.CreateNew(name, 24))
        using (var view = mapping.CreateViewAccessor())
        {
            view.Write(12, 0x00112233);
            copy = ScreenCaptureService.FromMapping(name, new DesktopBounds(-50, -40, 3, 2));
            view.Write(12, 0);
        }
        using (copy)
        {
            Check(copy.VirtualLeft == -50 && copy.VirtualTop == -40 && copy.Image.IsFrozen &&
                copy.Image.Format == PixelFormats.Bgr32 && Blue(copy.Image, 0, 1) == 51, "mapping ownership");
        }
        Pass("top-down Bgr32 detached from closed mapping with negative origin");
    }

    private static CapturedScreen Screen(int w, int h, Func<int,int,byte> blue)
    {
        var pixels = new byte[w*h*4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) pixels[(y*w+x)*4] = blue(x,y);
        var source = BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,w*4);
        source.Freeze();
        return new CapturedScreen(-12,-7,source);
    }

    private static byte Blue(BitmapSource source, int x, int y)
    {
        byte[] b = new byte[4];
        source.CopyPixels(new Int32Rect(x,y,1,1), b, 4, 0);
        return b[0];
    }

    private static async Task PixelGrid()
    {
        using var screen = Screen(29, 25, (x,y) => (byte)(x*3+y*5));
        var task = screen.Effect(AnnotationTool.Mosaic);
        Check(task == screen.Effect(AnnotationTool.Mosaic), "task reuse");
        var small = await task;
        Check(small.PixelWidth == 3 && small.PixelHeight == 3 && small.IsFrozen, "12x size");
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            var rect = new Rect(3 / scale, 2 / scale, 26 / scale, 23 / scale);
            var mask = new AnnotationItem { Tool = AnnotationTool.Mosaic, IsBrushMode = false,
                Start = new Point(-2, -2), End = new Point(40, 40) };
            mask.MoveTo(new Vector(2, 1));
            var result = await AnnotationRenderer.RenderSelectionAsync(screen, rect, scale, scale, [mask]);
            Check(result.PixelWidth == 26 && result.PixelHeight == 23, "crop dimensions");
            for (int y = 2; y < 25; y++)
            for (int x = 3; x < 29; x++)
            {
                int x0 = x/12*12, y0 = y/12*12;
                int average = ((x0 + Math.Min(28, x0+11))*3 + (y0 + Math.Min(24, y0+11))*5) / 2;
                int actual = Blue(result, x-3, y-2);
                Check(actual == average, $"nearest grid DPI={scale}, {x},{y} expected {average}, actual {actual}");
            }
        }
        var crop = await AnnotationRenderer.RenderSelectionAsync(screen, new Rect(1.4, 2.4, 4.3, 5.3), 1, 1, []);
        Check(crop is CroppedBitmap && crop.IsFrozen && crop.PixelWidth == 5 && crop.PixelHeight == 6, "edge rounding");
        Pass("12x block means, partial edges, anchored nearest sampling at 4 DPIs, direct crop");
    }

    private static async Task StrokeExport()
    {
        foreach (var kind in new[] { AnnotationTool.Mosaic, AnnotationTool.Blur })
        {
            using var screen = Screen(96,48,(x,y) => (byte)((x+y)%2*240));
            var item = new AnnotationItem { Tool = kind, Thickness = 4 };
            item.AddPoint(new Point(20, 20));
            item.AddPoint(new Point(60, 20));
            item.FinishStroke();
            var output = await AnnotationRenderer.RenderSelectionAsync(screen, new Rect(0,0,96,48), 1,1,[item]);
            for (int x = 11; x < 70; x++)
                Check(Blue(output, x, 20) == 120, $"{kind} leak at {x}");
            Check(Blue(output, 90, 20) == 0, "unmasked pixel");
        }
        Pass("immediate mosaic and blur export covers every centerline pixel");
    }

    private static async Task LayersAndTools()
    {
        using var screen = Screen(96,96,(_,_)=>100);
        var canvas = new AnnotationCanvas();
        var items = new ObservableCollection<AnnotationItem>();
        var desktop = new Rect(0,0,96,96);
        canvas.Initialize(screen, desktop, 1, items);
        canvas.Refresh(desktop,true,true,null,null);
        Check(VisualTreeHelper.GetChildrenCount(canvas)==5, "visual layer count");
        foreach (double len in new[] {0, 0.1, 3.99, 4, 4.01, 6, 12, 36})
        foreach (double thickness in new[] {2.5,4,6.5})
            items.Add(new AnnotationItem {Tool=AnnotationTool.Arrow, Thickness=thickness, End=new Point(len,0)});
        foreach (var kind in ((AnnotationTool[])Enum.GetValues(typeof(AnnotationTool))).Skip(1))
        {
            var a = new AnnotationItem {Tool=kind, Text="文本", Start=new(12,12), End=new(60,60), IsBrushMode=false};
            a.AddPoint(a.Start);
            a.AddPoint(new Point(24,28));
            a.AddPoint(a.End);
            a.FinishStroke();
            items.Add(a);
        }
        var container = (ContainerVisual)VisualTreeHelper.GetChild(canvas,1);
        var first = container.Children[0];
        items[0].MoveTo(new Vector(10, 10));
        Check(first==container.Children[0] && ((DrawingVisual)first).Offset.X==10,"retained visual");
        await AnnotationRenderer.RenderSelectionAsync(screen, desktop,1,1,items);
        canvas.ClearSession();
        Check(VisualTreeHelper.GetChildrenCount(canvas)==0,"release visuals");
        Pass("short arrows, all tools, retained visual and cleanup");
    }

    private static async Task FailurePreview()
    {
        // A dispatcher-bound image cannot be read by the worker. Simulate a WIC read failure.
        var bound = new WriteableBitmap(20,20,96,96,PixelFormats.Bgr32,null);
        using var screen = new CapturedScreen(0,0,bound);
        var mask = new AnnotationItem { Tool=AnnotationTool.Mosaic, IsBrushMode=false, End=new Point(20,20) };
        var desktop = new Rect(0,0,20,20);
        try
        {
            await AnnotationRenderer.RenderSelectionAsync(screen,desktop,1,1,[mask]);
            throw new Exception("Failed effect should not export");
        }
        catch (InvalidOperationException) when (screen.Effect(mask.Tool).IsFaulted) { }
        var visual = new AnnotationVisual();
        AnnotationRenderer.Paint(visual,mask,screen,desktop,1);
        var output = new RenderTargetBitmap(20,20,96,96,PixelFormats.Pbgra32);
        output.Render(visual);
        var pixel = new byte[4];
        output.CopyPixels(new Int32Rect(8,8,1,1),pixel,4,0);
        Check(pixel.SequenceEqual(new byte[] {0,0,0,255}),"failed effect did not cover source");
        Pass("failed effect blocks export and paints an opaque fallback");
    }

    private static async Task Cancellation()
    {
        using var screen = Screen(20,20,(_,_)=>42);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            await AnnotationRenderer.RenderSelectionAsync(screen,new Rect(0,0,20,20),1,1,
                [new AnnotationItem { Tool=AnnotationTool.Blur }],cancel.Token);
            throw new InvalidOperationException("cancelled export returned original");
        }
        catch (OperationCanceledException) { }
        Pass("cancelled export returns no bitmap");
    }
}
