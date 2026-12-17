using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using NanoSnip.Models;
using NanoSnip.Services;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace NanoSnip.UI;

public sealed class AnnotationCanvas : FrameworkElement
{
    private static readonly WpfBrush MaskBrush;
    private static readonly WpfPen SelectionBorderPen;
    private static readonly WpfPen HoverWindowBorderPen;
    private static readonly WpfPen SelectedAnnotationPen;
    private static readonly WpfBrush HandleFillBrush;
    private static readonly WpfPen HandleStrokePen;

    static AnnotationCanvas()
    {
        MaskBrush = new SolidColorBrush(WpfColor.FromArgb(0x70, 0x00, 0x00, 0x00));
        MaskBrush.Freeze();

        var blueBrush = new SolidColorBrush(WpfColor.FromRgb(0x33, 0x70, 0xFF));
        blueBrush.Freeze();

        SelectionBorderPen = new WpfPen(blueBrush, 1.5);
        SelectionBorderPen.Freeze();

        HoverWindowBorderPen = new WpfPen(blueBrush, 2.5);
        HoverWindowBorderPen.Freeze();

        SelectedAnnotationPen = new WpfPen(blueBrush, 1.2)
        {
            DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
        };
        SelectedAnnotationPen.Freeze();

        HandleFillBrush = System.Windows.Media.Brushes.White;
        HandleStrokePen = new WpfPen(blueBrush, 1.5);
        HandleStrokePen.Freeze();
    }

    private readonly DrawingVisual BackgroundVisual = new();
    private readonly ContainerVisual AnnotationContainer = new();
    private readonly AnnotationVisual ActiveVisual = new();
    private readonly DrawingVisual MaskVisual = new();
    private readonly DrawingVisual SelectionVisual = new();
    private readonly VisualCollection _layers;
    private readonly Dictionary<AnnotationItem, AnnotationVisual> _visuals = new();
    private readonly HashSet<AnnotationTool> _watching = new();
    private CapturedScreen? _screen;
    private ObservableCollection<AnnotationItem>? _items;
    private WpfRect _desktop, _hole = WpfRect.Empty;
    private AnnotationItem? _active;
    private bool _confirmed, _handles, _activeQueued;
    private double _dpi;

    public AnnotationCanvas()
    {
        _layers = new VisualCollection(this)
        {
            BackgroundVisual, AnnotationContainer, ActiveVisual, MaskVisual, SelectionVisual
        };
    }

    protected override int VisualChildrenCount => _layers.Count;
    protected override Visual GetVisualChild(int index) => _layers[index];

    public void Initialize(CapturedScreen screen, WpfRect desktop, double dpi, ObservableCollection<AnnotationItem> items)
    {
        _screen = screen;
        _desktop = desktop;
        _dpi = dpi;
        _items = items;
        _items.CollectionChanged += ItemsChanged;
        using (var dc = BackgroundVisual.RenderOpen()) dc.DrawImage(screen.Image, desktop);
        DrawMask();
    }

