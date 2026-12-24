using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VisioView.Core.Model;

namespace VisioView;

public partial class MainWindow
{
    private readonly Dictionary<int, AnnotationPageState> _annotationPages = new();
    private readonly List<(Button Button, Color Color)> _annotationColorButtons = new();
    private Canvas? _annotationCanvas;
    private bool _markMode;
    private AnnotationTool _annotationTool = AnnotationTool.Rectangle;
    private double _annotationThickness = 4.0 / 96;
    private Color _annotationColor = Color.FromRgb(0xFF, 0x00, 0x00);

    private bool _annotationDrawing;
    private Point _annotationStart;
    private List<Point>? _annotationPoints;
    private AnnotationItem? _annotationDraft;
    private UIElement? _annotationDraftVisual;

    private void InitializeAnnotations()
    {
        BuildAnnotationPalette();
        SelectAnnotationTool(AnnotationTool.Rectangle);
        SelectAnnotationThickness(4);
        SelectAnnotationColor(_annotationColor);
        UpdateAnnotationHistoryButtons();
    }

    private void ResetAnnotations()
    {
        CancelAnnotationDraft();
        _annotationPages.Clear();
        UpdateAnnotationHistoryButtons();
    }

    private AnnotationPageState? GetAnnotationState(bool create = true)
    {
        if (_scene == null) return null;
        if (_annotationPages.TryGetValue(_currentPage, out var state) || !create) return state;
        state = new AnnotationPageState();
        _annotationPages[_currentPage] = state;
        return state;
    }

    private IReadOnlyList<AnnotationItem> GetCurrentAnnotations()
        => GetAnnotationState(false)?.Items is { } items ? items : Array.Empty<AnnotationItem>();

    private void PrepareAnnotationsForPage(PageScene page)
    {
        CancelAnnotationDraft();
        _annotationCanvas = AnnotationRenderer.BuildCanvas(page, GetCurrentAnnotations(), _markMode);
        SceneCanvas.Children.Add(_annotationCanvas);
        UpdateAnnotationHistoryButtons();
        UpdateViewportCursor();
    }

    private void RefreshAnnotations()
    {
        if (_annotationCanvas != null && _scene != null)
        {
            _annotationCanvas.Children.Clear();
            foreach (var item in GetCurrentAnnotations())
                _annotationCanvas.Children.Add(AnnotationRenderer.CreateVisual(item));
        }
        UpdateAnnotationHistoryButtons();
    }

    private void MarkMode_Click(object sender, RoutedEventArgs e)
    {
        CancelAnnotationDraft();
        if (_panning) EndPan();
        _markMode = MarkModeToggle.IsChecked == true;
        AnnotationToolBar.Visibility = _markMode ? Visibility.Visible : Visibility.Collapsed;
        if (_annotationCanvas != null) _annotationCanvas.IsHitTestVisible = _markMode;
        UpdateAnnotationHistoryButtons();
        UpdateViewportCursor();
        if (_markMode) Keyboard.Focus(Viewport);
    }

