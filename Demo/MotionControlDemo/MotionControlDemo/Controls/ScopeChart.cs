using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MotionControlDemo.Controls;

/// <summary>一条曲线。</summary>
public sealed class ScopeSeries
{
    /// <summary>图例上显示的名字（"X 跟随误差"）。</summary>
    public required string Name { get; init; }

    /// <summary>曲线颜色。</summary>
    public required Color Color { get; init; }

    /// <summary>采样值序列，按时间先后排列（旧 → 新）。</summary>
    public required double[] Values { get; init; }

    /// <summary>相邻采样点的时间间隔（秒）。仅用于展示，绘图本身按点数均分横轴。</summary>
    public double SampleIntervalSeconds { get; init; } = 0.02;
}

/// <summary>某一时刻的整帧快照。ViewModel 每个刷新周期生成一个新的，绑定即触发重绘。</summary>
public sealed class ScopeSnapshot
{
    /// <summary>本帧要画的所有曲线。</summary>
    public required ScopeSeries[] Series { get; init; }

    /// <summary>横轴时间窗口（秒）。标题上的"最近 N s"就是它。</summary>
    public double WindowSeconds { get; init; } = 20;
}

/// <summary>
/// 滚动示波器。这里用来画跟随误差：运动时稳定在一个值，停机瞬间掉到 0 ——
/// 停顿痕在曲线上表现为一串"掉到底再冲高"的锯齿。
/// </summary>
public sealed class ScopeChart : FrameworkElement
{
    /// <summary>画布底色（与 XYPlot 保持同一套配色）。</summary>
    private static readonly Brush Bg = new SolidColorBrush(Color.FromRgb(0xFC, 0xFD, 0xFE));

    /// <summary>外边框画笔。</summary>
    private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(0xDD, 0xE3, 0xE6)), 1);

    /// <summary>网格线画笔（横向刻度线用）。</summary>
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF1)), 1);

    /// <summary>
    /// 依赖属性定义（WPF 自定义控件的必需样板）。
    /// AffectsRender 表示值一变就自动重绘，不需要手写 InvalidateVisual。
    /// </summary>
    public static readonly DependencyProperty SnapshotProperty =
        DependencyProperty.Register(nameof(Snapshot), typeof(ScopeSnapshot), typeof(ScopeChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 当前要显示的一帧数据。设成新值即触发重绘（注册时带了 AffectsRender）。
    /// 每次整体替换而不是原地改数组，是为了避免界面线程读到写了一半的数据。
    /// </summary>
    public ScopeSnapshot? Snapshot
    {
        get => (ScopeSnapshot?)GetValue(SnapshotProperty);
        set => SetValue(SnapshotProperty, value);
    }

    /// <summary>
    /// 全部绘制都在这里：背景 → 网格 → 零线 → 刻度 → 曲线 → 图例。
    /// Y 轴范围自动对称取最大值，所以误差变大时曲线不会画到框外，只是刻度变了。
    /// </summary>
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;

        dc.DrawRoundedRectangle(Bg, BorderPen, new Rect(0, 0, w, h), 6, 6);

        double padL = 46, padR = 10, padT = 26, padB = 22;
        double plotW = Math.Max(10, w - padL - padR);
        double plotH = Math.Max(10, h - padT - padB);

        var snap = Snapshot;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // ---- Y 轴范围：对称，取最大绝对值 ----
        double maxAbs = 0.02;
        if (snap != null)
        {
            foreach (var s in snap.Series)
                foreach (var v in s.Values)
                    maxAbs = Math.Max(maxAbs, Math.Abs(v));
        }
        maxAbs *= 1.15;

        double MapY(double v) => padT + plotH / 2 - v / maxAbs * (plotH / 2);
        double zeroY = MapY(0);

        // ---- 网格与刻度 ----
        for (int i = -1; i <= 1; i++)
        {
            double v = maxAbs * i / 1.0 * 0.8;
            double y = MapY(v);
            dc.DrawLine(GridPen, new Point(padL, y), new Point(padL + plotW, y));
        }
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0xC7, 0xD0, 0xD4)), 1),
                    new Point(padL, zeroY), new Point(padL + plotW, zeroY));

        DrawText(dc, $"+{maxAbs:F2}", 6, padT - 6, Brushes.Gray, dpi);
        DrawText(dc, "0", 30, zeroY - 14, Brushes.Gray, dpi);
        DrawText(dc, $"-{maxAbs:F2}", 6, padT + plotH - 12, Brushes.Gray, dpi);
        DrawText(dc, "mm", 8, padT + plotH / 2 - 6, Brushes.Gray, dpi);

        if (snap == null) return;

        // ---- 标题 ----
        DrawText(dc, $"跟随误差  （最近 {(int)snap.WindowSeconds} s）", padL, 6,
                 new SolidColorBrush(Color.FromRgb(0x44, 0x4A, 0x4E)), dpi);

        // ---- 曲线 ----
        int maxLen = 0;
        foreach (var s in snap.Series) maxLen = Math.Max(maxLen, s.Values.Length);
        if (maxLen < 2) return;

        foreach (var s in snap.Series)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool first = true;
                int n = s.Values.Length;
                for (int i = 0; i < n; i++)
                {
                    double x = padL + plotW * i / Math.Max(1, n - 1);
                    double y = Math.Clamp(MapY(s.Values[i]), padT, padT + plotH);
                    var p = new Point(x, y);
                    if (first) { ctx.BeginFigure(p, false, false); first = false; }
                    else ctx.LineTo(p, true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(s.Color), 1.6), geo);
        }

        // ---- 图例 ----
        double lx = padL + plotW - 8;
        for (int i = snap.Series.Length - 1; i >= 0; i--)
        {
            var s = snap.Series[i];
            var ft = new FormattedText(s.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                       new Typeface("Microsoft YaHei UI"), 11,
                                       new SolidColorBrush(s.Color), dpi);
            lx -= ft.Width + 14;
            dc.DrawRectangle(new SolidColorBrush(s.Color), null, new Rect(lx, 10, 8, 3));
            dc.DrawText(ft, new Point(lx + 12, 4));
            lx -= 12;
        }
    }

    /// <summary>画一段文字的统一入口（与 XYPlot 同一套写法）。DPI 用于保证高分屏下清晰。</summary>
    private static void DrawText(DrawingContext dc, string text, double x, double y, Brush brush, double dpi)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                   new Typeface("Microsoft YaHei UI"), 10.5, brush, dpi);
        dc.DrawText(ft, new Point(x, y));
    }
}
