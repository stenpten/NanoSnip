using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NanoSnip.Models;

namespace NanoSnip.Services;

public sealed class CapturedScreen(int left, int top, BitmapSource image) : IDisposable
{
    public const int MosaicBlock = 12;
    public int VirtualLeft { get; } = left;
    public int VirtualTop { get; } = top;
    public int PixelWidth => Image.PixelWidth;
    public int PixelHeight => Image.PixelHeight;
    private BitmapSource? _image = image;
    public BitmapSource Image => _image ?? throw new ObjectDisposedException(nameof(CapturedScreen));

    private readonly CancellationTokenSource _session = new();
    private Task<BitmapSource>? _mosaic, _blur;

    // Only the UI thread requests tasks. Workers only need a frozen image and token.
    public Task<BitmapSource> Effect(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Mosaic => _mosaic ??= Start(Image, MosaicBlock, _session.Token),
        AnnotationTool.Blur => _blur ??= Start(Image, 4, _session.Token),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    private static Task<BitmapSource> Start(BitmapSource source, int block, CancellationToken token) =>
        Task.Run(() => Downsample(source, block, token), token);

    private static BitmapSource Downsample(BitmapSource source, int block, CancellationToken token)
    {
        int width = source.PixelWidth, height = source.PixelHeight;
        int w = (width + block - 1) / block, h = (height + block - 1) / block;
        var stripe = new byte[checked(width * 4 * block)];
        var result = new byte[checked(w * h * 4)];
        for (int y = 0; y < height; y += block)
        {
            token.ThrowIfCancellationRequested();
            int rows = Math.Min(block, height - y);
            source.CopyPixels(new Int32Rect(0, y, width, rows), stripe, width * 4, 0);
            for (int x = 0; x < width; x += block)
            {
                int cols = Math.Min(block, width - x), count = rows * cols;
                int b = 0, g = 0, r = 0;
                for (int row = 0; row < rows; row++)
                {
                    int start = (row * width + x) * 4;
                    for (int i = start; i < start + cols * 4; i += 4)
                    {
                        b += stripe[i];
                        g += stripe[i + 1];
                        r += stripe[i + 2];
                    }
                }
                int dest = (y / block * w + x / block) * 4;
                result[dest] = (byte)(b / count);
                result[dest + 1] = (byte)(g / count);
                result[dest + 2] = (byte)(r / count);
            }
        }
        if (block != MosaicBlock) Blur(result, w, h, token);
        token.ThrowIfCancellationRequested();
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, result, w * 4);
        bitmap.Freeze();
        return bitmap;
    }

    // Two separable radius-3 passes. Accumulate columns in row order for locality.
    private static void Blur(byte[] pixels, int w, int h, CancellationToken token)
    {
        int stride = w * 4;
        var temp = new byte[pixels.Length];
        var sums = new int[stride];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int c = 0; c < 3; c++)
                {
                    int start = y * stride + c, sum = 0;
                    for (int k = -3; k <= 3; k++)
                        sum += pixels[start + Compat.Clamp(k, 0, w - 1) * 4];
                    for (int x = 0; x < w; x++)
                    {
                        temp[start + x * 4] = (byte)(sum / 7);
                        sum += pixels[start + Math.Min(x + 4, w - 1) * 4]
                            - pixels[start + Math.Max(0, x - 3) * 4];
                    }
                }
            }
            Array.Clear(sums, 0, sums.Length);
            for (int k = -3; k <= 3; k++)
            {
                int row = Compat.Clamp(k, 0, h - 1) * stride;
                for (int i = 0; i < stride; i++) sums[i] += temp[row + i];
            }
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                int add = Math.Min(y + 4, h - 1) * stride, remove = Math.Max(0, y - 3) * stride;
                for (int i = 0; i < stride; i++)
                {
                    pixels[y * stride + i] = (byte)(sums[i] / 7);
                    sums[i] += temp[add + i] - temp[remove + i];
                }
            }
        }
    }

    public void Dispose()
    {
        if (_image == null) return;
        _image = null;
        _session.Cancel();
        _session.Dispose();
        _mosaic = _blur = null;
    }
}
