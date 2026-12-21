namespace VisioView.Core.Model;

/// <summary>渐变的单个色标：Position 0..1，Color 为 #RRGGBB。</summary>
public sealed class GradientStopDef
{
    public double Position { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    /// <summary>色标不透明度 0..1（Visio GradientStopColorTrans：0=不透明）。</summary>
    public double Opacity { get; set; } = 1;
    public GradientStopDef(double position, string color) { Position = position; Color = color; }
    public GradientStopDef() { }
}

/// <summary>整份文档解析后的场景（页面列表）。</summary>
public class Scene
{
    public List<PageScene> Pages { get; } = new();
}

public class PageScene
{
    public string Name { get; set; } = "";
    /// <summary>页面宽度/高度（Visio 页单位，通常为英寸）。</summary>
    public double Width { get; set; } = 11;
    public double Height { get; set; } = 8.5;
    public List<Drawable> Drawables { get; } = new();
}

public abstract class Drawable
{
    public double MinX = double.MaxValue, MinY = double.MaxValue;
    public double MaxX = double.MinValue, MaxY = double.MinValue;

    public void Include(double x, double y)
    {
        if (x < MinX) MinX = x;
        if (y < MinY) MinY = y;
        if (x > MaxX) MaxX = x;
        if (y > MaxY) MaxY = y;
    }

