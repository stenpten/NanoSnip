using System.Collections.Immutable;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace NanoSnip.Models;

public enum AnnotationTool
{
    None,
    Rectangle,
    Ellipse,
    Arrow,
    Pen,
    Highlighter,
    Mosaic,
    Blur,
    Number,
    Text
}

public sealed class AnnotationItem
{
    public AnnotationTool Tool { get; set; }
    public WpfPoint Start { get; set; }
    public WpfPoint End { get; set; }
    private List<WpfPoint>? _samples;
    public IReadOnlyList<WpfPoint> Points { get; private set; } = ImmutableArray<WpfPoint>.Empty;
    public void AddPoint(WpfPoint point)
    {
        if (_samples == null && Points.Count > 0) throw new InvalidOperationException("Stroke is finished.");
        _samples ??= new();
        _samples.Add(point);
        Points = _samples;
    }

    public void FinishStroke()
    {
        if (_samples == null) return;
        Points = _samples.ToImmutableArray();
        _samples = null;
    }

    public bool IsEffect => Tool is AnnotationTool.Mosaic or AnnotationTool.Blur;
    public Vector Offset { get; private set; }
    internal event Action<AnnotationItem>? Changed;
    internal void MoveTo(Vector offset)
    {
        Offset = offset;
        Changed?.Invoke(this);
    }

    internal TextStyle TextState
    {
        get => new(Text, Color, FontSize);
        set
        {
            (Text, Color, FontSize) = value;
            Changed?.Invoke(this);
        }
    }
    public WpfColor Color { get; set; } = WpfColor.FromRgb(0xF5, 0x4A, 0x45);
    public double Thickness { get; set; } = 3.0;
    public double FontSize { get; set; } = 20.0;
    public string Text { get; set; } = string.Empty;
    public int NumberValue { get; set; } = 1;
    public bool IsBrushMode { get; set; } = true; // Used by Mosaic / Blur

    public WpfRect GetBounds(double pixelsPerDip = 1.0)
    {
        var bounds = LocalBounds(pixelsPerDip);
        if (!bounds.IsEmpty) bounds.Offset(Offset);
        return bounds;
    }

    private WpfRect LocalBounds(double pixelsPerDip)
    {
        switch (Tool)
        {
            case AnnotationTool.Rectangle:
            case AnnotationTool.Ellipse:
            case AnnotationTool.Arrow:
                {
                    double x = Math.Min(Start.X, End.X);
                    double y = Math.Min(Start.Y, End.Y);
                    double w = Math.Abs(End.X - Start.X);
                    double h = Math.Abs(End.Y - Start.Y);
                    double pad = Math.Max(Thickness * 2, 8);
                    return new WpfRect(x - pad, y - pad, w + pad * 2, h + pad * 2);
                }

            case AnnotationTool.Mosaic:
            case AnnotationTool.Blur:
                if (!IsBrushMode)
                {
                    double x = Math.Min(Start.X, End.X);
                    double y = Math.Min(Start.Y, End.Y);
                    return new WpfRect(x, y, Math.Abs(End.X - Start.X), Math.Abs(End.Y - Start.Y));
                }
                return GetPointsBounds(GetBrushWidth() / 2.0);

            case AnnotationTool.Pen:
                return GetPointsBounds(Math.Max(Thickness, 5));

            case AnnotationTool.Highlighter:
                return GetPointsBounds(GetBrushWidth() / 2.0);

            case AnnotationTool.Number:
                {
                    double r = GetNumberRadius();
                    double minX = Math.Min(Start.X - r, End.X);
                    double minY = Math.Min(Start.Y - r, End.Y);
                    double maxX = Math.Max(Start.X + r, End.X);
                    double maxY = Math.Max(Start.Y + r, End.Y);
                    return new WpfRect(minX - 4, minY - 4, (maxX - minX) + 8, (maxY - minY) + 8);
                }

            case AnnotationTool.Text:
                {
                    var ft = CreateFormattedText(pixelsPerDip);
                    return new WpfRect(Start.X - 4, Start.Y - 4, Math.Max(ft.WidthIncludingTrailingWhitespace, 20) + 8, Math.Max(ft.Height, FontSize) + 8);
                }

            default:
                return WpfRect.Empty;
        }
    }

    public double GetBrushWidth()
    {
        return Tool switch
        {
            AnnotationTool.Highlighter => Thickness * 5.2,
            AnnotationTool.Mosaic or AnnotationTool.Blur => Thickness * 6.0,
            _ => Thickness
        };
    }

    public double GetNumberRadius()
    {
        return Thickness switch
        {
            <= 2.5 => 12.0,
            <= 4.5 => 14.5,
            _ => 17.5
        };
    }