    private void ItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.OldItems?[0] is AnnotationItem old)
        {
            old.Changed -= UpdateItem;
            AnnotationContainer.Children.Remove(_visuals[old]);
            _visuals.Remove(old);
        }
        if (args.NewItems?[0] is AnnotationItem item)
        {
            var visual = new AnnotationVisual();
            _visuals.Add(item, visual);
            item.Changed += UpdateItem;
            AnnotationContainer.Children.Insert(args.NewStartingIndex, visual);
            Paint(visual, item);
        }
    }

    public void SetTextVisible(AnnotationItem item, bool visible) => _visuals[item].Opacity = visible ? 1 : 0;

    private void UpdateItem(AnnotationItem item)
    {
        var visual = _visuals[item];
        if (item.IsEffect || item.Tool == AnnotationTool.Text && visual.Offset == item.Offset)
            Paint(visual, item);
        else
            visual.Offset = item.Offset;
    }

    private void Paint(AnnotationVisual visual, AnnotationItem item)
    {
        if (_screen == null) return;
        if (item.IsEffect) PrepareEffect(item.Tool);
        AnnotationRenderer.Paint(visual, item, _screen, _desktop, _dpi);
    }

    public void PrepareEffect(AnnotationTool tool)
    {
        if (_screen == null || !_watching.Add(tool)) return;
        _ = ObserveEffectAsync(tool, _screen.Effect(tool));
    }

    private async Task ObserveEffectAsync(AnnotationTool tool, Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        catch (Exception) { /* Paint draws an opaque mask. Export propagates the original failure. */ }
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_screen == null) return;
            foreach (var (item, visual) in _visuals)
                if (item.Tool == tool) Paint(visual, item);
            if (!_activeQueued && _active?.Tool == tool) Paint(ActiveVisual, _active);
        }));
    }

    public void Refresh(WpfRect hole, bool confirmed, bool handles, AnnotationItem? active, AnnotationItem? selected)
    {
        if (_screen == null) return;
        bool changed = _hole != hole || _confirmed != confirmed;
        if (changed)
        {
            _hole = hole;
            _confirmed = confirmed;
            DrawMask();
            var clip = new RectangleGeometry(confirmed ? hole : WpfRect.Empty);
            clip.Freeze();
            AnnotationContainer.Clip = ActiveVisual.Clip = clip;
        }
        // Preserve every input sample but record at most one active stroke per display frame.
        if (active != null)
        {
            if (!_activeQueued)
            {
                _activeQueued = true;
                CompositionTarget.Rendering += DrawActiveFrame;
            }
        }
        else if (_active != null) ActiveVisual.RenderOpen().Close();
        bool drawing = active != null && _active != null;
        _active = active;
        if (drawing && !changed && _handles == handles) return;

        _handles = handles;
        using var dc = SelectionVisual.RenderOpen();
        if (hole.IsEmpty || hole.Width < 1 || hole.Height < 1) return;
        if (selected != null)
        {
            var bounds = selected.GetBounds(_dpi);
            dc.PushClip(AnnotationContainer.Clip);
            if (!bounds.IsEmpty) dc.DrawRoundedRectangle(null, SelectedAnnotationPen, bounds, 3, 3);
            dc.Pop();
        }
        dc.DrawRectangle(null, confirmed ? SelectionBorderPen : HoverWindowBorderPen, hole);
        if (handles && hole.Width >= 8 && hole.Height >= 8) DrawHandles(dc, hole);
    }

    private void DrawActiveFrame(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= DrawActiveFrame;
        _activeQueued = false;
        if (_active != null) Paint(ActiveVisual, _active);
    }

    private void DrawMask()
    {
        using var dc = MaskVisual.RenderOpen();
        var r = WpfRect.Intersect(_desktop, _hole);
        if (r.IsEmpty || r.Width < 1 || r.Height < 1)
        {
            dc.DrawRectangle(MaskBrush, null, _desktop);
            return;
        }
        dc.DrawRectangle(MaskBrush, null, new WpfRect(0, 0, _desktop.Width, r.Top));
        dc.DrawRectangle(MaskBrush, null, new WpfRect(0, r.Bottom, _desktop.Width, _desktop.Height - r.Bottom));
        dc.DrawRectangle(MaskBrush, null, new WpfRect(0, r.Top, r.Left, r.Height));
        dc.DrawRectangle(MaskBrush, null, new WpfRect(r.Right, r.Top, _desktop.Width - r.Right, r.Height));
    }

    public void ClearSession()
    {
        CompositionTarget.Rendering -= DrawActiveFrame;
        if (_items != null) _items.CollectionChanged -= ItemsChanged;
        foreach (var item in _visuals.Keys) item.Changed -= UpdateItem;
        _items = null;
        _screen = null;
        _active = null;
        _visuals.Clear();
        AnnotationContainer.Children.Clear();
        BackgroundVisual.RenderOpen().Close();
        ActiveVisual.RenderOpen().Close();
        _layers.Clear();
    }

    private static void DrawHandles(DrawingContext dc, WpfRect r)
    {
        const double radius = 4.0;
        double mx = r.X + r.Width / 2.0;
        double my = r.Y + r.Height / 2.0;

        ReadOnlySpan<WpfPoint> pts = stackalloc WpfPoint[]
        {
            new(r.Left, r.Top),
            new(mx, r.Top),
            new(r.Right, r.Top),
            new(r.Right, my),
            new(r.Right, r.Bottom),
            new(mx, r.Bottom),
            new(r.Left, r.Bottom),
            new(r.Left, my)
        };

        foreach (var pt in pts)
        {
            dc.DrawEllipse(HandleFillBrush, HandleStrokePen, pt, radius, radius);
        }
    }
}
