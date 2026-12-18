using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MotionControlDemo.Controls;

/// <summary>
/// XY 平台俯视图：目标圆（虚线）、实际轨迹（蓝线）、指令点与实际点。
/// 指令点（空心）跑在实际点（实心）前面 —— 那段距离就是跟随误差，肉眼可见。
/// </summary>
public sealed class XYPlot : FrameworkElement
{
    /// <summary>画布底色（极浅灰蓝）。static readonly 是为了整个程序只创建一次，而不是每帧新建画刷。</summary>
    private static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0xFC, 0xFD, 0xFE));

    /// <summary>网格线画笔（每 20 mm 一条，用很淡的灰，避免抢视觉焦点）。</summary>
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF1)), 1);

    /// <summary>外边框画笔。</summary>
    private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(0xDD, 0xE3, 0xE6)), 1);

    /// <summary>目标圆半径（mm）依赖属性。AffectsRender：值一变自动重绘。</summary>
    public static readonly DependencyProperty TargetRadiusProperty =
        DependencyProperty.Register(nameof(TargetRadius), typeof(double), typeof(XYPlot),
            new FrameworkPropertyMetadata(40.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>实际轨迹点序列依赖属性。</summary>
    public static readonly DependencyProperty TrailProperty =
        DependencyProperty.Register(nameof(Trail), typeof(IReadOnlyList<Point>), typeof(XYPlot),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>指令位置点依赖属性。</summary>
    public static readonly DependencyProperty CommandPointProperty =
        DependencyProperty.Register(nameof(CommandPoint), typeof(Point), typeof(XYPlot),
            new FrameworkPropertyMetadata(new Point(0, 0), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>实际位置点依赖属性。</summary>
    public static readonly DependencyProperty ActualPointProperty =
        DependencyProperty.Register(nameof(ActualPoint), typeof(Point), typeof(XYPlot),
            new FrameworkPropertyMetadata(new Point(0, 0), FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>目标圆的半径（mm）。只影响虚线圆和视野范围，不参与运动计算。</summary>
    public double TargetRadius
    {
        get => (double)GetValue(TargetRadiusProperty);
        set => SetValue(TargetRadiusProperty, value);
    }

    /// <summary>实际轨迹点序列（mm）。ViewModel 每帧丢一个采样点进来，超出上限就丢最老的。</summary>
    public IReadOnlyList<Point>? Trail
    {
        get => (IReadOnlyList<Point>?)GetValue(TrailProperty);
        set => SetValue(TrailProperty, value);
    }

    /// <summary>指令位置（mm）。图上画成空心圈，它总是跑在实际点前面。</summary>
    public Point CommandPoint
    {
        get => (Point)GetValue(CommandPointProperty);
        set => SetValue(CommandPointProperty, value);
    }

    /// <summary>实际位置（mm）。图上画成实心红点，落后于指令点的距离就是跟随误差。</summary>
    public Point ActualPoint
    {
        get => (Point)GetValue(ActualPointProperty);
        set => SetValue(ActualPointProperty, value);
    }

    /// <summary>
    /// 绘制顺序：网格 → 坐标轴 → 目标圆（虚线）→ 实际轨迹（蓝线）→ 指令点与位置点（含误差连线）。
    /// 视野固定为 (2R + 30) mm 见方，所以圆变大时看起来会变大，不会自动缩放。
    /// </summary>
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;

        dc.DrawRoundedRectangle(Bg, BorderPen, new Rect(0, 0, w, h), 6, 6);

        double r = Math.Max(1, TargetRadius);
        double halfSpan = r + 15;                    // 视野半宽（mm）
        double scale = Math.Min(w, h) / (2 * halfSpan);
        double ox = w / 2, oy = h / 2;

        Point Map(double x, double y) => new(ox + x * scale, oy - y * scale);

        // ---- 网格（每 20 mm）----
        for (double g = -halfSpan; g <= halfSpan; g += 20)
        {
            var p1 = Map(g, -halfSpan);
            var p2 = Map(g, halfSpan);
            dc.DrawLine(GridPen, p1, p2);
            var q1 = Map(-halfSpan, g);
            var q2 = Map(halfSpan, g);
            dc.DrawLine(GridPen, q1, q2);
        }

        // ---- 坐标轴 ----
        var axisPen = new Pen(new SolidColorBrush(Color.FromRgb(0xC7, 0xD0, 0xD4)), 1.2);
        dc.DrawLine(axisPen, Map(-halfSpan, 0), Map(halfSpan, 0));
        dc.DrawLine(axisPen, Map(0, -halfSpan), Map(0, halfSpan));

        // ---- 目标圆 ----
        var dash = new Pen(new SolidColorBrush(Color.FromRgb(0x95, 0xA5, 0xA6)), 1.2)
        {
            DashStyle = new DashStyle(new double[] { 5, 4 }, 0)
        };
        dc.DrawEllipse(null, dash, Map(0, 0), r * scale, r * scale);

        // ---- 实际轨迹 ----
        var trail = Trail;
        if (trail is { Count: > 1 })
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool first = true;
                foreach (var p in trail)
                {
                    var q = Map(p.X, p.Y);
                    if (first) { ctx.BeginFigure(q, false, false); first = false; }
                    else ctx.LineTo(q, true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x6F, 0xB5)), 1.8), geo);
        }

        // ---- 指令点（空心）与实际点（实心）----
        var cmd = Map(CommandPoint.X, CommandPoint.Y);
        var act = Map(ActualPoint.X, ActualPoint.Y);

        var linkPen = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xE6, 0x7E, 0x22)), 1.4)
        {
            DashStyle = new DashStyle(new double[] { 3, 3 }, 0)
        };
        dc.DrawLine(linkPen, act, cmd);

        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x6F, 0xB5)), 1.8), cmd, 5.5, 5.5);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)), null, act, 4.0, 4.0);

        // ---- 图例 ----
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DrawText(dc, "指令位置", 12, h - 46, new SolidColorBrush(Color.FromRgb(0x2C, 0x6F, 0xB5)), dpi);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x6F, 0xB5)), 1.8),
                       new Point(86, h - 38), 4.5, 4.5);

        DrawText(dc, "实际位置", 100, h - 46, new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)), dpi);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)), null,
                       new Point(174, h - 38), 3.5, 3.5);

        DrawText(dc, $"{halfSpan * 2:F0} mm × {halfSpan * 2:F0} mm", 12, 10,
                 new SolidColorBrush(Color.FromRgb(0x90, 0x99, 0x9B)), dpi);
    }

    /// <summary>画一段文字的统一入口。DPI 必须传进来，否则高分屏上字会糊。</summary>
    private static void DrawText(DrawingContext dc, string text, double x, double y, Brush brush, double dpi)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                   new Typeface("Microsoft YaHei UI"), 11.5, brush, dpi);
        dc.DrawText(ft, new Point(x, y));
    }
}