    public FormattedText CreateFormattedText(double pixelsPerDip)
    {
        var typeface = new Typeface(
            new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI, PingFang SC"),
            FontStyles.Normal,
            FontWeights.SemiBold,
            FontStretches.Normal);

        return new FormattedText(
            string.IsNullOrEmpty(Text) ? " " : Text,
            CultureInfo.CurrentUICulture,
            System.Windows.FlowDirection.LeftToRight,
            typeface,
            FontSize,
            new SolidColorBrush(Color),
            pixelsPerDip);
    }

    public bool HitTest(WpfPoint pt, double pixelsPerDip = 1.0)
    {
        pt -= Offset;
        double tol = Math.Max(Thickness + 6, 9);
        switch (Tool)
        {
            case AnnotationTool.Rectangle:
                {
                    var r = new WpfRect(Start, End);
                    var outer = WpfRect.Inflate(r, tol, tol);
                    if (!outer.Contains(pt)) return false;
                    if (r.Width <= tol * 2 || r.Height <= tol * 2) return true;
                    var inner = WpfRect.Inflate(r, -tol, -tol);
                    return !inner.Contains(pt);
                }

            case AnnotationTool.Ellipse:
                {
                    var r = new WpfRect(Start, End);
                    if (r.Width < 2 || r.Height < 2) return Distance(pt, Start) <= tol;
                    double rx = r.Width / 2.0;
                    double ry = r.Height / 2.0;
                    double cx = r.X + rx;
                    double cy = r.Y + ry;
                    double dx = pt.X - cx;
                    double dy = pt.Y - cy;
                    double normOuter = (dx * dx) / ((rx + tol) * (rx + tol)) + (dy * dy) / ((ry + tol) * (ry + tol));
                    if (normOuter > 1.0) return false;
                    if (rx <= tol || ry <= tol) return true;
                    double normInner = (dx * dx) / ((rx - tol) * (rx - tol)) + (dy * dy) / ((ry - tol) * (ry - tol));
                    return normInner >= 1.0;
                }

            case AnnotationTool.Arrow:
                return DistanceToSegment(pt, Start, End) <= Math.Max(tol, Thickness * 2.5);

            case AnnotationTool.Pen:
            case AnnotationTool.Highlighter:
                return HitTestPolyline(pt, Math.Max(GetBrushWidth() / 2.0 + 4, 8));

            case AnnotationTool.Mosaic:
            case AnnotationTool.Blur:
                if (!IsBrushMode)
                {
                    var r = new WpfRect(Start, End);
                    return r.Contains(pt);
                }
                return HitTestPolyline(pt, GetBrushWidth() / 2.0 + 4);

            case AnnotationTool.Number:
                {
                    double r = GetNumberRadius() + 4;
                    if (Distance(pt, Start) <= r) return true;
                    if (Distance(Start, End) >= r)
                    {
                        return DistanceToSegment(pt, Start, End) <= 8;
                    }
                    return false;
                }

            case AnnotationTool.Text:
                return LocalBounds(pixelsPerDip).Contains(pt);

            default:
                return false;
        }
    }

    private WpfRect? _strokeBounds;
    private WpfRect GetPointsBounds(double pad)
    {
        if (Points.Count == 0) return WpfRect.Empty;
        if (_strokeBounds is { } bounds) return bounds;
        double minX = Points[0].X, maxX = Points[0].X;
        double minY = Points[0].Y, maxY = Points[0].Y;
        for (int i = 1; i < Points.Count; i++)
        {
            if (Points[i].X < minX) minX = Points[i].X;
            if (Points[i].X > maxX) maxX = Points[i].X;
            if (Points[i].Y < minY) minY = Points[i].Y;
            if (Points[i].Y > maxY) maxY = Points[i].Y;
        }
        var result = new WpfRect(minX - pad, minY - pad, (maxX - minX) + pad * 2, (maxY - minY) + pad * 2);
        if (_samples == null) _strokeBounds = result;
        return result;
    }

    private bool HitTestPolyline(WpfPoint pt, double threshold)
    {
        if (Points.Count == 0) return false;
        if (Points.Count == 1) return Distance(pt, Points[0]) <= threshold;
        for (int i = 1; i < Points.Count; i++)
        {
            if (DistanceToSegment(pt, Points[i - 1], Points[i]) <= threshold)
                return true;
        }
        return false;
    }

    public static double Distance(WpfPoint a, WpfPoint b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double DistanceToSegment(WpfPoint p, WpfPoint a, WpfPoint b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6) return Distance(p, a);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
        var proj = new WpfPoint(a.X + t * dx, a.Y + t * dy);
        return Distance(p, proj);
    }
}
