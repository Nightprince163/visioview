using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using VisioView.Core.Model;

namespace VisioView;

/// <summary>把 PageScene 渲染为 WPF Canvas（坐标为英寸，Y 轴向下）。</summary>
public static class WpfRenderer
{
    /// <summary>缺省字体（含中文回退）。</summary>
    private const string DefaultFont = "Microsoft YaHei, Segoe UI, SimSun";

    public static Canvas Build(PageScene page)
    {
        var canvas = new Canvas
        {
            Width = page.Width,
            Height = page.Height,
            Background = Brushes.White,
        };

        foreach (var d in page.Drawables)
        {
            if (d is PathDrawable p)
                AddPath(canvas, p);
            else if (d is TextDrawable t)
                AddText(canvas, t);
            else if (d is ImageDrawable im)
                AddImage(canvas, im);
        }

        return canvas;
    }

    /// <summary>把页面渲染成 PNG（诊断/比对用）。1 英寸 = pixelsPerInch 像素。</summary>
    public static void SavePng(PageScene page, string path, double pixelsPerInch = 96)
    {
        var canvas = Build(page);
        // 画布坐标是英寸，靠 RenderTransform 放大到像素
        canvas.RenderTransform = new ScaleTransform(pixelsPerInch, pixelsPerInch);

        int pw = (int)Math.Ceiling(page.Width * pixelsPerInch);
        int ph = (int)Math.Ceiling(page.Height * pixelsPerInch);
        var host = new Canvas
        {
            Width = pw,
            Height = ph,
            Background = Brushes.White,
        };
        host.Children.Add(canvas);
        host.Measure(new Size(pw, ph));
        host.Arrange(new Rect(0, 0, pw, ph));
        host.UpdateLayout();

        var bmp = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(host);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void AddPath(Canvas canvas, PathDrawable p)
    {
        Brush? fill = MakeFillBrush(p);
        Brush? stroke = (p.NoLine || p.Stroke == null) ? null : WithOpacity(ColorFromHex(p.Stroke), p.StrokeOpacity);

        // 主路径（move/line/arc/close）
        var pg = new PathGeometry();
        if (p.EvenOddFill) pg.FillRule = FillRule.EvenOdd;
        PathFigure? fig = null;
        var ellipses = new List<_Ellipse>();
        foreach (var c in p.Commands)
        {
            switch (c)
            {
                case _Move m:
                    fig = new PathFigure { StartPoint = new Point(m.X, m.Y), IsClosed = false };
                    pg.Figures.Add(fig);
                    break;
                case _Line l:
                    fig?.Segments.Add(new LineSegment(new Point(l.X, l.Y), true));
                    break;
                case _Arc a:
                    fig?.Segments.Add(new ArcSegment(
                        new Point(a.X, a.Y), new Size(a.Rx, a.Ry), a.Rotation,
                        a.LargeArc, a.Sweep ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
                    break;
                case _Quad q:
                    fig?.Segments.Add(new QuadraticBezierSegment(
                        new Point(q.Cx, q.Cy), new Point(q.X, q.Y), true));
                    break;
                case _Cubic cb:
                    fig?.Segments.Add(new BezierSegment(
                        new Point(cb.C1x, cb.C1y), new Point(cb.C2x, cb.C2y),
                        new Point(cb.X, cb.Y), true));
                    break;
                case _Close:
                    if (fig != null) fig.IsClosed = true;
                    break;
                case _Ellipse e:
                    if (p.EvenOddFill) AddEllipseFigure(pg, e);
                    else ellipses.Add(e);
                    break;
            }
        }

        if (pg.Figures.Count > 0)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = pg,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = p.StrokeWidth,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                SnapsToDevicePixels = true,
            };
            canvas.Children.Add(path);
        }

        foreach (var e in ellipses)
        {
            var ep = new System.Windows.Shapes.Path
            {
                Data = new EllipseGeometry(new Point(e.X, e.Y), e.Rx, e.Ry),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = p.StrokeWidth,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                SnapsToDevicePixels = true,
            };
            canvas.Children.Add(ep);
        }
    }

    /// <summary>把椭圆作为闭合子路径并入复合 PathGeometry（even-odd 填充需要同一几何体）。</summary>
    private static void AddEllipseFigure(PathGeometry pg, _Ellipse e)
    {
        const double k = 0.5522847498307936; // 四分之一圆的三次贝塞尔控制柄
        var f = new PathFigure
        {
            StartPoint = new Point(e.X - e.Rx, e.Y),
            IsClosed = true,
        };
        f.Segments.Add(new BezierSegment(
            new Point(e.X - e.Rx, e.Y - e.Ry * k), new Point(e.X - e.Rx * k, e.Y - e.Ry),
            new Point(e.X, e.Y - e.Ry), true));
        f.Segments.Add(new BezierSegment(
            new Point(e.X + e.Rx * k, e.Y - e.Ry), new Point(e.X + e.Rx, e.Y - e.Ry * k),
            new Point(e.X + e.Rx, e.Y), true));
        f.Segments.Add(new BezierSegment(
            new Point(e.X + e.Rx, e.Y + e.Ry * k), new Point(e.X + e.Rx * k, e.Y + e.Ry),
            new Point(e.X, e.Y + e.Ry), true));
        f.Segments.Add(new BezierSegment(
            new Point(e.X - e.Rx * k, e.Y + e.Ry), new Point(e.X - e.Rx, e.Y + e.Ry * k),
            new Point(e.X - e.Rx, e.Y), true));
        pg.Figures.Add(f);
    }

    private static TextBlock MakeTextBlock(TextDrawable t, string text) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(ColorFromHex(t.Color)),
        FontSize = t.FontSize, // 模型 FontSize 为英寸；Canvas 已带 96× 缩放变换，故此处用英寸
        TextAlignment = TextAlignment.Left,
        FontFamily = new FontFamily(string.IsNullOrEmpty(t.FontFamily)
            ? DefaultFont
            : t.FontFamily + ", " + DefaultFont),
        FontWeight = t.Bold ? FontWeights.Bold : FontWeights.Normal,
        FontStyle = t.Italic ? FontStyles.Italic : FontStyles.Normal,
        // Visio 的正文行距是 1.2em。WPF 默认行距略大，db_schema 表格最后一行
        // 会被框底裁掉；固定行高后行数和参考一致。
        LineHeight = t.FontSize * 1.2,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
    };

