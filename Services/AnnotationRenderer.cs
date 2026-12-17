using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NanoSnip.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace NanoSnip.Services;

// Unlike UIElement, a bare DrawingVisual does not forward the attached
// RenderOptions.BitmapScalingMode property to the compositor.
internal sealed class AnnotationVisual : DrawingVisual
{
    public BitmapScalingMode Sampling { set => VisualBitmapScalingMode = value; }
}

public static class AnnotationRenderer
{
    private static readonly Brush PendingBrush = CreatePendingBrush();

    private static Brush CreatePendingBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(175, 68, 82, 108));
        brush.Freeze();
        return brush;
    }

    internal static void Paint(AnnotationVisual visual, AnnotationItem item, CapturedScreen screen,
        WpfRect desktop, double pixelsPerDip, bool exporting = false)
    {
        visual.Offset = item.Offset;
        visual.Sampling = item.Tool == AnnotationTool.Mosaic
            ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear;
        using var dc = visual.RenderOpen();
        switch (item.Tool)
        {
            case AnnotationTool.Rectangle:
                DrawRectangle(dc, item);
                break;
            case AnnotationTool.Ellipse:
                DrawEllipse(dc, item);
                break;
            case AnnotationTool.Arrow:
                DrawFeishuArrow(dc, item);
                break;
            case AnnotationTool.Pen:
                DrawSmoothStroke(dc, item, item.Color, item.Thickness);
                break;
            case AnnotationTool.Highlighter:
                {
                    var hlColor = WpfColor.FromArgb(110, item.Color.R, item.Color.G, item.Color.B);
                    DrawSmoothStroke(dc, item, hlColor, item.GetBrushWidth());
                }
                break;
            case AnnotationTool.Mosaic:
            case AnnotationTool.Blur:
                var task = screen.Effect(item.Tool);
                if (exporting && !task.IsCompletedSuccessfully)
                    throw new InvalidOperationException("打码效果尚未完成，已阻止导出。");
                DrawMaskedEffect(dc, item, task, desktop, screen.PixelWidth, screen.PixelHeight);
                break;
            case AnnotationTool.Number:
                DrawNumberBadge(dc, item, pixelsPerDip);
                break;
            case AnnotationTool.Text:
                DrawText(dc, item, pixelsPerDip);
                break;
        }
    }

    private static void DrawRectangle(DrawingContext dc, AnnotationItem item)
    {
        var rect = new WpfRect(item.Start, item.End);
        if (rect.Width < 1 && rect.Height < 1) return;

        var brush = new SolidColorBrush(item.Color);
        brush.Freeze();
        var pen = new WpfPen(brush, item.Thickness)
        {
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawRoundedRectangle(null, pen, rect, 2, 2);
    }

    private static void DrawEllipse(DrawingContext dc, AnnotationItem item)
    {
        var rect = new WpfRect(item.Start, item.End);
        if (rect.Width < 1 && rect.Height < 1) return;

        var brush = new SolidColorBrush(item.Color);
        brush.Freeze();
        var pen = new WpfPen(brush, item.Thickness);
        pen.Freeze();

        var center = new WpfPoint(rect.X + rect.Width / 2.0, rect.Y + rect.Height / 2.0);
        dc.DrawEllipse(null, pen, center, rect.Width / 2.0, rect.Height / 2.0);
    }

    private static void DrawFeishuArrow(DrawingContext dc, AnnotationItem item)
    {
        double dx = item.End.X - item.Start.X;
        double dy = item.End.Y - item.Start.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 4) return;

        // Unit vector along arrow and perpendicular vector
        double ux = dx / length;
        double uy = dy / length;
        double px = -uy;
        double py = ux;

        // Feishu-style tapered filled wedge arrow (safe for all lengths, including very short drags)
        double maxHeadLen = Math.Max(2.0, Math.Min(36.0, length * 0.65));
        double minHeadLen = Math.Min(item.Thickness * 4.0, maxHeadLen);
        double headLen = Math.Clamp(item.Thickness * 4.4 + length * 0.06, minHeadLen, maxHeadLen);
        double headHalfW = headLen * 0.44;
        double neckHalfW = Math.Min(headHalfW * 0.6, Math.Max(item.Thickness * 0.68, 1.8));
        double tailHalfW = Math.Min(neckHalfW * 0.5, Math.Max(item.Thickness * 0.25, 0.8));

        double neckDist = Math.Max(0, length - headLen * 0.78);
        double baseDist = Math.Max(0, length - headLen);

        var pTailL = new WpfPoint(item.Start.X + px * tailHalfW, item.Start.Y + py * tailHalfW);
        var pTailR = new WpfPoint(item.Start.X - px * tailHalfW, item.Start.Y - py * tailHalfW);
        var pNeckL = new WpfPoint(item.Start.X + ux * neckDist + px * neckHalfW, item.Start.Y + uy * neckDist + py * neckHalfW);
        var pNeckR = new WpfPoint(item.Start.X + ux * neckDist - px * neckHalfW, item.Start.Y + uy * neckDist - py * neckHalfW);
        var pWingL = new WpfPoint(item.Start.X + ux * baseDist + px * headHalfW, item.Start.Y + uy * baseDist + py * headHalfW);
        var pWingR = new WpfPoint(item.Start.X + ux * baseDist - px * headHalfW, item.Start.Y + uy * baseDist - py * headHalfW);
        var pTip = item.End;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(pTailL, isFilled: true, isClosed: true);
            ctx.LineTo(pNeckL, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pWingL, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pTip, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pWingR, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pNeckR, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(pTailR, isStroked: false, isSmoothJoin: false);
        }
        geom.Freeze();

        var brush = new SolidColorBrush(item.Color);
        brush.Freeze();
        dc.DrawGeometry(brush, null, geom);
    }

    private static void DrawSmoothStroke(DrawingContext dc, AnnotationItem item, WpfColor color, double thickness)
    {
        if (item.Points.Count == 0) return;

        var brush = new SolidColorBrush(color);
        brush.Freeze();

        if (item.Points.Count == 1)
        {
            dc.DrawEllipse(brush, null, item.Points[0], thickness / 2.0, thickness / 2.0);
            return;
        }

        var geom = BuildSmoothPathGeometry(item.Points);
        var pen = new WpfPen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();

        dc.DrawGeometry(null, pen, geom);
    }

    private static StreamGeometry BuildSmoothPathGeometry(IReadOnlyList<WpfPoint> pts)
    {
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            for (int i = 1; i < pts.Count - 1; i++)
            {
                var mid = pts[i] + (pts[i + 1] - pts[i]) * 0.5;
                ctx.QuadraticBezierTo(pts[i], mid, true, true);
            }
            ctx.LineTo(pts[^1], true, true);
        }
        geom.Freeze();
        return geom;
    }

    private static void DrawMaskedEffect(DrawingContext dc, AnnotationItem item, Task<BitmapSource> task,
        WpfRect desktop, int width, int height)
    {
        Geometry clip = item.IsBrushMode
            ? BuildFastStrokeClipGeometry(item.Points, Math.Max(4, item.GetBrushWidth() / 2))
            : new RectangleGeometry(new WpfRect(item.Start, item.End));
        clip.Freeze();
        if (!task.IsCompletedSuccessfully)
        {
            dc.DrawGeometry(task.IsCompleted ? Brushes.Black : PendingBrush, null, clip);
            return;
        }

        var bitmap = task.Result;
        // Move only the clip. The sampled image stays anchored to virtual desktop pixel (0,0).
        desktop.Offset(-item.Offset);
        var target = desktop;
        if (item.Tool == AnnotationTool.Mosaic)
        {
            target.Width = bitmap.PixelWidth * CapturedScreen.MosaicBlock * desktop.Width / width;
            target.Height = bitmap.PixelHeight * CapturedScreen.MosaicBlock * desktop.Height / height;
        }
        dc.PushClip(new RectangleGeometry(desktop));
        dc.PushClip(clip);
        dc.DrawImage(bitmap, target);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>
    /// Fast O(N) brush stroke clip geometry using capsules + discs.
    /// Avoids WPF GetWidenedPathGeometry O(N^2) self-intersection stalls on long strokes.
    /// </summary>
    internal static StreamGeometry BuildFastStrokeClipGeometry(IReadOnlyList<WpfPoint> pts, double radius)
    {
        var geom = new StreamGeometry { FillRule = FillRule.Nonzero };
        using var ctx = geom.Open();

        // Draw circular cap at first point
        AppendCircle(ctx, pts[0], radius);

        for (int i = 1; i < pts.Count; i++)
        {
            var a = pts[i - 1];
            var b = pts[i];
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 0)
            {
                double px = -dy / len * radius;
                double py = dx / len * radius;

                // Match the clockwise discs so Nonzero cannot cancel their overlap.
                ctx.BeginFigure(new WpfPoint(a.X - px, a.Y - py), true, true);
                ctx.LineTo(new WpfPoint(b.X - px, b.Y - py), false, false);
                ctx.LineTo(new WpfPoint(b.X + px, b.Y + py), false, false);
                ctx.LineTo(new WpfPoint(a.X + px, a.Y + py), false, false);
            }
            AppendCircle(ctx, b, radius);
        }

        return geom;
    }

    private static void AppendCircle(StreamGeometryContext ctx, WpfPoint center, double r)
    {
        var top = new WpfPoint(center.X, center.Y - r);
        var bottom = new WpfPoint(center.X, center.Y + r);
        var size = new System.Windows.Size(r, r);

        ctx.BeginFigure(top, true, true);
        ctx.ArcTo(bottom, size, 0, false, SweepDirection.Clockwise, false, false);
        ctx.ArcTo(top, size, 0, false, SweepDirection.Clockwise, false, false);
    }

    private static void DrawNumberBadge(DrawingContext dc, AnnotationItem item, double pixelsPerDip)
    {
        double r = item.GetNumberRadius();
        var center = item.Start;
        var fill = new SolidColorBrush(item.Color);
        fill.Freeze();

        var outlineColor = (item.Color.R + item.Color.G + item.Color.B > 650)
            ? WpfColor.FromRgb(0x1F, 0x23, 0x29)
            : Colors.White;
        var whitePen = new WpfPen(new SolidColorBrush(outlineColor), 1.8);
        whitePen.Freeze();

        // Optional Feishu-style pointer tail when dragged from circle center
        double dist = AnnotationItem.Distance(center, item.End);
        if (dist > r + 8)
        {
            double ux = (item.End.X - center.X) / dist;
            double uy = (item.End.Y - center.Y) / dist;
            double px = -uy;
            double py = ux;

            double halfBase = r * 0.42;
            var p1 = new WpfPoint(center.X + px * halfBase, center.Y + py * halfBase);
            var p2 = new WpfPoint(center.X - px * halfBase, center.Y - py * halfBase);

            var tail = new StreamGeometry();
            using (var ctx = tail.Open())
            {
                ctx.BeginFigure(p1, true, true);
                ctx.LineTo(item.End, true, false);
                ctx.LineTo(p2, true, false);
            }
            tail.Freeze();

            dc.DrawGeometry(fill, whitePen, tail);
        }

        // Subtle shadow circle
        var shadowBrush = new SolidColorBrush(WpfColor.FromArgb(45, 0, 0, 0));
        shadowBrush.Freeze();
        dc.DrawEllipse(shadowBrush, null, new WpfPoint(center.X, center.Y + 1.5), r + 1.2, r + 1.2);

        // Main numbered badge circle
        dc.DrawEllipse(fill, whitePen, center, r, r);

        var textColor = (item.Color.R * 0.299 + item.Color.G * 0.587 + item.Color.B * 0.114 > 190)
            ? WpfColor.FromRgb(0x1F, 0x23, 0x29)
            : Colors.White;
        var textBrush = new SolidColorBrush(textColor);
        textBrush.Freeze();

        string label = item.NumberValue.ToString(CultureInfo.InvariantCulture);
        double fontSize = label.Length >= 2 ? r * 0.95 : r * 1.15;
        var ft = new FormattedText(
            label,
            CultureInfo.InvariantCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(new System.Windows.Media.FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            fontSize,
            textBrush,
            pixelsPerDip);

        var textOrigin = new WpfPoint(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0 - 0.5);
        dc.DrawText(ft, textOrigin);
    }

    private static void DrawText(DrawingContext dc, AnnotationItem item, double pixelsPerDip)
    {
        if (string.IsNullOrEmpty(item.Text)) return;

        // Subtle drop shadow for crisp readability on both light and dark backgrounds
        var shadowColor = (item.Color.R + item.Color.G + item.Color.B < 180)
            ? WpfColor.FromArgb(140, 255, 255, 255)
            : WpfColor.FromArgb(110, 0, 0, 0);

        var typeface = new Typeface(
            new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI, PingFang SC"),
            FontStyles.Normal,
            FontWeights.SemiBold,
            FontStretches.Normal);

        var shadowFt = new FormattedText(
            item.Text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            item.FontSize,
            new SolidColorBrush(shadowColor),
            pixelsPerDip);

        dc.DrawText(shadowFt, new WpfPoint(item.Start.X + 1, item.Start.Y + 1));

        var mainFt = item.CreateFormattedText(pixelsPerDip);
        dc.DrawText(mainFt, item.Start);
    }

    /// <summary>
    /// Renders the selected region at 1:1 native physical screen resolution with all vector annotations.
    /// </summary>
    public static async Task<BitmapSource> RenderSelectionAsync(
        CapturedScreen screen,
        WpfRect selectionLogical,
        double dpiScaleX,
        double dpiScaleY,
        IReadOnlyList<AnnotationItem> annotations,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        int physX = Math.Clamp((int)Math.Round(selectionLogical.Left * dpiScaleX), 0, screen.PixelWidth - 1);
        int physY = Math.Clamp((int)Math.Round(selectionLogical.Top * dpiScaleY), 0, screen.PixelHeight - 1);
        int physW = Math.Clamp((int)Math.Round(selectionLogical.Right * dpiScaleX), physX + 1, screen.PixelWidth) - physX;
        int physH = Math.Clamp((int)Math.Round(selectionLogical.Bottom * dpiScaleY), physY + 1, screen.PixelHeight) - physY;
        if (annotations.Count == 0)
        {
            var crop = new CroppedBitmap(screen.Image, new Int32Rect(physX, physY, physW, physH));
            crop.Freeze();
            return crop;
        }

        // The editor disables input while exporting. Await both tasks before creating any output.
        var effects = annotations.Where(a => a.IsEffect).Select(a => a.Tool).Distinct().Select(screen.Effect);
        await Task.WhenAll(effects).WaitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        var desktop = new WpfRect(0, 0, screen.PixelWidth / dpiScaleX, screen.PixelHeight / dpiScaleY);
        var visual = new ContainerVisual
        {
            Transform = new MatrixTransform(dpiScaleX, 0, 0, dpiScaleY, -physX, -physY)
        };
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen()) dc.DrawImage(screen.Image, desktop);
        visual.Children.Add(background);
        foreach (var item in annotations)
        {
            var layer = new AnnotationVisual();
            Paint(layer, item, screen, desktop, dpiScaleX, exporting: true);
            visual.Children.Add(layer);
        }

        var rtb = new RenderTargetBitmap(physW, physH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public static void CopyToClipboard(BitmapSource bitmap)
    {
        // Put both standard Bitmap and PNG stream on clipboard for maximum app compatibility
        var dataObj = new System.Windows.DataObject();
        dataObj.SetImage(bitmap);

        using var pngStream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(pngStream);
        pngStream.Position = 0;
        dataObj.SetData("PNG", pngStream);

        System.Windows.Clipboard.SetDataObject(dataObj, true);
    }

    public static void SaveToFile(BitmapSource bitmap, string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        BitmapEncoder encoder = ext is ".jpg" or ".jpeg"
            ? new JpegBitmapEncoder { QualityLevel = 95 }
            : new PngBitmapEncoder();

        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        encoder.Save(fs);
    }
}
