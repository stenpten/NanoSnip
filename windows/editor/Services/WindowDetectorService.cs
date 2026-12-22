using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using NanoSnip.Native;
using WpfRect = System.Windows.Rect;

namespace NanoSnip.Services;

public sealed class WindowDetectorService
{
    private readonly List<DetectedWindow> _windows = new();
    private readonly List<WpfRect> _monitors = new();

    private sealed class DetectedWindow
    {
        public WpfRect Bounds { get; init; }
        public List<WpfRect> Children { get; init; } = new();
    }

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Windows.UI.Core.CoreWindow",
        "EdgeUiInputTopWndClass",
        "Shell_SecondaryTrayWnd"
    };

    public void CaptureWindowLayout(int virtualLeft, int virtualTop, int virtualWidth, int virtualHeight)
    {
        _windows.Clear();
        _monitors.Clear();

        var virtualBounds = new WpfRect(0, 0, virtualWidth, virtualHeight);

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref NativeMethods.RECT bounds, IntPtr data) =>
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return true;
            var r = new WpfRect(bounds.Left - virtualLeft, bounds.Top - virtualTop, bounds.Width, bounds.Height);
            r.Intersect(virtualBounds);
            if (!r.IsEmpty && r.Width > 0 && r.Height > 0) _monitors.Add(r);
            return true;
        }, IntPtr.Zero);

        using var process = Process.GetCurrentProcess();
        int ownPid = process.Id;
        var classBuf = new StringBuilder(128);
        var sw = Stopwatch.StartNew();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (sw.ElapsedMilliseconds > 120) return false;
            NativeMethods.GetWindowThreadProcessId(hWnd, out int pid);
            if (pid == ownPid) return true;
            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd)) return true;

            if (NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            classBuf.Clear();
            NativeMethods.GetClassName(hWnd, classBuf, classBuf.Capacity);
            string cls = classBuf.ToString();
            if (IgnoredClasses.Contains(cls)) return true;

            if (!TryGetRealBounds(hWnd, out var rect)) return true;

            var rel = new WpfRect(
                rect.Left - virtualLeft,
                rect.Top - virtualTop,
                rect.Width,
                rect.Height);
            rel.Intersect(virtualBounds);

            if (rel.IsEmpty || rel.Width < 24 || rel.Height < 24) return true;

            // Collect visible child panes inside this top-level window for finer Feishu-like snapping
            var children = new List<WpfRect>();
            int childCount = 0;
            NativeMethods.EnumChildWindows(hWnd, (child, _) =>
            {
                if (childCount >= 40 || sw.ElapsedMilliseconds > 120) return false;
                if (!NativeMethods.IsWindowVisible(child)) return true;
                if (!NativeMethods.GetWindowRect(child, out var cRect)) return true;

                if (cRect.Width <= 0 || cRect.Height <= 0) return true;
                var cRel = new WpfRect(
                    cRect.Left - virtualLeft,
                    cRect.Top - virtualTop,
                    cRect.Width,
                    cRect.Height);
                cRel.Intersect(rel);

                if (!cRel.IsEmpty && cRel.Width >= 32 && cRel.Height >= 24)
                {
                    // Only keep child rects smaller than parent (avoid redundant copies of parent frame)
                    if (cRel.Width < rel.Width - 6 || cRel.Height < rel.Height - 6)
                    {
                        children.Add(cRel);
                        childCount++;
                    }
                }
                return true;
            }, IntPtr.Zero);

            // Prefer smallest containing child first
            children.Sort((a, b) => (a.Width * a.Height).CompareTo(b.Width * b.Height));

            _windows.Add(new DetectedWindow
            {
                Bounds = rel,
                Children = children
            });
            return true;
        }, IntPtr.Zero);
    }

    public WpfRect DetectAtPhysicalPoint(double px, double py)
    {
        var pt = new System.Windows.Point(px, py);

        // Windows are already in top-to-bottom Z-order from EnumWindows
        foreach (var win in _windows)
        {
            if (win.Bounds.Contains(pt))
            {
                // Try snapping to a meaningful inner child pane first
                foreach (var child in win.Children)
                {
                    if (child.Contains(pt))
                    {
                        return child;
                    }
                }
                return win.Bounds;
            }
        }

        foreach (var mon in _monitors)
        {
            if (mon.Contains(pt)) return mon;
        }

        return _monitors.Count > 0 ? _monitors[0] : WpfRect.Empty;
    }

    private static bool TryGetRealBounds(IntPtr hWnd, out NativeMethods.RECT rect)
    {
        int hr = NativeMethods.DwmGetWindowAttribute(
            hWnd,
            NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
            out rect,
            Marshal.SizeOf<NativeMethods.RECT>());

        if (hr == 0 && rect.Width > 0 && rect.Height > 0)
            return true;

        return NativeMethods.GetWindowRect(hWnd, out rect) && rect.Width > 0 && rect.Height > 0;
    }
}