    private void AnnotationTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string name } &&
            Enum.TryParse<AnnotationTool>(name, out var tool))
            SelectAnnotationTool(tool);
    }

    private void SelectAnnotationTool(AnnotationTool tool)
    {
        _annotationTool = tool;
        ToolRectangleButton.IsChecked = tool == AnnotationTool.Rectangle;
        ToolEllipseButton.IsChecked = tool == AnnotationTool.Ellipse;
        ToolArrowButton.IsChecked = tool == AnnotationTool.Arrow;
        ToolLineButton.IsChecked = tool == AnnotationTool.Line;
        ToolFreehandButton.IsChecked = tool == AnnotationTool.Freehand;
    }

    private void AnnotationThickness_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string raw } &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double pixels))
            SelectAnnotationThickness(pixels);
    }

    private void SelectAnnotationThickness(double pixels)
    {
        _annotationThickness = pixels / 96.0;
        ThicknessThinButton.IsChecked = Math.Abs(pixels - 2) < 0.01;
        ThicknessMediumButton.IsChecked = Math.Abs(pixels - 4) < 0.01;
        ThicknessThickButton.IsChecked = Math.Abs(pixels - 6) < 0.01;
    }

    private void BuildAnnotationPalette()
    {
        (string Name, uint Rgb)[] colors =
        {
            ("黑色", 0x000000), ("灰色", 0x808080), ("白色", 0xFFFFFF),
            ("纯红", 0xFF0000), ("纯橙", 0xFF8000), ("纯黄", 0xFFFF00),
            ("纯绿", 0x00FF00), ("纯青", 0x00FFFF), ("天蓝", 0x0080FF),
            ("纯蓝", 0x0000FF), ("纯紫", 0x8000FF), ("品红", 0xFF00FF),
        };
        foreach (var (name, rgb) in colors)
        {
            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var brush = new SolidColorBrush(color);
            var button = new Button
            {
                Width = 16,
                Height = 26,
                Margin = new Thickness(1, 0, 1, 0),
                Padding = new Thickness(1),
                Background = Brushes.Transparent,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)),
                BorderThickness = new Thickness(1),
                ToolTip = $"{name} #{rgb:X6}",
                Content = new Border { Width = 12, Height = 12, Background = brush },
                Tag = color,
            };
            button.Click += (_, _) => SelectAnnotationColor((Color)button.Tag);
            _annotationColorButtons.Add((button, color));
            ColorPalette.Children.Add(button);
        }
    }

    private void SelectAnnotationColor(Color color)
    {
        _annotationColor = color;
        CurrentColorSwatch.Background = new SolidColorBrush(color);
        foreach (var (button, candidate) in _annotationColorButtons)
        {
            bool selected = candidate == color;
            button.BorderBrush = selected
                ? new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8))
                : new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88));
            button.BorderThickness = selected ? new Thickness(2) : new Thickness(1);
        }
    }

    private void UndoAnnotation_Click(object sender, RoutedEventArgs e) => UndoAnnotation();
    private void RedoAnnotation_Click(object sender, RoutedEventArgs e) => RedoAnnotation();
    private void ClearAnnotations_Click(object sender, RoutedEventArgs e) => ClearAnnotations();

    private void UndoAnnotation()
    {
        var state = GetAnnotationState(false);
        if (!_markMode || state == null || state.Undo.Count == 0) return;
        CancelAnnotationDraft();
        state.Redo.Push(state.Items.ToArray());
        state.Items = state.Undo.Pop().ToList();
        RefreshAnnotations();
    }

    private void RedoAnnotation()
    {
        var state = GetAnnotationState(false);
        if (!_markMode || state == null || state.Redo.Count == 0) return;
        CancelAnnotationDraft();
        state.Undo.Push(state.Items.ToArray());
        state.Items = state.Redo.Pop().ToList();
        RefreshAnnotations();
    }

    private void ClearAnnotations()
    {
        var state = GetAnnotationState(false);
        if (!_markMode || state == null || state.Items.Count == 0) return;
        CancelAnnotationDraft();
        state.Undo.Push(state.Items.ToArray());
        state.Redo.Clear();
        state.Items = new List<AnnotationItem>();
        RefreshAnnotations();
    }

    private void UpdateAnnotationHistoryButtons()
    {
        if (UndoAnnotationButton == null) return;
        var state = GetAnnotationState(false);
        UndoAnnotationButton.IsEnabled = _markMode && state?.Undo.Count > 0;
        RedoAnnotationButton.IsEnabled = _markMode && state?.Redo.Count > 0;
        ClearAnnotationsButton.IsEnabled = _markMode && state?.Items.Count > 0;
    }

    private bool HandleAnnotationKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _annotationDrawing)
        {
            CancelAnnotationDraft();
            e.Handled = true;
            return true;
        }
        if (!_markMode) return false;
        if (e.Key == Key.Space)
        {
            UpdateViewportCursor();
            e.Handled = true;
            return true;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z)
        {
            UndoAnnotation();
            e.Handled = true;
            return true;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y)
        {
            RedoAnnotation();
            e.Handled = true;
            return true;
        }
        return false;
    }

    private bool TryBeginAnnotation(MouseButtonEventArgs e)
    {
        if (!_markMode || _annotationCanvas == null || Keyboard.IsKeyDown(Key.Space)) return false;
        _annotationDrawing = true;
        _annotationStart = ClampAnnotationPoint(e.GetPosition(_annotationCanvas));
        _annotationPoints = _annotationTool == AnnotationTool.Freehand
            ? new List<Point> { _annotationStart }
            : null;
        UpdateAnnotationDraft(_annotationStart);
        Viewport.CaptureMouse();
        Keyboard.Focus(Viewport);
        UpdateViewportCursor();
        e.Handled = true;
        return true;
    }

    private bool MoveAnnotation(MouseEventArgs e)
    {
        if (!_annotationDrawing || _annotationCanvas == null) return false;
        var point = ClampAnnotationPoint(e.GetPosition(_annotationCanvas));
        if (_annotationTool == AnnotationTool.Freehand && _annotationPoints != null)
        {
            var last = _annotationPoints[^1];
            double dx = point.X - last.X, dy = point.Y - last.Y;
            if (Math.Sqrt(dx * dx + dy * dy) * 96 * _zoom >= 1.5)
                _annotationPoints.Add(point);
        }
        UpdateAnnotationDraft(point);
        e.Handled = true;
        return true;
    }

    private void UpdateAnnotationDraft(Point end)
    {
        if (_annotationCanvas == null) return;
        if (_annotationDraftVisual != null) _annotationCanvas.Children.Remove(_annotationDraftVisual);
        _annotationDraft = new AnnotationItem
        {
            Tool = _annotationTool,
            Color = _annotationColor,
            Thickness = _annotationThickness,
            Start = _annotationStart,
            End = end,
            Points = _annotationPoints?.ToArray(),
        };
        _annotationDraftVisual = AnnotationRenderer.CreateVisual(_annotationDraft);
        _annotationCanvas.Children.Add(_annotationDraftVisual);
    }

    private bool FinishAnnotation(MouseButtonEventArgs e)
    {
        if (!_annotationDrawing) return false;
        var draft = _annotationDraft;
        bool commit = draft != null;
        if (commit && draft!.Tool != AnnotationTool.Freehand)
        {
            double dx = draft.End.X - draft.Start.X, dy = draft.End.Y - draft.Start.Y;
            commit = Math.Sqrt(dx * dx + dy * dy) * 96 * _zoom >= 3;
        }
        CancelAnnotationDraft();
        if (commit && draft != null)
        {
            var state = GetAnnotationState()!;
            state.Undo.Push(state.Items.ToArray());
            state.Redo.Clear();
            state.Items.Add(draft);
        }
        RefreshAnnotations();
        e.Handled = true;
        return true;
    }

    private void CancelAnnotationDraft()
    {
        bool wasDrawing = _annotationDrawing;
        if (_annotationCanvas != null && _annotationDraftVisual != null)
            _annotationCanvas.Children.Remove(_annotationDraftVisual);
        _annotationDrawing = false;
        _annotationPoints = null;
        _annotationDraft = null;
        _annotationDraftVisual = null;
        if (wasDrawing && Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        if (wasDrawing) UpdateViewportCursor();
    }

    private Point ClampAnnotationPoint(Point point)
    {
        if (_annotationCanvas == null) return point;
        return new Point(
            Math.Clamp(point.X, 0, _annotationCanvas.Width),
            Math.Clamp(point.Y, 0, _annotationCanvas.Height));
    }

    private void Viewport_MouseMiddleButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_scene == null) return;
        CancelAnnotationDraft();
        _panning = true;
        _panStart = e.GetPosition(Viewport);
        _tx0 = _tx; _ty0 = _ty;
        Viewport.CaptureMouse();
        UpdateViewportCursor();
        e.Handled = true;
    }

    private void UpdateViewportCursor()
    {
        Viewport.Cursor = _panning || (_markMode && Keyboard.IsKeyDown(Key.Space))
            ? Cursors.Hand
            : Cursors.Cross;
    }
}
