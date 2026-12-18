using System.Diagnostics;
using MotionControlDemo.Abstractions;
using MotionControlDemo.Simulator;

namespace MotionControlDemo.Runtime;

/// <summary>一次画圆任务的参数。</summary>
public sealed class CircleJob
{
    /// <summary>圆心 X（mm）。</summary>
    public double Cx { get; init; }

    /// <summary>圆心 Y（mm）。</summary>
    public double Cy { get; init; }

    /// <summary>半径（mm）。</summary>
    public double Radius { get; init; } = 40;

    /// <summary>沿路径的进给速度（mm/s）。这是"沿弧长"的速度，不是单轴速度。</summary>
    public double Feed { get; init; } = 100;      // mm/s

    /// <summary>加速度（mm/s²）。</summary>
    public double Acc { get; init; } = 500;

    /// <summary>减速度（mm/s²）。</summary>
    public double Dec { get; init; } = 500;

    /// <summary>圆弧离散允许的弦高误差（mm）。决定圆被切成多少段。</summary>
    public double ChordTolerance { get; init; } = 0.02;

    /// <summary>圆周长（mm）= 2πR。连续模式的理论耗时就是拿它做一次整体规划算出来的。</summary>
    public double Circumference => 2 * Math.PI * Radius;
}

/// <summary>
/// 工艺层：负责"把圆变成指令流"，不关心卡是谁家的。
///
/// 这里刻意提供两种下发方式，用来对比《运动控制卡开发详解》第 5 节的两个坑：
///   · 连续：边执行边补，保持缓冲有货 → 速度连续
///   · 逐条：发一条、等规划完、再发下一条 → 每段都停（接刀痕）
/// </summary>
public sealed class MotionService
{
    /// <summary>控制卡（只依赖接口，换真卡不用改这个类）。</summary>
    private readonly IMotionCard _card;

    /// <summary>参与插补的轴号：X = 0，Y = 1。</summary>
    private readonly int[] _xy = { 0, 1 };

    /// <summary>X 轴句柄，用于查 PlanDone / 位置。</summary>
    private readonly IAxis _x;

    /// <summary>Y 轴句柄。</summary>
    private readonly IAxis _y;

    /// <summary>绑定一张卡，并取出 X/Y 两个轴句柄。构造后不会自动使能或归位。</summary>
    public MotionService(IMotionCard card)
    {
        _card = card;
        _x = card.GetAxis(0);
        _y = card.GetAxis(1);
    }

    /// <summary>按弦高误差把圆离散成小线段。段数 ∝ 1/√弦高。</summary>
    public static List<(double X, double Y)> BuildCirclePoints(CircleJob job)
    {
        double r = job.Radius;
        double tol = Math.Clamp(job.ChordTolerance, 1e-4, r * 0.5);

        // 弦高 h 对应的圆心角：dθ = 2·acos(1 − h/r)
        double dTheta = 2 * Math.Acos(Math.Clamp(1 - tol / r, -1, 1));
        int n = Math.Max(8, (int)Math.Ceiling(2 * Math.PI / dTheta));

        var pts = new List<(double, double)>(n);
        for (int i = 1; i <= n; i++)
        {
            double th = 2 * Math.PI * i / n;
            pts.Add((job.Cx + r * Math.Cos(th), job.Cy + r * Math.Sin(th)));
        }
        return pts;
    }

    /// <summary>把轴移动到圆周起点，并清空缓冲。</summary>
    public void PrepareStart(CircleJob job)
    {
        _card.ClearGroupFifo(_xy);
        _card.Line2D(_xy, job.Cx + job.Radius, job.Cy, vel: 150, acc: 800, dec: 800);
        WaitPlanDone(CancellationToken.None);
    }

    /// <summary>连续模式：先填满缓冲，执行中持续补充，保证缓冲永不为空。</summary>
    public Task<bool> RunContinuousAsync(CircleJob job, CancellationToken ct)
        => Task.Run(() => RunContinuous(job, ct));

    /// <summary>逐条模式：故意复现错误写法——每段都等规划结束。</summary>
    public Task<bool> RunSequentialAsync(CircleJob job, CancellationToken ct)
        => Task.Run(() => RunSequential(job, ct));

    /// <summary>
    /// 同步版本，便于自检与控制台调用。返回 false 表示被取消（不是故障）。
    ///
    /// 这里刻意不用"取消就抛 OperationCanceledException"：
    /// 点"停止"是用户主动操作，属于正常流程而非异常。
    /// 抛异常会导致 ① 每次停止在调试器里中断一次 ② 上层要写 catch 才能区分"取消"和"真出错"。
    /// 用返回值表达，调用方一眼就能看清两条分支。
    /// </summary>
    public bool RunContinuous(CircleJob job, CancellationToken ct)
    {
        var pts = BuildCirclePoints(job);

        // 连续下发的要义：一有位置就塞，让缓冲始终有货。
        // Line2D 在缓冲满时阻塞等待（而不是返回"忙"让上层空转），
        // 这里一次 for 循环就把整圈喂完；讲课时可以在这里加断点看 FifoCount。
        foreach (var (x, y) in pts)
        {
            if (!_card.Line2D(_xy, x, y, job.Feed, job.Acc, job.Dec, ct))
                return false;      // 缓冲等待中被取消
        }

        return WaitPlanDone(ct);
    }

    /// <summary>同步版本的逐条模式。返回 false 表示被取消。</summary>
    public bool RunSequential(CircleJob job, CancellationToken ct)
    {
        var pts = BuildCirclePoints(job);

        foreach (var (x, y) in pts)
        {
            if (!_card.Line2D(_xy, x, y, job.Feed, job.Acc, job.Dec, ct))
                return false;

            // ↓ 就是这一句造成的停顿：缓冲里只有一条，规划完就空了
            if (!WaitPlanDone(ct)) return false;
        }
        return true;
    }

    /// <summary>等所有轴规划结束。返回 false 表示等待中被取消。</summary>
    private bool WaitPlanDone(CancellationToken ct)
    {
        while (!_x.PlanDone || !_y.PlanDone)
        {
            if (ct.IsCancellationRequested) return false;
            Thread.Sleep(1);
        }
        return true;
    }

    // ---------------------------------------------------------------- 理论时间估算（用于对比）

    /// <summary>连续模式的理论时间：整条路径一次规划。</summary>
    public static double EstimateContinuousTime(CircleJob job)
    {
        var p = new TProfile(job.Circumference, job.Feed, job.Acc, job.Dec, 0, 0);
        return p.TotalTime;
    }

    /// <summary>逐条模式的理论时间：每段都从静止加速、减速到静止。</summary>
    public static double EstimateSequentialTime(CircleJob job)
    {
        var pts = BuildCirclePoints(job);
        double total = 0;
        double cx = job.Cx + job.Radius, cy = job.Cy;

        foreach (var (x, y) in pts)
        {
            double len = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
            total += new TProfile(len, job.Feed, job.Acc, job.Dec, 0, 0).TotalTime;
            cx = x;
            cy = y;
        }
        return total;
    }

    /// <summary>跑一次计时包装，返回实际耗时。</summary>
    public static async Task<double> TimeAsync(Func<Task> action)
    {
        var sw = Stopwatch.StartNew();
        await action();
        sw.Stop();
        return sw.Elapsed.TotalSeconds;
    }
}
