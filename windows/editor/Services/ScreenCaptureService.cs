using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static NanoSnip.Native.NativeMethods;

namespace NanoSnip.Services;

public readonly record struct DesktopBounds(int Left, int Top, int Width, int Height)
{
    public int Stride => checked(Width * 4);
    public int ByteCount => Width > 0 && Height > 0 ? checked(Stride * Height)
        : throw new ArgumentOutOfRangeException(nameof(Width));
}

public static class ScreenCaptureService
{
    public static DesktopBounds Desktop => new(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
        GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

    private static CapturedScreen CopyFrame(DesktopBounds bounds, IntPtr bits)
    {
        var image = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32,
            null, bits, bounds.ByteCount, bounds.Stride);
        image.Freeze();
        return new CapturedScreen(bounds.Left, bounds.Top, image);
    }

    public static CapturedScreen FromMapping(string name, DesktopBounds bounds)
    {
        using var file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        using var view = file.CreateViewAccessor(0, bounds.ByteCount, MemoryMappedFileAccess.Read);
        // Offset zero is allocation-granularity aligned. The view stays open through the WIC copy.
        return CopyFrame(bounds, view.SafeMemoryMappedViewHandle.DangerousGetHandle());
    }

    public static CapturedScreen CaptureVirtualScreen(DesktopBounds bounds)
    {
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(), Width = bounds.Width, Height = -bounds.Height,
            Planes = 1, BitCount = 32, SizeImage = (uint)bounds.ByteCount
        };
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new Win32Exception();
        IntPtr memory = IntPtr.Zero, dib = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(dc);
            if (memory == IntPtr.Zero) throw new Win32Exception();
            dib = CreateDIBSection(dc, ref header, 0, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) throw new Win32Exception();
            previous = SelectObject(memory, dib);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw new Win32Exception();
            if (!BitBlt(memory, 0, 0, bounds.Width, bounds.Height, dc, bounds.Left, bounds.Top, SRCCOPY | CAPTUREBLT)
                || !GdiFlush()) throw new Win32Exception();
            return CopyFrame(bounds, bits);
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(memory, previous);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, dc);
        }
    }
}