    /// <summary>按 Visio Tabs 制表位逐行分段绘制，比例字体下也能列对齐。</summary>
    private static void AddTabbedText(Canvas host, TextDrawable t)
    {
        double lineH = t.FontSize * 1.2;
        double avail = double.IsNaN(host.Width) || host.Width <= 0 ? 0 : host.Width;
        var stops = t.TabStops!;
        var lines = t.Text.Replace("\r", "").Split('\n');
        double y = 0;
        for (int li = 0; li < lines.Length; li++)
        {
            var parts = lines[li].Split('\t');
            double x = 0;
            double rowH = lineH;
            for (int pi = 0; pi < parts.Length; pi++)
            {
                if (pi > 0)
                    x = pi - 1 < stops.Count ? stops[pi - 1] : x + t.FontSize * 0.5;
                if (parts[pi].Length == 0) continue;
                var seg = MakeTextBlock(t, parts[pi]);
                seg.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double naturalW = seg.DesiredSize.Width;
                // 行尾那段文字超出文本框宽度时按 Visio 的方式折行（编号列表 1.\t长句），
                // 折出的行高撑开后续显式行，避免各行重叠。留 20% 余量同非制表路径。
                if (avail > 0 && parts.Length == 2 && pi == 1 && avail - x > t.FontSize * 3 &&
                    naturalW > (avail - x) * 1.2)
                {
                    seg.Width = Math.Max(0.01, avail - x);
                    seg.TextWrapping = TextWrapping.Wrap;
                    seg.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    rowH = Math.Max(rowH, seg.DesiredSize.Height);
                }
                Canvas.SetLeft(seg, x);
                Canvas.SetTop(seg, y);
                host.Children.Add(seg);
            }
            y += rowH;
        }
    }

