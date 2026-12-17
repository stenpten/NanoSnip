using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NanoSnip.Models;
using NanoSnip.Native;
using NanoSnip.Services;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKey = System.Windows.Input.Key;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace NanoSnip.UI;

public partial class OverlayWindow : Window
{
    private enum InteractionMode
    {
        None,
        Selecting,
        MovingSelection,
        ResizingSelection,
        DrawingAnnotation,
        DraggingAnnotation
    }

    private enum ResizeHandle
    {
        None,
        TopLeft, Top, TopRight,
        Right,
        BottomRight, Bottom, BottomLeft,
        Left
    }

    private static readonly WpfColor[] PaletteColors =
    {
        WpfColor.FromRgb(0xF5, 0x4A, 0x45), // Feishu Red
        WpfColor.FromRgb(0xFF, 0x88, 0x00), // Orange
        WpfColor.FromRgb(0xFF, 0xC6, 0x0A), // Yellow
        WpfColor.FromRgb(0x34, 0xC7, 0x24), // Green
        WpfColor.FromRgb(0x33, 0x70, 0xFF), // Feishu Blue
        WpfColor.FromRgb(0x7F, 0x3B, 0xF5), // Purple
        WpfColor.FromRgb(0x1F, 0x23, 0x29), // Ink Black
        WpfColor.FromRgb(0xFF, 0xFF, 0xFF)  // White
    };

    private CapturedScreen? _session;
    private CapturedScreen _screen => _session ?? throw new ObjectDisposedException(nameof(OverlayWindow));
    private readonly CancellationTokenSource _closing = new();
    private bool _exporting;
    private WindowDetectorService _windowDetector = new();
    private readonly AppSettings _settings;

    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private WpfRect _screenLogicalRect;

    private WpfRect _selectionRect = WpfRect.Empty;
    private WpfRect _hoverWindowRect = WpfRect.Empty;
    private bool _hasConfirmedSelection;

    private InteractionMode _mode = InteractionMode.None;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private WpfPoint _dragStartPoint;
    private WpfRect _initialRectBeforeDrag;

    private AnnotationTool _currentTool = AnnotationTool.None;
    private WpfColor _currentColor = PaletteColors[0]; // Feishu Red
    private double _currentThickness = 4.0;
    private double _currentFontSize = 20.0;
    private bool _maskUseBrushMode = true;

    private readonly ObservableCollection<AnnotationItem> _annotations = new();
    private readonly EditHistory _history = new();
    private Vector _beforeDrag;
    private AnnotationItem? _activeAnnotation;
    private AnnotationItem? _selectedAnnotation;
    private AnnotationItem? _editingTextAnnotation;

    private bool _showHexColor;
    private WpfPoint _lastMousePos;
    private DateTime _lastClickTime = DateTime.MinValue;
    private WpfPoint _lastClickPos;
    private readonly DispatcherTimer _toastTimer;
    private readonly byte[] _magPixels = new byte[15 * 11 * 4];
    private readonly WriteableBitmap _magBitmap = new(15, 11, 96, 96, PixelFormats.Bgr32, null);
    private readonly SolidColorBrush _magBrush = new();
    private readonly TranslateTransform _magPosition = new();
    private WpfPoint? _pendingMagnifier;
    private WpfPoint? _lastMagnifier;
    private bool _forceMagnifier;

    private readonly List<(Border Ring, WpfColor Color)> _colorRings = new();

    public string Status { get; private set; } = "已取消截图";

    public OverlayWindow(CapturedScreen screen, AppSettings settings)
    {
        InitializeComponent();

        _session = screen;
        MagnifierImage.Source = _magBitmap;
        MagColorSwatch.Background = _magBrush;
        MagnifierPanel.RenderTransform = _magPosition;
        _settings = settings;
        _showHexColor = !string.Equals(settings.ColorFormat, "RGB", StringComparison.OrdinalIgnoreCase);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBadge.Visibility = Visibility.Collapsed;
        };

        UpdateSubToolbarSelectionVisuals();
        UpdateUndoRedoButtons();

