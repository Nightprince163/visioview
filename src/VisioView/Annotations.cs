using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VisioView.Core.Model;

namespace VisioView;

public enum AnnotationTool { Rectangle, Ellipse, Arrow, Line, Freehand }

/// <summary>一条已完成的标记。坐标和线宽均为页面英寸，随画布缩放及导出分辨率同步缩放。</summary>
public sealed class AnnotationItem
{
    public AnnotationTool Tool { get; init; }
    public Color Color { get; init; }
    public double Thickness { get; init; }
    public Point Start { get; init; }
    public Point End { get; init; }
    public IReadOnlyList<Point>? Points { get; init; }
}

/// <summary>每页的内存标记与快照式撤销历史；关闭文档后即丢弃，不写回 VSDX。</summary>
internal sealed class AnnotationPageState
{
    public List<AnnotationItem> Items { get; set; } = new();
    public Stack<AnnotationItem[]> Undo { get; } = new();
    public Stack<AnnotationItem[]> Redo { get; } = new();
}

internal static class AnnotationRenderer
{
    public static Path CreateVisual(AnnotationItem item)
    {
        var brush = new SolidColorBrush(item.Color);
        bool dot = IsFreehandDot(item);
        var path = new Path
        {
            Data = CreateGeometry(item),
            Fill = dot ? brush : null,
            Stroke = dot ? null : brush,
            StrokeThickness = item.Thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        return path;
    }

    public static Canvas BuildCanvas(PageScene page, IEnumerable<AnnotationItem> items, bool interactive)
    {
        var canvas = new Canvas
        {
            Width = page.Width,
            Height = page.Height,
            Background = interactive ? Brushes.Transparent : null,
            ClipToBounds = true,
            IsHitTestVisible = interactive,
        };
        foreach (var item in items) canvas.Children.Add(CreateVisual(item));
        return canvas;
    }

    /// <summary>标记实际绘制边界，供“仅内容区域”导出合并计算。</summary>
    public static Rect GetBounds(AnnotationItem item)
    {
        var geometry = CreateGeometry(item);
        if (IsFreehandDot(item)) return geometry.Bounds;
        var pen = new Pen(Brushes.Black, item.Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        return geometry.GetRenderBounds(pen);
    }

    private static bool IsFreehandDot(AnnotationItem item)
        => item.Tool == AnnotationTool.Freehand && item.Points is { Count: 1 };

    private static Geometry CreateGeometry(AnnotationItem item)
    {
        switch (item.Tool)
        {
            case AnnotationTool.Rectangle:
                return new RectangleGeometry(new Rect(item.Start, item.End));
            case AnnotationTool.Ellipse:
            {
                var rect = new Rect(item.Start, item.End);
                return new EllipseGeometry(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2),
                    rect.Width / 2, rect.Height / 2);
            }
            case AnnotationTool.Line:
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(item.Start, false, false);
                    ctx.LineTo(item.End, true, false);
                }
                geometry.Freeze();
                return geometry;
            }
            case AnnotationTool.Arrow:
                return CreateArrow(item);
            case AnnotationTool.Freehand:
                return CreateFreehand(item);
            default:
                return Geometry.Empty;
        }
    }

    private static Geometry CreateArrow(AnnotationItem item)
    {
        var start = item.Start;
        var end = item.End;
        var geometry = new StreamGeometry();
        double dx = end.X - start.X, dy = end.Y - start.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-9) return geometry;

        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.LineTo(end, true, false);

            const double wingAngle = 28 * Math.PI / 180;
            double angle = Math.Atan2(dy, dx);
            double headLength = Math.Min(length * 0.45, Math.Max(0.09, item.Thickness * 4));
            for (int sign = -1; sign <= 1; sign += 2)
            {
                double a = angle + Math.PI + sign * wingAngle;
                var wing = new Point(end.X + Math.Cos(a) * headLength,
                    end.Y + Math.Sin(a) * headLength);
                ctx.BeginFigure(end, false, false);
                ctx.LineTo(wing, true, false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static Geometry CreateFreehand(AnnotationItem item)
    {
        if (item.Points == null || item.Points.Count == 0) return Geometry.Empty;
        if (item.Points.Count == 1)
        {
            var p = item.Points[0];
            double r = item.Thickness / 2;
            return new EllipseGeometry(p, r, r);
        }

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(item.Points[0], false, false);
            for (int i = 1; i < item.Points.Count; i++) ctx.LineTo(item.Points[i], true, false);
        }
        geometry.Freeze();
        return geometry;
    }
}