    private static void AddText(Canvas canvas, TextDrawable t)
    {
        var tb = MakeTextBlock(t, t.Text);
        var lines = t.Text.Replace("\r", "").Split('\n');
        if (t.LineStyles != null && t.LineStyles.Count == lines.Length)
        {
            tb.Text = string.Empty;
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) tb.Inlines.Add(new LineBreak());
                var ls = t.LineStyles[i];
                tb.Inlines.Add(new Run(lines[i])
                {
                    FontSize = ls.FontSize,
                    Foreground = new SolidColorBrush(ColorFromHex(ls.Color ?? t.Color)),
                    FontFamily = new FontFamily(string.IsNullOrEmpty(ls.FontFamily)
                        ? DefaultFont
                        : ls.FontFamily + ", " + DefaultFont),
                    FontWeight = ls.Bold ? FontWeights.Bold : FontWeights.Normal,
                    FontStyle = ls.Italic ? FontStyles.Italic : FontStyles.Normal,
                });
            }
        }
        tb.TextAlignment = t.HorizontalAlignment switch
        {
            0 => TextAlignment.Left,
            2 => TextAlignment.Right,
            _ => TextAlignment.Center,
        };

        // 显式文字框 + 非居中对齐：放进与 Visio 文本框等大的容器里定位。
        // 旧实现一律把TextBlock中心对到TxtPin，表头/正文的左对齐和顶对齐全部丢失。
        bool useBox = t.BoxLeft.HasValue && t.BoxTop.HasValue &&
                      t.BoxWidth.HasValue && t.BoxHeight.HasValue &&
                      (t.HorizontalAlignment != 1 || t.VerticalAlignment != 1);
        if (useBox)
        {
            double bw = Math.Max(0.01, t.BoxWidth!.Value);
            double bh = Math.Max(0.01, t.BoxHeight!.Value);
            var host = new Canvas { Width = bw, Height = bh };
            Canvas.SetLeft(host, t.BoxLeft!.Value);
            Canvas.SetTop(host, t.BoxTop!.Value);

            if (t.TabStops is { Count: > 0 } && t.Text.IndexOf('\t') >= 0)
            {
                AddTabbedText(host, t);
                canvas.Children.Add(host);
                return;
            }

            tb.TextWrapping = TextWrapping.NoWrap; // 显式换行由 VSDX 给出，不让 WPF 再拦腰折断
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double naturalW = tb.DesiredSize.Width;
            double tx = 0;
            // Visio 的文本块宽度就是 TxtWidth：文字明显超出（超过 20% 余量，涵盖字体度量差异）
            // 时 Visio 是折行而不是溢出（zero-trust 大标题：10.5in 框装 79 个字符 → 两行左对齐）。
            // 余量以内仍按原逻辑不折行，避免比 Visio 字体略宽的标签被拦腰折断。
            if (naturalW > bw * 1.2)
            {
                tb.Width = bw;
                tb.TextWrapping = TextWrapping.Wrap;
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                naturalW = bw;
            }
            if (t.HorizontalAlignment != 0)
            {
                if (naturalW > bw)
                {
                    // 文字比 Visio 文本框宽时不裁切，按对齐方式溢出显示。
                    tx = t.HorizontalAlignment == 2 ? bw - naturalW : (bw - naturalW) / 2;
                }
                else tb.Width = bw;
            }
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double ty = t.VerticalAlignment switch
            {
                0 => 0,
                // 底部对齐：允许负值让文字向上溢出（WPF 行高可能大于 TxtHeight），
                // 保证文字底边贴框底；clamp 到 0 会让文字向下溢出到白条/下层元素。
                2 => bh - tb.DesiredSize.Height,
                _ => Math.Max(0, (bh - tb.DesiredSize.Height) / 2),
            };
            Canvas.SetLeft(tb, tx);
            Canvas.SetTop(tb, ty);
            host.Children.Add(tb);
            canvas.Children.Add(host);
            return;
        }

        if (t.MaxWidth.HasValue)
        {
            tb.Width = t.MaxWidth.Value;
            tb.TextWrapping = TextWrapping.Wrap;
        }
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = tb.DesiredSize.Width;
        var h = tb.DesiredSize.Height;
        Canvas.SetLeft(tb, t.CenterX - w / 2);
        Canvas.SetTop(tb, t.CenterY - h / 2);

        // 绕文字中心旋转（WPF 的正角是屏幕顺时针，模型里是 Visio 的逆时针，故取反）
        if (Math.Abs(t.RotationDeg) > 0.05)
        {
            tb.RenderTransformOrigin = new Point(0.5, 0.5);
            tb.RenderTransform = new RotateTransform(-t.RotationDeg);
        }
        canvas.Children.Add(tb);
    }

    private static void AddImage(Canvas canvas, ImageDrawable im)
    {
        if (im.Data.Length == 0 || im.W <= 0 || im.H <= 0) return;
        try
        {
            BitmapSource bmp;
            if (im.Mime == "image/x-emf")
            {
                // WPF 的 BitmapImage 不支持 EMF/WMF（图例 Symbol 列就是 EMF）。用 GDI+
                // 的 Metafile 按目标尺寸的 4 倍栅格化，再转成 WPF 位图；高分辨率保证
                // 放大导出 PNG 时线条仍清晰。
                bmp = DecodeMetafile(im.Data, im.W, im.H);
            }
            else
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;   // 一次性读入，避免流关闭后失效
                bi.StreamSource = new MemoryStream(im.Data);
                bi.EndInit();
                bi.Freeze();
                bmp = bi;
            }

            var img = new System.Windows.Controls.Image
            {
                Source = bmp,
                Width = im.W,
                Height = im.H,
                // EMF 图标有自身宽高比（如摄像头 0.134x0.2 的单元格里是细长图），
                // Fill 会把它拉扁/拉胖；Uniform 保持比例并在单元格内居中。
                Stretch = Stretch.Uniform,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(img, im.X);
            Canvas.SetTop(img, im.Y);
            canvas.Children.Add(img);
        }
        catch { /* 图片格式不可解码时静默跳过，不影响其它图形 */ }
    }

    /// <summary>把 EMF/WMF 矢量元文件栅格化为 WPF 位图。按逻辑英寸 4 倍采样以保留细节。</summary>
    private static BitmapSource DecodeMetafile(byte[] data, double widthInches, double heightInches)
    {
        const double dpi = 96.0 * 4;
        int px = Math.Max(1, (int)Math.Ceiling(widthInches * dpi));
        int py = Math.Max(1, (int)Math.Ceiling(heightInches * dpi));
        using var stream = new MemoryStream(data);
        using var mf = new System.Drawing.Imaging.Metafile(stream);
        var bmp = new System.Drawing.Bitmap(px, py,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(mf, new System.Drawing.Rectangle(0, 0, px, py));
            g.Flush();
            var hbmp = bmp.GetHbitmap(System.Drawing.Color.Transparent);
            try
            {
                return System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hbmp, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(px, py));
            }
            finally
            {
                // GDI 位图句柄必须由 GDI32.DeleteObject 释放
                DeleteObject(hbmp);
            }
        }
        finally
        {
            bmp.Dispose();
        }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>
    /// 生成路径的填充画刷：渐变 &gt; 图案（FillPattern 2-24）&gt; 纯色。
    /// 渐变用 LinearGradientBrush，StartPoint/EndPoint 按角度投影到单位方块。
    /// ms_diagrams 的池 GradientAngle=π/2（Visio 90°=自下而上），渲染成自上而下的
    /// 浅蓝/橙/红渐变，与 Visio 参考一致。
    /// </summary>
    private static Brush? MakeFillBrush(PathDrawable p)
    {
        if (p.GradientStops is { Count: >= 2 } stops)
        {
            // 径向渐变（Visio FillGradientDir 1..7）：源头按官方 SvgPublish 输出实测映射
            //（dir=4 → 顶边中心 cx=0.5,cy=0,r=1.1，见 EngineeringProblem 的磁带内孔）。
            if (p.GradientDir is >= 1 and <= 7)
            {
                var (ox, oy) = p.GradientDir switch
                {
                    1 => (1.0, 1.0), 2 => (0.0, 1.0), 3 => (0.5, 0.5), 4 => (0.5, 0.0),
                    5 => (0.5, 1.0), 6 => (1.0, 0.0), _ => (0.0, 0.0),
                };
                var rb = new RadialGradientBrush
                {
                    Center = new Point(ox, oy),
                    GradientOrigin = new Point(ox, oy),
                    RadiusX = 1.1,
                    RadiusY = 1.1,
                    GradientStops = GradientStopOffsets(stops, p.FillOpacity),
                    MappingMode = BrushMappingMode.RelativeToBoundingBox,
                };
                rb.Freeze();
                return rb;
            }
            // Visio 角度：0°=左→右，90°=下→上（内部 Y 轴向上）。
            // 屏幕 Y 向下，所以 90° 时渐变应从上(pos=0)到下(pos=1)。
            double ang = p.GradientAngle;
            double dx = Math.Cos(ang), dy = Math.Sin(ang);
            // 单位方块中把方向向量缩放到恰好覆盖 0..1 的投影区间。
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            double scale = ax > 1e-9 ? 1.0 / (2 * ax) : 1.0 / (2 * ay);
            double cx = 0.5, cy = 0.5;
            // 屏幕 Y 翻转：Visio 的正 sin（向上）对应屏幕向上（Y 减小）。
            var start = new Point(cx - dx * scale, cy + dy * scale);
            var end = new Point(cx + dx * scale, cy - dy * scale);
            var gb = new LinearGradientBrush
            {
                StartPoint = start,
                EndPoint = end,
                GradientStops = GradientStopOffsets(stops, p.FillOpacity),
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
            };
            gb.Freeze();
            return gb;
        }
        if (p.NoFill || p.Fill == null) return null;
        if (p.FillPatternIndex >= 2 && p.FillPatternIndex <= 24)
            return PatternBrush(p.FillPatternIndex, p.Fill, p.FillBkgnd, p.FillOpacity);
        return WithOpacity(ColorFromHex(p.Fill), p.FillOpacity);
    }

    private static GradientStopCollection GradientStopOffsets(
        IReadOnlyList<GradientStopDef> stops, double opacity)
    {
        var coll = new GradientStopCollection();
        foreach (var s in stops)
        {
            var c = ColorFromHex(s.Color);
            double a = Math.Clamp(s.Opacity, 0, 1) * Math.Clamp(opacity < 0.999 ? opacity : 1, 0, 1);
            if (a < 0.999) c.A = (byte)Math.Clamp(Math.Round(a * 255), 0, 255);
            coll.Add(new GradientStop(c, Math.Clamp(s.Position, 0, 1)));
        }
        return coll;
    }

    /// <summary>
    /// Visio 内置填充图案（FillPattern 2-24，Fill 对话框顺序）的平铺画刷。
    /// 每个图案一个正方形 tile：底色 FillBkgnd + 图案线条 FillForegnd。
    /// 图案语义对照 Visio 填充图案表：2=深色上行斜线、5=深色下行斜线、
    /// 6=横线、7=竖线、3/23=网格、4/24=菱形、17=棋盘、18=格栅、
    /// 8-12=点阵、13-16/19-22=宽窄线变体。
    /// </summary>
    private static Brush? PatternBrush(int pattern, string fgHex, string? bgHex, double opacity)
    {
        // (tile 英寸, 线条宽英寸) —— 密度参考 Visio 图案的视觉比例
        var (s, w) = pattern switch
        {
            2 or 5 => (0.05, 0.009),      // 深色对角斜线（2 上行 "/"，5 下行 "\"）
            3 => (0.12, 0.008),           // 大网格
            4 => (0.12, 0.008),           // 大菱形描边
            6 => (0.05, 0.009),           // 深色横线
            7 => (0.05, 0.009),           // 深色竖线
            13 => (0.12, 0.012),          // 宽横线
            14 => (0.12, 0.012),          // 宽竖线
            15 or 16 => (0.05, 0.006),    // 浅对角斜线
            17 => (0.06, 0),              // 棋盘
            18 => (0.08, 0.005),          // 格栅（细双斜线）
            19 => (0.035, 0.007),         // 密横线
            20 => (0.035, 0.007),         // 密竖线
            21 or 22 => (0.035, 0.007),   // 密斜线
            23 => (0.05, 0.007),          // 小网格
            24 => (0.05, 0.007),          // 小菱形描边
            _ => (0.05, 0.008),           // 8-12 点阵等
        };
        var fg = ColorFromHex(fgHex);
        var group = new DrawingGroup();
        if (bgHex != null)
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(ColorFromHex(bgHex)), null,
                new RectangleGeometry(new Rect(0, 0, s, s))));

        void AddLines(Geometry geo) =>
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(fg), null, geo));

        switch (pattern)
        {
            case 2:  // 上行斜线 "/"：贯穿 tile 的斜带
            case 5:  // 下行斜线 "\"：镜像
            case 15: case 16: case 21: case 22:
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    bool up = pattern is 2 or 16 or 22;
                    if (up)
                    {
                        ctx.BeginFigure(new Point(0, 0), true, true);
                        ctx.LineTo(new Point(w, 0), true, false);
                        ctx.LineTo(new Point(s, s), true, false);
                        ctx.LineTo(new Point(s - w, s), true, false);
                    }
                    else
                    {
                        ctx.BeginFigure(new Point(0, s), true, true);
                        ctx.LineTo(new Point(w, s), true, false);
                        ctx.LineTo(new Point(s, 0), true, false);
                        ctx.LineTo(new Point(s - w, 0), true, false);
                    }
                }
                geo.Freeze();
                AddLines(geo);
                break;
            }
            case 6: case 7: case 13: case 14: case 19: case 20:   // 横线 / 竖线
            {
                bool horiz = pattern is 6 or 13 or 19;
                var r = horiz ? new Rect(0, s / 2 - w / 2, s, w) : new Rect(s / 2 - w / 2, 0, w, s);
                AddLines(new RectangleGeometry(r));
                break;
            }
            case 3: case 23:   // 网格：横 + 竖
            {
                AddLines(new RectangleGeometry(new Rect(0, s / 2 - w / 2, s, w)));
                AddLines(new RectangleGeometry(new Rect(s / 2 - w / 2, 0, w, s)));
                break;
            }
            case 4: case 24:   // 菱形描边：tile 内旋转 45° 的方框（stroke，非填充）
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(s / 2, 0), false, true);
                    ctx.LineTo(new Point(s, s / 2), true, false);
                    ctx.LineTo(new Point(s / 2, s), true, false);
                    ctx.LineTo(new Point(0, s / 2), true, false);
                }
                geo.Freeze();
                var pen = new Pen(new SolidColorBrush(fg), w);
                group.Children.Add(new GeometryDrawing(null, pen, geo));
                break;
            }
            case 17:   // 棋盘：两个交错实心块
            {
                double h = s / 2;
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(fg), null,
                    new RectangleGeometry(new Rect(0, 0, h, h))));
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(fg), null,
                    new RectangleGeometry(new Rect(h, h, h, h))));
                break;
            }
            case 18:   // 格栅：两条对角细线 "×"
            {
                var g1 = new LineGeometry(new Point(0, 0), new Point(s, s));
                var g2 = new LineGeometry(new Point(0, s), new Point(s, 0));
                var pen = new Pen(new SolidColorBrush(fg), w);
                group.Children.Add(new GeometryDrawing(null, pen, g1));
                group.Children.Add(new GeometryDrawing(null, pen, g2));
                break;
            }
            default:   // 8-12 点阵：中心圆点，密度随编号变化
            {
                double r = pattern switch
                {
                    8 => 0.006, 9 => 0.008, 10 => 0.010, 11 => 0.008, 12 => 0.005,
                    _ => 0.007,
                };
                AddLines(new EllipseGeometry(new Point(s / 2, s / 2), r, r));
                break;
            }
        }
        group.Freeze();
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, s, s),
            Viewbox = new Rect(0, 0, s, s),
            ViewportUnits = BrushMappingMode.Absolute,
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
            Opacity = Math.Clamp(opacity, 0, 1),
        };
        brush.Freeze();
        return brush;
    }

    private static Brush WithOpacity(Color color, double opacity)
    {
        if (opacity >= 0.999) return new SolidColorBrush(color);
        color.A = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        return new SolidColorBrush(color);
    }

    private static Color ColorFromHex(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex)!;
        }
        catch
        {
            return Colors.Black;
        }
    }
}