        SourceInitialized += OverlayWindow_SourceInitialized;
        Loaded += OverlayWindow_Loaded;
    }

    protected override void OnClosed(EventArgs e)
    {
        _toastTimer.Stop();
        CompositionTarget.Rendering -= RenderMagnifier;
        _pendingMagnifier = null;
        MagnifierImage.Source = null;
        DrawCanvas.ClearSession();
        _closing.Cancel();
        _closing.Dispose();
        _session?.Dispose();
        _session = null;
        _history.Clear();
        _annotations.Clear();
        _activeAnnotation = _selectedAnnotation = _editingTextAnnotation = null;
        base.OnClosed(e);
    }

    private void OverlayWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;

        // Hide from Alt+Tab switcher
        int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TOOLWINDOW);

        // Cover exact physical virtual desktop across all monitors
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            _screen.VirtualLeft,
            _screen.VirtualTop,
            _screen.PixelWidth,
            _screen.PixelHeight,
            NativeMethods.SWP_SHOWWINDOW);

        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiScaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        _dpiScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        _screenLogicalRect = new WpfRect(0, 0, _screen.PixelWidth / _dpiScaleX, _screen.PixelHeight / _dpiScaleY);

        DrawCanvas.Width = _screenLogicalRect.Width;
        DrawCanvas.Height = _screenLogicalRect.Height;
        DrawCanvas.Initialize(_screen, _screenLogicalRect, _dpiScaleX, _annotations);
    }

    private void OverlayWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetForegroundWindow(hwnd);
        Activate();
        Focus();

        if (NativeMethods.GetCursorPos(out var pt))
        {
            var local = new WpfPoint(
                (pt.X - _screen.VirtualLeft) / _dpiScaleX,
                (pt.Y - _screen.VirtualTop) / _dpiScaleY);
            _lastMousePos = local;
            UpdateHoverWindow(local);
            UpdateMagnifier(local);
        }
    }

    private void BuildColorPalette()
    {
        ColorSwatchesHost.Children.Clear();
        _colorRings.Clear();

        var template = CreateFlatButtonTemplate();
        foreach (var color in PaletteColors)
        {
            var innerDot = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = color == Colors.White
                    ? new SolidColorBrush(WpfColor.FromRgb(0xC9, 0xCD, 0xD4))
                    : System.Windows.Media.Brushes.Transparent,
                Background = new SolidColorBrush(color)
            };

            var ring = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1.8),
                BorderBrush = System.Windows.Media.Brushes.Transparent,
                Background = System.Windows.Media.Brushes.Transparent,
                Child = innerDot
            };

            var btn = new WpfButton
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = WpfCursors.Hand,
                Focusable = false,
                Content = ring,
                ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}",
                Template = template
            };

            btn.Click += (_, _) =>
            {
                _currentColor = color;
                if (InlineTextContainer.Visibility == Visibility.Visible)
                {
                    InlineTextBox.Foreground = new SolidColorBrush(_currentColor);
                }
                UpdateColorPaletteVisuals();
            };

            ColorSwatchesHost.Children.Add(btn);
            _colorRings.Add((ring, color));
        }

        UpdateColorPaletteVisuals();
    }

    private static ControlTemplate CreateFlatButtonTemplate()
    {
        var template = new ControlTemplate(typeof(WpfButton));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, System.Windows.VerticalAlignment.Center);
        template.VisualTree = cp;
        return template;
    }

    private void UpdateColorPaletteVisuals()
    {
        var activeRing = new SolidColorBrush(WpfColor.FromRgb(0x33, 0x70, 0xFF));
        foreach (var (ring, color) in _colorRings)
        {
            ring.BorderBrush = (color == _currentColor) ? activeRing : System.Windows.Media.Brushes.Transparent;
        }
    }

    #region Mouse Interaction

    private void RootCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsPointOverToolbar(e.OriginalSource as DependencyObject))
            return;

        var pos = e.GetPosition(RootCanvas);
        _lastMousePos = pos;

        // If inline text box is open and user clicked outside it, commit text first
        if (InlineTextContainer.Visibility == Visibility.Visible)
        {
            if (IsDescendantOf(e.OriginalSource as DependencyObject, InlineTextContainer))
                return;
            CommitInlineText();
            if (_currentTool != AnnotationTool.Text)
                return;
        }

        // Detect double-click
        bool isDoubleClick = (DateTime.UtcNow - _lastClickTime).TotalMilliseconds < 360
                             && AnnotationItem.Distance(_lastClickPos, pos) < 6;
        _lastClickTime = DateTime.UtcNow;
        _lastClickPos = pos;

        if (!_hasConfirmedSelection)
        {
            // Begin free selection or prepare single-click window snap
            _mode = InteractionMode.Selecting;
            _dragStartPoint = pos;
            _selectionRect = new WpfRect(pos, pos);
            RootCanvas.CaptureMouse();
            RefreshCanvas();
            return;
        }

        // Check 8 resize handles first (always available even when a tool is active)
        var handle = HitTestResizeHandle(pos);
        if (handle != ResizeHandle.None)
        {
            _mode = InteractionMode.ResizingSelection;
            _activeHandle = handle;
            _dragStartPoint = pos;
            _initialRectBeforeDrag = _selectionRect;
            _selectedAnnotation = null;
            MainToolbar.Visibility = Visibility.Collapsed;
            SubToolbar.Visibility = Visibility.Collapsed;
            RootCanvas.CaptureMouse();
            UpdateMagnifier(pos);
            RefreshCanvas();
            return;
        }

        // Check double click inside selection
        if (isDoubleClick && _selectionRect.Contains(pos))
        {
            // Double-click on an existing text annotation -> re-edit it
            var hitText = HitTestTopAnnotation(pos);
            if (hitText is not null && hitText.Tool == AnnotationTool.Text)
            {
                BeginEditExistingText(hitText);
                return;
            }

            // Double-click in selection with no drawing tool -> complete & copy!
            if (_currentTool == AnnotationTool.None)
            {
                CompleteAndCopy();
                return;
            }
        }

        // When inside selection: draw or select/move annotations or move selection
        if (_selectionRect.Contains(pos))
        {
            if (_currentTool == AnnotationTool.Text)
            {
                var hitText = HitTestTopAnnotation(pos);
                if (hitText is not null && hitText.Tool == AnnotationTool.Text)
                {
                    BeginEditExistingText(hitText);
                }
                else
                {
                    BeginNewInlineText(pos);
                }
                return;
            }

            if (_currentTool != AnnotationTool.None)
            {
                StartDrawingAnnotation(pos);
                RootCanvas.CaptureMouse();
                return;
            }

            // No active drawing tool -> check if user clicked an existing annotation
            var hitItem = HitTestTopAnnotation(pos);
            if (hitItem is not null)
            {
                _selectedAnnotation = hitItem;
                _mode = InteractionMode.DraggingAnnotation;
                _dragStartPoint = pos;
                _beforeDrag = hitItem.Offset;
                RootCanvas.CaptureMouse();
                RefreshCanvas();
                return;
            }

            // Otherwise drag to move selection rectangle
            _selectedAnnotation = null;
            _mode = InteractionMode.MovingSelection;
            _dragStartPoint = pos;
            _initialRectBeforeDrag = _selectionRect;
            MainToolbar.Visibility = Visibility.Collapsed;
            SubToolbar.Visibility = Visibility.Collapsed;
            RootCanvas.CaptureMouse();
            RefreshCanvas();
        }
    }

    private void RootCanvas_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(RootCanvas);
        _lastMousePos = pos;

        if (!_hasConfirmedSelection && _mode == InteractionMode.None)
        {
            Cursor = WpfCursors.Cross;
            UpdateHoverWindow(pos);
            UpdateMagnifier(pos);
            return;
        }

        switch (_mode)
        {
            case InteractionMode.Selecting:
                {
                    double dx = Math.Abs(pos.X - _dragStartPoint.X);
                    double dy = Math.Abs(pos.Y - _dragStartPoint.Y);
                    if (dx >= 4 || dy >= 4)
                    {
                        var clamped = ClampToScreen(pos);
                        _selectionRect = NormalizeRect(_dragStartPoint, clamped);
                        _hoverWindowRect = WpfRect.Empty;
                        UpdateSizeBadge(_selectionRect);
                        UpdateMagnifier(clamped);
                        RefreshCanvas();
                    }
                    break;
                }

            case InteractionMode.MovingSelection:
                {
                    double dx = pos.X - _dragStartPoint.X;
                    double dy = pos.Y - _dragStartPoint.Y;
                    double nx = Math.Clamp(_initialRectBeforeDrag.X + dx, 0, Math.Max(0, _screenLogicalRect.Width - _initialRectBeforeDrag.Width));
                    double ny = Math.Clamp(_initialRectBeforeDrag.Y + dy, 0, Math.Max(0, _screenLogicalRect.Height - _initialRectBeforeDrag.Height));
                    _selectionRect = new WpfRect(nx, ny, _initialRectBeforeDrag.Width, _initialRectBeforeDrag.Height);
                    UpdateSizeBadge(_selectionRect);
                    RefreshCanvas();
                    break;
                }

            case InteractionMode.ResizingSelection:
                {
                    ApplyResize(ClampToScreen(pos));
                    UpdateSizeBadge(_selectionRect);
                    UpdateMagnifier(ClampToScreen(pos));
                    RefreshCanvas();
                    break;
                }

            case InteractionMode.DrawingAnnotation:
                {
                    UpdateDrawingAnnotation(ClampToRect(pos, _selectionRect));
                    RefreshCanvas();
                    break;
                }

            case InteractionMode.DraggingAnnotation:
                {
                    if (_selectedAnnotation is not null)
                    {
                        _selectedAnnotation.MoveTo(_beforeDrag + (pos - _dragStartPoint));
                        RefreshCanvas();
                    }
                    break;
                }

            case InteractionMode.None:
                UpdateHoverCursor(pos);
                break;
        }
    }

    private void RootCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode == InteractionMode.None) return;

        var pos = e.GetPosition(RootCanvas);
        if (RootCanvas.IsMouseCaptured)
            RootCanvas.ReleaseMouseCapture();

        switch (_mode)
        {
            case InteractionMode.Selecting:
                {
                    double dist = AnnotationItem.Distance(_dragStartPoint, pos);
                    if (dist < 4 && !_hoverWindowRect.IsEmpty)
                    {
                        // Single click confirms snapped window!
                        _selectionRect = _hoverWindowRect;
                    }
                    else
                    {
                        _selectionRect = NormalizeRect(_dragStartPoint, ClampToScreen(pos));
                    }

                    if (_selectionRect.Width >= 6 && _selectionRect.Height >= 6)
                    {
                        _hasConfirmedSelection = true;
                        _hoverWindowRect = WpfRect.Empty;
                        MagnifierPanel.Visibility = Visibility.Collapsed;
                        UpdateSizeBadge(_selectionRect);
                        PositionToolbars();
                    }
                    else
                    {
                        _selectionRect = WpfRect.Empty;
                        _hasConfirmedSelection = false;
                    }
                    break;
                }

            case InteractionMode.MovingSelection:
            case InteractionMode.ResizingSelection:
                {
                    MagnifierPanel.Visibility = Visibility.Collapsed;
                    UpdateSizeBadge(_selectionRect);
                    PositionToolbars();
                    break;
                }

            case InteractionMode.DrawingAnnotation:
                {
                    UpdateDrawingAnnotation(ClampToRect(pos, _selectionRect));
                    FinishDrawingAnnotation();
                    break;
                }

            case InteractionMode.DraggingAnnotation:
                {
                    if (_selectedAnnotation is { } item)
                        Execute(new MoveAnnotationCommand(item, _beforeDrag, _beforeDrag + (pos - _dragStartPoint)));
                    break;
                }
        }

        _mode = InteractionMode.None;
        _activeHandle = ResizeHandle.None;
        RefreshCanvas();
    }

    private void RootCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (InlineTextContainer.Visibility == Visibility.Visible)
        {
            CommitInlineText();
            return;
        }

        if (_hasConfirmedSelection)
        {
            if (_currentTool != AnnotationTool.None)
            {
                SetActiveTool(AnnotationTool.None);
                return;
            }

            if (_annotations.Count == 0)
            {
                // Return to window snap / re-select mode
                ResetSelection();
                return;
            }
        }

        Close();
    }

    #endregion

    #region Drawing Annotations

    private void StartDrawingAnnotation(WpfPoint pos)
    {
        _selectedAnnotation = null;
        _mode = InteractionMode.DrawingAnnotation;
        _dragStartPoint = pos;

        var item = new AnnotationItem
        {
            Tool = _currentTool,
            Start = pos,
            End = pos,
            Color = _currentColor,
            Thickness = _currentThickness,
            FontSize = _currentFontSize,
            IsBrushMode = _maskUseBrushMode
        };

        if (_currentTool == AnnotationTool.Number)
        {
            item.NumberValue = GetNextNumberValue();
        }
        else if (_currentTool is AnnotationTool.Pen or AnnotationTool.Highlighter
                 || ((_currentTool is AnnotationTool.Mosaic or AnnotationTool.Blur) && _maskUseBrushMode))
        {
            item.AddPoint(pos);
        }

        _activeAnnotation = item;
        RefreshCanvas();
    }

    private void UpdateDrawingAnnotation(WpfPoint pos)
    {
        if (_activeAnnotation is null) return;

        bool shiftDown = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        switch (_activeAnnotation.Tool)
        {
            case AnnotationTool.Rectangle:
            case AnnotationTool.Ellipse:
                if (shiftDown)
                {
                    double dx = pos.X - _activeAnnotation.Start.X;
                    double dy = pos.Y - _activeAnnotation.Start.Y;
                    double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    _activeAnnotation.End = new WpfPoint(
                        _activeAnnotation.Start.X + Math.Sign(dx) * side,
                        _activeAnnotation.Start.Y + Math.Sign(dy) * side);
                }
                else
                {
                    _activeAnnotation.End = pos;
                }
                break;

            case AnnotationTool.Arrow:
            case AnnotationTool.Number:
                _activeAnnotation.End = pos;
                break;

            case AnnotationTool.Mosaic:
            case AnnotationTool.Blur:
                if (_activeAnnotation.IsBrushMode)
                {
                    AddStrokePoint(_activeAnnotation, pos);
                }
                else
                {
                    _activeAnnotation.End = pos;
                }
                break;

            case AnnotationTool.Pen:
            case AnnotationTool.Highlighter:
                AddStrokePoint(_activeAnnotation, pos);
                break;
        }
    }

    private static void AddStrokePoint(AnnotationItem item, WpfPoint pos)
    {
        if (item.Points.Count == 0 || AnnotationItem.Distance(item.Points[^1], pos) >= 2.5)
        {
            item.AddPoint(pos);
        }
    }

    private void FinishDrawingAnnotation()
    {
        if (_activeAnnotation is null) return;

        bool valid = _activeAnnotation.Tool switch
        {
            AnnotationTool.Number => true,
            AnnotationTool.Pen or AnnotationTool.Highlighter => _activeAnnotation.Points.Count >= 1,
            AnnotationTool.Mosaic or AnnotationTool.Blur => _activeAnnotation.IsBrushMode
                ? _activeAnnotation.Points.Count >= 1
                : Math.Abs(_activeAnnotation.Start.X - _activeAnnotation.End.X) >= 1 &&
                  Math.Abs(_activeAnnotation.Start.Y - _activeAnnotation.End.Y) >= 1,
            _ => AnnotationItem.Distance(_activeAnnotation.Start, _activeAnnotation.End) >= 4
        };

        if (valid)
        {
            Execute(new AddAnnotationCommand(_annotations, _activeAnnotation));
        }

        _activeAnnotation = null;
        UpdateUndoRedoButtons();
    }

    private int GetNextNumberValue()
    {
        int max = 0;
        foreach (var a in _annotations)
        {
            if (a.Tool == AnnotationTool.Number && a.NumberValue > max)
                max = a.NumberValue;
        }
        return max + 1;
    }

    #endregion

    #region Inline Text Editing

    private void BeginNewInlineText(WpfPoint pos)
    {
        _editingTextAnnotation = null;
        _selectedAnnotation = null;

        InlineTextBox.Text = string.Empty;
        InlineTextBox.FontSize = _currentFontSize;
        InlineTextBox.Foreground = new SolidColorBrush(_currentColor);

        Canvas.SetLeft(InlineTextContainer, Math.Clamp(pos.X - 3, _selectionRect.Left, Math.Max(_selectionRect.Left, _selectionRect.Right - 70)));
        Canvas.SetTop(InlineTextContainer, Math.Clamp(pos.Y - _currentFontSize * 0.6, _selectionRect.Top, Math.Max(_selectionRect.Top, _selectionRect.Bottom - 36)));

        InlineTextContainer.Visibility = Visibility.Visible;
        InlineTextBox.Focus();
        RefreshCanvas();
    }

    private void BeginEditExistingText(AnnotationItem item)
    {
        _editingTextAnnotation = item;
        _selectedAnnotation = null;

        // Temporarily hide original text while editing
        DrawCanvas.SetTextVisible(item, false);

        _currentFontSize = item.FontSize;
        _currentColor = item.Color;
        UpdateSubToolbarSelectionVisuals();
        UpdateColorPaletteVisuals();

        InlineTextBox.Text = item.Text;
        InlineTextBox.FontSize = item.FontSize;
        InlineTextBox.Foreground = new SolidColorBrush(item.Color);
        InlineTextBox.CaretIndex = item.Text.Length;

        Canvas.SetLeft(InlineTextContainer, item.Start.X + item.Offset.X - 3);
        Canvas.SetTop(InlineTextContainer, item.Start.Y + item.Offset.Y - 3);

        InlineTextContainer.Visibility = Visibility.Visible;
        InlineTextBox.Focus();
        RefreshCanvas();
    }

    private void CommitInlineText()
    {
        if (InlineTextContainer.Visibility != Visibility.Visible) return;

        string text = InlineTextBox.Text.TrimEnd('\r', '\n');
        double x = Canvas.GetLeft(InlineTextContainer) + 3;
        double y = Canvas.GetTop(InlineTextContainer) + 3;

        InlineTextContainer.Visibility = Visibility.Collapsed;
        InlineTextBox.Text = string.Empty;

        if (_editingTextAnnotation is { } original)
        {
            DrawCanvas.SetTextVisible(original, true);
            if (string.IsNullOrWhiteSpace(text))
                Execute(new RemoveAnnotationCommand(_annotations, original));
            else
                Execute(new EditTextCommand(original, new TextStyle(text, _currentColor, InlineTextBox.FontSize)));
        }
        else if (!string.IsNullOrWhiteSpace(text))
        {
            Execute(new AddAnnotationCommand(_annotations, new AnnotationItem
            {
                Tool = AnnotationTool.Text,
                Start = new WpfPoint(x, y),
                Text = text,
                FontSize = InlineTextBox.FontSize,
                Color = _currentColor
            }));
        }

        _editingTextAnnotation = null;
        UpdateUndoRedoButtons();
        Focus();
        RefreshCanvas();
    }

    private void InlineTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == WpfKey.Escape)
        {
            e.Handled = true;
            CommitInlineText();
        }
        else if (e.Key == WpfKey.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            CommitInlineText();
        }
    }

    #endregion

    #region Undo / Redo & Toolbar Actions

    private void Execute(IEditCommand command)
    {
        _history.Execute(command);
        UpdateUndoRedoButtons();
    }

    private void Undo() => ChangeHistory(false);
    private void Redo() => ChangeHistory(true);

    private void ChangeHistory(bool redo)
    {
        CommitInlineText();
        if (redo) _history.Redo();
        else _history.Undo();
        _selectedAnnotation = null;
        UpdateUndoRedoButtons();
        RefreshCanvas();
    }

    private void UpdateUndoRedoButtons()
    {
        BtnUndo.IsEnabled = _history.CanUndo;
        BtnRedo.IsEnabled = _history.CanRedo;
    }

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (InlineTextContainer.Visibility == Visibility.Visible)
            CommitInlineText();

        if (sender is WpfButton btn && btn.CommandParameter is string name && Enum.TryParse<AnnotationTool>(name, out var tool))
        {
            // Clicking active tool again toggles back to Select/Move mode
            SetActiveTool(_currentTool == tool ? AnnotationTool.None : tool);
        }
    }

    private void SetActiveTool(AnnotationTool tool)
    {
        _currentTool = tool;
        _selectedAnnotation = null;

        BtnRect.Tag = tool == AnnotationTool.Rectangle ? "Active" : null;
        BtnEllipse.Tag = tool == AnnotationTool.Ellipse ? "Active" : null;
        BtnArrow.Tag = tool == AnnotationTool.Arrow ? "Active" : null;
        BtnPen.Tag = tool == AnnotationTool.Pen ? "Active" : null;
        BtnHighlighter.Tag = tool == AnnotationTool.Highlighter ? "Active" : null;
        BtnMosaic.Tag = tool == AnnotationTool.Mosaic ? "Active" : null;
        BtnBlur.Tag = tool == AnnotationTool.Blur ? "Active" : null;
        BtnNumber.Tag = tool == AnnotationTool.Number ? "Active" : null;
        BtnText.Tag = tool == AnnotationTool.Text ? "Active" : null;

        if (tool == AnnotationTool.None)
        {
            SubToolbar.Visibility = Visibility.Collapsed;
        }
        else
        {
            ThicknessPanel.Visibility = tool == AnnotationTool.Text ? Visibility.Collapsed : Visibility.Visible;
            FontSizePanel.Visibility = tool == AnnotationTool.Text ? Visibility.Visible : Visibility.Collapsed;
            MaskModePanel.Visibility = tool is AnnotationTool.Mosaic or AnnotationTool.Blur ? Visibility.Visible : Visibility.Collapsed;
            ColorPanel.Visibility = tool is AnnotationTool.Mosaic or AnnotationTool.Blur ? Visibility.Collapsed : Visibility.Visible;

            UpdateSubToolbarSelectionVisuals();
            PositionToolbars();

            if (tool is AnnotationTool.Mosaic or AnnotationTool.Blur)
                DrawCanvas.PrepareEffect(tool);
        }

        RefreshCanvas();
    }

    private void Thickness_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton btn && double.TryParse(btn.CommandParameter?.ToString(), out double val))
        {
            _currentThickness = val;
            UpdateSubToolbarSelectionVisuals();
        }
    }

    private void FontSize_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton btn && double.TryParse(btn.CommandParameter?.ToString(), out double val))
        {
            _currentFontSize = val;
            if (InlineTextContainer.Visibility == Visibility.Visible)
            {
                InlineTextBox.FontSize = val;
            }
            UpdateSubToolbarSelectionVisuals();
        }
    }

    private void MaskMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton btn && btn.CommandParameter is string mode)
        {
            _maskUseBrushMode = string.Equals(mode, "Brush", StringComparison.OrdinalIgnoreCase);
            UpdateSubToolbarSelectionVisuals();
        }
    }

    private void UpdateSubToolbarSelectionVisuals()
    {
        BtnSizeSmall.Tag = Math.Abs(_currentThickness - 2.5) < 0.1 ? "Active" : null;
        BtnSizeMedium.Tag = Math.Abs(_currentThickness - 4.0) < 0.1 ? "Active" : null;
        BtnSizeLarge.Tag = Math.Abs(_currentThickness - 6.5) < 0.1 ? "Active" : null;

        BtnFont14.Tag = Math.Abs(_currentFontSize - 14) < 0.1 ? "Active" : null;
        BtnFont20.Tag = Math.Abs(_currentFontSize - 20) < 0.1 ? "Active" : null;
        BtnFont28.Tag = Math.Abs(_currentFontSize - 28) < 0.1 ? "Active" : null;
        BtnFont36.Tag = Math.Abs(_currentFontSize - 36) < 0.1 ? "Active" : null;

        BtnMaskBrush.Tag = _maskUseBrushMode ? "Active" : null;
        BtnMaskRect.Tag = !_maskUseBrushMode ? "Active" : null;
    }

    private void BtnUndo_Click(object sender, RoutedEventArgs e) => Undo();
    private void BtnRedo_Click(object sender, RoutedEventArgs e) => Redo();
    private void BtnSave_Click(object sender, RoutedEventArgs e) => CompleteAndSave();
    private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    private void BtnConfirm_Click(object sender, RoutedEventArgs e) => CompleteAndCopy();

    #endregion

    #region Export & Keyboard Shortcuts

    private void CompleteAndCopy() => Export(false);
    private void CompleteAndSave() => Export(true);

    private async void Export(bool save)
    {
        if (_exporting || !_hasConfirmedSelection || _selectionRect.Width < 2 || _selectionRect.Height < 2) return;
        CommitInlineText();
        _exporting = true;
        RootCanvas.IsEnabled = false;
        try
        {
            var path = save ? ChooseFile() : null;
            if (save && path == null) return;

            var bitmap = await AnnotationRenderer.RenderSelectionAsync(_screen, _selectionRect,
                _dpiScaleX, _dpiScaleY, _annotations, _closing.Token);
            if (_session == null) return;
            if (path == null)
            {
                AnnotationRenderer.CopyToClipboard(bitmap);
                Status = $"已复制截图 ({bitmap.PixelWidth} × {bitmap.PixelHeight}) 到剪贴板";
            }
            else
            {
                AnnotationRenderer.SaveToFile(bitmap, path);
                _settings.LastSaveDirectory = System.IO.Path.GetDirectoryName(path)!;
                SettingsService.Save(_settings);
                Status = $"已保存截图到 {System.IO.Path.GetFileName(path)}";
            }
            Close();
        }
        catch (OperationCanceledException) when (_session == null) { }
        catch (Exception ex)
        {
            if (_session != null) ShowToast($"导出失败，请重试。{ex.Message}", _lastMousePos);
        }
        finally
        {
            _exporting = false;
            if (_session != null) RootCanvas.IsEnabled = true;
        }
    }

    private string? ChooseFile()
    {
        string defaultExt = string.Equals(_settings.DefaultSaveFormat, "jpg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存截图",
            InitialDirectory = Directory.Exists(_settings.LastSaveDirectory)
                ? _settings.LastSaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            FileName = $"NanoSnip_{timestamp}.{defaultExt}",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FilterIndex = defaultExt == "jpg" ? 2 : 1,
            AddExtension = true
        };

        // Temporarily lower Topmost so SaveFileDialog stays clearly above overlay
        Topmost = false;
        try { return dialog.ShowDialog(this) == true ? dialog.FileName : null; }
        finally { Topmost = true; }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (InlineTextContainer.Visibility == Visibility.Visible)
            return;

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (e.Key == WpfKey.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (_exporting || _mode != InteractionMode.None) return;

        // Magnifier shortcuts before selection is confirmed
        if (!_hasConfirmedSelection)
        {
            if (e.Key is WpfKey.LeftShift or WpfKey.RightShift)
            {
                _showHexColor = !_showHexColor;
                _settings.ColorFormat = _showHexColor ? "HEX" : "RGB";
                SettingsService.Save(_settings);
                UpdateMagnifier(_lastMousePos, force: true);
                e.Handled = true;
                return;
            }

            if (e.Key == WpfKey.C)
            {
                CopyPixelColorAt(_lastMousePos);
                e.Handled = true;
                return;
            }
        }

        if (ctrl && !shift && e.Key == WpfKey.Z)
        {
            e.Handled = true;
            Undo();
            return;
        }

        if (ctrl && (e.Key == WpfKey.Y || (shift && e.Key == WpfKey.Z)))
        {
            e.Handled = true;
            Redo();
            return;
        }

        if (ctrl && e.Key == WpfKey.S && _hasConfirmedSelection)
        {
            e.Handled = true;
            CompleteAndSave();
            return;
        }

        if ((e.Key == WpfKey.Enter || (ctrl && e.Key == WpfKey.C)) && _hasConfirmedSelection)
        {
            e.Handled = true;
            CompleteAndCopy();
            return;
        }

        if ((e.Key == WpfKey.Delete || e.Key == WpfKey.Back) && _selectedAnnotation is not null)
        {
            e.Handled = true;
            Execute(new RemoveAnnotationCommand(_annotations, _selectedAnnotation));
            _selectedAnnotation = null;
            RefreshCanvas();
            return;
        }

        // Arrow keys: 1px (or 10px with Shift) nudge for selected annotation or selection box
        if (_hasConfirmedSelection && e.Key is WpfKey.Left or WpfKey.Right or WpfKey.Up or WpfKey.Down)
        {
            e.Handled = true;
            double step = shift ? 10.0 : 1.0;
            double dx = e.Key == WpfKey.Left ? -step : e.Key == WpfKey.Right ? step : 0;
            double dy = e.Key == WpfKey.Up ? -step : e.Key == WpfKey.Down ? step : 0;

            dx /= _dpiScaleX;
            dy /= _dpiScaleY;
            if (_selectedAnnotation is { } item)
            {
                Execute(new MoveAnnotationCommand(item, item.Offset, item.Offset + new Vector(dx, dy)));
            }
            else
            {
                double nx = Math.Clamp(_selectionRect.X + dx, 0, Math.Max(0, _screenLogicalRect.Width - _selectionRect.Width));
                double ny = Math.Clamp(_selectionRect.Y + dy, 0, Math.Max(0, _screenLogicalRect.Height - _selectionRect.Height));
                _selectionRect = new WpfRect(nx, ny, _selectionRect.Width, _selectionRect.Height);
                UpdateSizeBadge(_selectionRect);
                PositionToolbars();
            }
            RefreshCanvas();
            return;
        }

        // Single-key tool shortcuts once selection is confirmed
        if (_hasConfirmedSelection && !ctrl)
        {
            AnnotationTool? mapped = e.Key switch
            {
                WpfKey.D1 or WpfKey.R => AnnotationTool.Rectangle,
                WpfKey.D2 or WpfKey.O => AnnotationTool.Ellipse,
                WpfKey.D3 or WpfKey.A => AnnotationTool.Arrow,
                WpfKey.D4 or WpfKey.P => AnnotationTool.Pen,
                WpfKey.D5 or WpfKey.H => AnnotationTool.Highlighter,
                WpfKey.D6 or WpfKey.M => AnnotationTool.Mosaic,
                WpfKey.D7 or WpfKey.B => AnnotationTool.Blur,
                WpfKey.D8 or WpfKey.N => AnnotationTool.Number,
                WpfKey.D9 or WpfKey.T => AnnotationTool.Text,
                _ => null
            };

            if (mapped.HasValue)
            {
                e.Handled = true;
                SetActiveTool(mapped.Value);
            }
        }
    }

    private void CopyPixelColorAt(WpfPoint logicalPos)
    {
        int px = Math.Clamp((int)Math.Round(logicalPos.X * _dpiScaleX), 0, _screen.PixelWidth - 1);
        int py = Math.Clamp((int)Math.Round(logicalPos.Y * _dpiScaleY), 0, _screen.PixelHeight - 1);
        _screen.Image.CopyPixels(new Int32Rect(px, py, 1, 1), _magPixels, 4, 0);
        var c = WpfColor.FromRgb(_magPixels[2], _magPixels[1], _magPixels[0]);
        string text = _showHexColor ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"rgb({c.R}, {c.G}, {c.B})";
        System.Windows.Clipboard.SetText(text);
        ShowToast($"已复制色值 {text}", logicalPos);
    }

    private void ShowToast(string message, WpfPoint anchor)
    {
        ToastText.Text = message;
        ToastBadge.Visibility = Visibility.Visible;
        ToastBadge.UpdateLayout();

        double x = Math.Clamp(anchor.X - ToastBadge.ActualWidth / 2, 12, Math.Max(12, _screenLogicalRect.Width - ToastBadge.ActualWidth - 12));
        double y = Math.Clamp(anchor.Y - 46, 12, Math.Max(12, _screenLogicalRect.Height - 40));
        Canvas.SetLeft(ToastBadge, x);
        Canvas.SetTop(ToastBadge, y);

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    #endregion

    #region Layout, Window Snapping, Magnifier & Resize Helpers

    public void SetWindowLayout(WindowDetectorService detector)
    {
        _windowDetector = detector;
        if (IsLoaded && !_hasConfirmedSelection && _mode == InteractionMode.None)
            UpdateHoverWindow(_lastMousePos);
    }

    private void UpdateHoverWindow(WpfPoint logicalPos)
    {
        double px = logicalPos.X * _dpiScaleX;
        double py = logicalPos.Y * _dpiScaleY;
        var physRect = _windowDetector.DetectAtPhysicalPoint(px, py);

        if (!physRect.IsEmpty)
        {
            var hover = new WpfRect(
                physRect.X / _dpiScaleX,
                physRect.Y / _dpiScaleY,
                physRect.Width / _dpiScaleX,
                physRect.Height / _dpiScaleY);
            if (_hoverWindowRect == hover) return;
            _hoverWindowRect = hover;
            UpdateSizeBadge(_hoverWindowRect);
        }
        else
        {
            _hoverWindowRect = WpfRect.Empty;
            SizeBadge.Visibility = Visibility.Collapsed;
        }

        RefreshCanvas();
    }

    private void UpdateMagnifier(WpfPoint logicalPos, bool force = false)
    {
        if (!force && logicalPos == _lastMagnifier && _pendingMagnifier == null &&
            MagnifierPanel.Visibility == Visibility.Visible) return;
        if (_pendingMagnifier == null) CompositionTarget.Rendering += RenderMagnifier;
        _pendingMagnifier = logicalPos;
        _forceMagnifier |= force;
    }

    private void RenderMagnifier(object? sender, EventArgs args)
    {
        CompositionTarget.Rendering -= RenderMagnifier;
        if (_pendingMagnifier is not { } logicalPos) return;
        _pendingMagnifier = null;
        if (_session == null || (_hasConfirmedSelection && _mode != InteractionMode.ResizingSelection)) return;
        _lastMagnifier = logicalPos;
        int px = Math.Clamp((int)Math.Round(logicalPos.X * _dpiScaleX), 0, _screen.PixelWidth - 1);
        int py = Math.Clamp((int)Math.Round(logicalPos.Y * _dpiScaleY), 0, _screen.PixelHeight - 1);
        int x = Math.Max(0, px - 7), y = Math.Max(0, py - 5);
        int w = Math.Min(px + 8, _screen.PixelWidth) - x;
        int h = Math.Min(py + 6, _screen.PixelHeight) - y;
        if (w < 15 || h < 11) Array.Fill(_magPixels, (byte)24);
        int bufferOffset = ((y - py + 5) * 15 + x - px + 7) * 4;
        _screen.Image.CopyPixels(new Int32Rect(x, y, w, h), _magPixels, 60, bufferOffset);
        _magBitmap.WritePixels(new Int32Rect(0, 0, 15, 11), _magPixels, 60, 0);
        const int center = (5 * 15 + 7) * 4;
        var c = WpfColor.FromRgb(_magPixels[center + 2], _magPixels[center + 1], _magPixels[center]);
        MagPosText.Text = $"POS: {px + _screen.VirtualLeft}, {py + _screen.VirtualTop}";
        if (_magBrush.Color != c || _forceMagnifier)
        {
            _forceMagnifier = false;
            _magBrush.Color = c;
            MagColorText.Text = _showHexColor
                ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
                : $"RGB({c.R}, {c.G}, {c.B})";
        }

        MagnifierPanel.Visibility = Visibility.Visible;

        const double magW = 166;
        const double magH = 178;
        const double offset = 20;

        double left = logicalPos.X + offset;
        double top = logicalPos.Y + offset;

        if (left + magW > _screenLogicalRect.Width - 8)
            left = logicalPos.X - magW - offset;
        if (top + magH > _screenLogicalRect.Height - 8)
            top = logicalPos.Y - magH - offset;

        _magPosition.X = Math.Max(8, left);
        _magPosition.Y = Math.Max(8, top);
    }

    private void UpdateSizeBadge(WpfRect rect)
    {
        if (rect.IsEmpty || rect.Width < 1 || rect.Height < 1)
        {
            SizeBadge.Visibility = Visibility.Collapsed;
            return;
        }

        int pw = (int)(Math.Round(rect.Right * _dpiScaleX) - Math.Round(rect.Left * _dpiScaleX));
        int ph = (int)(Math.Round(rect.Bottom * _dpiScaleY) - Math.Round(rect.Top * _dpiScaleY));
        SizeBadgeText.Text = $"{pw} × {ph}";
        SizeBadge.Visibility = Visibility.Visible;

        double left = Math.Max(6, rect.Left);
        double top = rect.Top - 28;
        if (top < 6) top = rect.Top + 6;

        Canvas.SetLeft(SizeBadge, left);
        Canvas.SetTop(SizeBadge, top);
    }

    private void PositionToolbars()
    {
        if (!_hasConfirmedSelection || _selectionRect.IsEmpty)
        {
            MainToolbar.Visibility = Visibility.Collapsed;
            SubToolbar.Visibility = Visibility.Collapsed;
            return;
        }

        if (_colorRings.Count == 0) BuildColorPalette();
        MainToolbar.Visibility = Visibility.Visible;
        MainToolbar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double mainW = MainToolbar.DesiredSize.Width;
        double mainH = MainToolbar.DesiredSize.Height;

        bool showSub = _currentTool != AnnotationTool.None;
        double subW = 0, subH = 0;
        if (showSub)
        {
            SubToolbar.Visibility = Visibility.Visible;
            SubToolbar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            subW = SubToolbar.DesiredSize.Width;
            subH = SubToolbar.DesiredSize.Height;
        }
        else
        {
            SubToolbar.Visibility = Visibility.Collapsed;
        }

        const double gap = 8;
        double totalH = mainH + (showSub ? (gap + subH) : 0);

        // Align toolbar right edge with selection right edge (Feishu style)
        double mainX = Math.Clamp(_selectionRect.Right - mainW, 8, Math.Max(8, _screenLogicalRect.Width - mainW - 8));
        double mainY;
        bool subBelowMain = true;

        if (_selectionRect.Bottom + gap + totalH <= _screenLogicalRect.Height - 8)
        {
            // Place below selection
            mainY = _selectionRect.Bottom + gap;
            subBelowMain = true;
        }
        else if (_selectionRect.Top - gap - totalH >= 8)
        {
            // Place above selection
            mainY = _selectionRect.Top - gap - mainH;
            subBelowMain = false;
        }
        else
        {
            // Place inside bottom-right of selection
            mainY = Math.Max(8, _selectionRect.Bottom - mainH - gap);
            subBelowMain = false;
        }

        Canvas.SetLeft(MainToolbar, mainX);
        Canvas.SetTop(MainToolbar, mainY);

        if (showSub)
        {
            double subX = Math.Clamp(mainX, 8, Math.Max(8, _screenLogicalRect.Width - subW - 8));
            double subY = subBelowMain ? (mainY + mainH + 6) : (mainY - subH - 6);
            subY = Math.Clamp(subY, 8, Math.Max(8, _screenLogicalRect.Height - subH - 8));
            Canvas.SetLeft(SubToolbar, subX);
            Canvas.SetTop(SubToolbar, subY);
        }
    }

    private void ResetSelection()
    {
        _hasConfirmedSelection = false;
        _selectionRect = WpfRect.Empty;
        _selectedAnnotation = null;
        SetActiveTool(AnnotationTool.None);
        MainToolbar.Visibility = Visibility.Collapsed;
        SubToolbar.Visibility = Visibility.Collapsed;
        UpdateHoverWindow(_lastMousePos);
        UpdateMagnifier(_lastMousePos);
        RefreshCanvas();
    }

    private ResizeHandle HitTestResizeHandle(WpfPoint pt)
    {
        if (!_hasConfirmedSelection || _selectionRect.IsEmpty) return ResizeHandle.None;

        const double hitR = 8.0;
        var r = _selectionRect;
        double mx = r.X + r.Width / 2.0;
        double my = r.Y + r.Height / 2.0;

        if (AnnotationItem.Distance(pt, new WpfPoint(r.Left, r.Top)) <= hitR) return ResizeHandle.TopLeft;
        if (AnnotationItem.Distance(pt, new WpfPoint(r.Right, r.Top)) <= hitR) return ResizeHandle.TopRight;
        if (AnnotationItem.Distance(pt, new WpfPoint(r.Right, r.Bottom)) <= hitR) return ResizeHandle.BottomRight;
        if (AnnotationItem.Distance(pt, new WpfPoint(r.Left, r.Bottom)) <= hitR) return ResizeHandle.BottomLeft;
        if (AnnotationItem.Distance(pt, new WpfPoint(mx, r.Top)) <= hitR) return ResizeHandle.Top;
        if (AnnotationItem.Distance(pt, new WpfPoint(r.Right, my)) <= hitR) return ResizeHandle.Right;
        if (AnnotationItem.Distance(pt, new WpfPoint(mx, r.Bottom)) <= hitR) return ResizeHandle.Bottom;
        if (AnnotationItem.Distance(pt, new WpfPoint(r.Left, my)) <= hitR) return ResizeHandle.Left;

        return ResizeHandle.None;
    }

    private void ApplyResize(WpfPoint pt)
    {
        double left = _initialRectBeforeDrag.Left;
        double top = _initialRectBeforeDrag.Top;
        double right = _initialRectBeforeDrag.Right;
        double bottom = _initialRectBeforeDrag.Bottom;

        switch (_activeHandle)
        {
            case ResizeHandle.TopLeft: left = pt.X; top = pt.Y; break;
            case ResizeHandle.Top: top = pt.Y; break;
            case ResizeHandle.TopRight: right = pt.X; top = pt.Y; break;
            case ResizeHandle.Right: right = pt.X; break;
            case ResizeHandle.BottomRight: right = pt.X; bottom = pt.Y; break;
            case ResizeHandle.Bottom: bottom = pt.Y; break;
            case ResizeHandle.BottomLeft: left = pt.X; bottom = pt.Y; break;
            case ResizeHandle.Left: left = pt.X; break;
        }

        _selectionRect = NormalizeRect(new WpfPoint(left, top), new WpfPoint(right, bottom));
    }

    private void UpdateHoverCursor(WpfPoint pos)
    {
        var handle = HitTestResizeHandle(pos);
        if (handle != ResizeHandle.None)
        {
            Cursor = handle switch
            {
                ResizeHandle.TopLeft or ResizeHandle.BottomRight => WpfCursors.SizeNWSE,
                ResizeHandle.TopRight or ResizeHandle.BottomLeft => WpfCursors.SizeNESW,
                ResizeHandle.Top or ResizeHandle.Bottom => WpfCursors.SizeNS,
                ResizeHandle.Left or ResizeHandle.Right => WpfCursors.SizeWE,
                _ => WpfCursors.Arrow
            };
            return;
        }

        if (_selectionRect.Contains(pos))
        {
            if (_currentTool == AnnotationTool.Text)
                Cursor = WpfCursors.IBeam;
            else if (_currentTool != AnnotationTool.None)
                Cursor = WpfCursors.Cross;
            else
                Cursor = WpfCursors.SizeAll;
        }
        else
        {
            Cursor = WpfCursors.Arrow;
        }
    }

    private AnnotationItem? HitTestTopAnnotation(WpfPoint pt)
    {
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = _annotations.Count - 1; i >= 0; i--)
        {
            if (_annotations[i].HitTest(pt, ppd))
                return _annotations[i];
        }
        return null;
    }

    private void RefreshCanvas()
    {
        DrawCanvas.Refresh(_selectionRect.IsEmpty ? _hoverWindowRect : _selectionRect,
            _hasConfirmedSelection, _hasConfirmedSelection && _mode != InteractionMode.DrawingAnnotation,
            _activeAnnotation, _selectedAnnotation);
    }

    private WpfPoint ClampToScreen(WpfPoint pt)
    {
        return new WpfPoint(
            Math.Clamp(pt.X, 0, _screenLogicalRect.Width),
            Math.Clamp(pt.Y, 0, _screenLogicalRect.Height));
    }

    private static WpfPoint ClampToRect(WpfPoint pt, WpfRect rect)
    {
        if (rect.IsEmpty) return pt;
        return new WpfPoint(
            Math.Clamp(pt.X, rect.Left, rect.Right),
            Math.Clamp(pt.Y, rect.Top, rect.Bottom));
    }

    private static WpfRect NormalizeRect(WpfPoint a, WpfPoint b)
    {
        double x = Math.Min(a.X, b.X);
        double y = Math.Min(a.Y, b.Y);
        double w = Math.Max(1, Math.Abs(b.X - a.X));
        double h = Math.Max(1, Math.Abs(b.Y - a.Y));
        return new WpfRect(x, y, w, h);
    }

    private bool IsPointOverToolbar(DependencyObject? source)
    {
        return IsDescendantOf(source, MainToolbar) || IsDescendantOf(source, SubToolbar);
    }

    private static bool IsDescendantOf(DependencyObject? child, DependencyObject parent)
    {
        var cur = child;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, parent)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    #endregion
}