    public bool HasBounds => MaxX >= MinX;
}

public class PathDrawable : Drawable
{
    /// <summary>已变换到页面坐标（Y 已翻转）的可渲染指令。</summary>
    public List<ILowCmd> Commands { get; } = new();
    /// <summary>填充颜色 #RRGGBB（纯色或图案的线条色），为 null 表示无填充。</summary>
    public string? Fill { get; set; }
    /// <summary>
    /// Visio FillPattern 图案索引（1=纯色，2-24=内置图案，见 Style.FillPattern 注释）。
    /// ≥2 时按图案平铺渲染：线条色=Fill，底色=FillBkgnd。
    /// </summary>
    public int FillPatternIndex { get; set; } = 1;
    /// <summary>图案填充的背景色 #RRGGBB；null 表示透明底。</summary>
    public string? FillBkgnd { get; set; }
    /// <summary>线性渐变色标；非 null 时优先于纯色 Fill。来自 Visio FillGradient 段。</summary>
    public IReadOnlyList<GradientStopDef>? GradientStops { get; set; }
    /// <summary>渐变方向角（弧度，屏幕坐标 Y 向下）；ms_diagrams 池为 π/2 即上下渐变。</summary>
    public double GradientAngle { get; set; }
    /// <summary>渐变类型：0=线性（按 GradientAngle），1..7=径向（Visio FillGradientDir，源头位置见渲染器）。</summary>
    public int GradientDir { get; set; }
    /// <summary>描边颜色 #RRGGBB，为 null 表示无描边。</summary>
    public string? Stroke { get; set; }
    public double StrokeWidth { get; set; } = 1;
    public bool NoFill { get; set; }
    public bool NoLine { get; set; }
    /// <summary>填充不透明度 0..1（1=完全不透明）。来自 Visio 的 FillForegndTrans。</summary>
    public double FillOpacity { get; set; } = 1;
    /// <summary>描边不透明度 0..1（1=完全不透明）。来自 Visio 的 LineColorTrans。</summary>
    public double StrokeOpacity { get; set; } = 1;
    /// <summary>
    /// 用 even-odd 规则填充所有子路径。同一形状含多个 Geometry 段（如地球网格面板 + 圆盘）
    /// 时，Visio 把重叠区域视为镂空；分段绘制会让后画的圆盘盖住面板。
    /// </summary>
    public bool EvenOddFill { get; set; }
}

public sealed class TextLineStyle
{
    public double FontSize { get; set; } = 0.1667;
    public string? Color { get; set; }
    public string? FontFamily { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
}

public class TextDrawable : Drawable
{
    public string Text { get; set; } = "";
    public string Color { get; set; } = "#000000";
    /// <summary>字号（已换算为页单位的高度）。</summary>
    public double FontSize { get; set; } = 0.1667;
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    /// <summary>可用文本框宽度（英寸，对应 TxtWidth）。为 null 表示不换行。</summary>
    public double? MaxWidth { get; set; }
    /// <summary>水平对齐：0=左，1=中，2=右（Visio Paragraph.HorzAlign）。</summary>
    public int HorizontalAlignment { get; set; } = 1;
    /// <summary>垂直对齐：0=上，1=中，2=下（Visio VerticalAlign）。</summary>
    public int VerticalAlignment { get; set; } = 1;
    /// <summary>文字框在页面坐标中的位置/尺寸（含内边距）。非居中对齐时用它定位。</summary>
    public double? BoxLeft { get; set; }
    public double? BoxTop { get; set; }
    public double? BoxWidth { get; set; }
    public double? BoxHeight { get; set; }
    /// <summary>Visio Tabs 段的制表位（页面英寸，相对文字框左边缘）。</summary>
    public IReadOnlyList<double>? TabStops { get; set; }
    /// <summary>每段文字的 Character run 样式；数量与文本行数一致时才生效。</summary>
    public IReadOnlyList<TextLineStyle>? LineStyles { get; set; }
    /// <summary>加粗（Character.Style bit0）。</summary>
    public bool Bold { get; set; }
    /// <summary>斜体（Character.Style bit1）。</summary>
    public bool Italic { get; set; }
    /// <summary>字体名（Character.Font），为 null 表示用渲染器默认字体。</summary>
    public string? FontFamily { get; set; }
    /// <summary>
    /// 文字旋转角（度）。正值 = 在 Visio 坐标里逆时针（Y 轴向上）；
    /// 渲染到屏幕坐标（Y 轴向下）时取反。由形状 Angle 与 TxtAngle 叠加而来。
    /// </summary>
    public double RotationDeg { get; set; }
}

/// <summary>嵌入的图片（Visio 的 Foreign 形状），Data 为原始字节，按轴对齐框绘制。</summary>
public class ImageDrawable : Drawable
{
    public byte[] Data { get; set; } = Array.Empty<byte>();
    public string Mime { get; set; } = "image/png";
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

// 低层渲染指令（页面坐标，Y 轴向下）。
public interface ILowCmd { }

public class _Move : ILowCmd
{
    public double X, Y;
    public _Move(double x, double y) { X = x; Y = y; }
}

public class _Line : ILowCmd
{
    public double X, Y;
    public _Line(double x, double y) { X = x; Y = y; }
}

public class _Arc : ILowCmd
{
    public double X, Y, Rx, Ry, Rotation;
    public bool LargeArc, Sweep;
    public _Arc(double x, double y, double rx, double ry, double rot, bool la, bool sw)
    {
        X = x; Y = y; Rx = rx; Ry = ry; Rotation = rot; LargeArc = la; Sweep = sw;
    }
}

/// <summary>二次贝塞尔：用于 Visio 的 EllipticalArcTo（A/B 为两端切线交点，即控制点）。</summary>
public class _Quad : ILowCmd
{
    public double Cx, Cy, X, Y;
    public _Quad(double cx, double cy, double x, double y) { Cx = cx; Cy = cy; X = x; Y = y; }
}

/// <summary>三次贝塞尔：用于 Visio 的 NURBSTo 曲线连接线（控制点由 E 单元格的 NURBS(...) 还原）。</summary>
public class _Cubic : ILowCmd
{
    public double C1x, C1y, C2x, C2y, X, Y;
    public _Cubic(double c1x, double c1y, double c2x, double c2y, double x, double y)
    {
        C1x = c1x; C1y = c1y; C2x = c2x; C2y = c2y; X = x; Y = y;
    }
}

public class _Ellipse : ILowCmd
{
    public double X, Y, Rx, Ry;
    public _Ellipse(double x, double y, double rx, double ry) { X = x; Y = y; Rx = rx; Ry = ry; }
}

public class _Close : ILowCmd { }
