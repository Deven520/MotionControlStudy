using System.Diagnostics;
using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Simulator;

/// <summary>
/// 仿真控制卡：不需要任何硬件，就能完整跑通"轨迹生成 → FIFO → 插补 → 伺服跟随"的全链路。
///
/// 引擎线程按 1 ms 一个周期推进，但用 Stopwatch 补偿系统调度的抖动，
/// 所以即使 Thread.Sleep(1) 实际睡了 15 ms，仿真出来的物理时间仍然是准的
/// （只是位置更新变成"一次推进 15 拍"，对演示没有影响）。
/// </summary>
public sealed class SimulatedCard : IMotionCard
{
    /// <summary>控制周期（ms）。改成 0.25 可以模拟高速卡。</summary>
    public const double TickMs = 1.0;

    /// <summary>卡上的所有轴（内部用具体类型，便于访问 CmdPos 等 internal 成员）。</summary>
    private readonly List<SimulatedAxis> _axes = new();

    /// <summary>唯一的插补组（两轴共享一条 FIFO 和一条规划时间轴）。</summary>
    private readonly MotionGroup _group = new();

    /// <summary>仿真时钟。用它而不是 DateTime，是为了规避系统时间被调整。</summary>
    private readonly Stopwatch _clock = new();

    /// <summary>实时引擎线程。</summary>
    private Thread? _engine;

    /// <summary>引擎运行标志。volatile：一个线程改、另一个线程读，不能被优化进寄存器。</summary>
    private volatile bool _running;

    /// <summary>仿真已推进的时间（ms）。用它和真实时间对比，就能看出补偿是否生效。</summary>
    private double _simulatedMs;

    /// <summary>控制周期（ms）。改这个常量可以模拟高速卡（0.25 ms）和慢速卡（4 ms）。</summary>
    public double CommandPeriodMs => TickMs;

    /// <summary>这张卡的身份：内置仿真。</summary>
    public CardKind Kind => CardKind.Simulated;

    /// <summary>仿真卡不是影子层（它本身就是被仿真的对象），所以恒为 false。</summary>
    public bool IsShadow => false;

    /// <summary>界面显示名。</summary>
    public string DisplayName => "仿真卡（内置）· 1 ms 周期 · 一阶滞后伺服";

    /// <summary>实时引擎（1 ms 周期线程）是否在跑。相当于"卡已打开且周期任务已启动"。</summary>
    public bool IsEngineRunning => _running;

    /// <summary>卡上的所有轴。本 demo 固定两轴。</summary>
    public IReadOnlyList<IAxis> Axes => _axes;

    /// <summary>圆弧离散的弦高误差（mm）。越小段越多、越接近真圆，但指令流也越长。</summary>
    public double ChordTolerance { get; set; } = 0.02;

    /// <summary>实际观察到的引擎循环间隔（ms），用于展示"上位机不是实时系统"。</summary>
    public double ObservedLoopIntervalMs { get; private set; }

    /// <summary>已推进的仿真时间（ms），用于校核仿真是否跟得上真实时间。</summary>
    public double SimulatedMs => _simulatedMs;

    /// <summary>已推进的控制周期数。</summary>
    public long StepCount { get; private set; }

    /// <summary>
    /// 构造一张仿真卡：建两条轴（X/Y），挂到同一个插补组上。
    /// 此时引擎还没启动，位置都在 0，伺服未使能。
    /// </summary>
    public SimulatedCard()
    {
        var units = MotionUnits.FromMechanics(encoderBits: 17, pitchMm: 10);
        for (int i = 0; i < 2; i++)
        {
            var axis = new SimulatedAxis(i, i == 0 ? "X" : "Y", units, _group,
                                         softLimitMin: -200, softLimitMax: 200);
            _axes.Add(axis);
            _group.Attach(axis);
        }
    }

    /// <summary>插补组。所有运动指令都进这个组，组内轴共享一个 FIFO 和一条规划时间轴。</summary>
    public MotionGroup Group => _group;

    /// <summary>按轴号取轴。不存在时抛 MotionException（code 3002）。</summary>
    public IAxis GetAxis(int axisId)
    {
        var axis = _axes.FirstOrDefault(a => a.AxisId == axisId)
                   ?? throw new MotionException($"轴 {axisId} 不存在", 3002);
        return axis;
    }

    /// <summary>设置 FIFO 容量。演示"缓冲深度决定运动是否连续"的关键开关。</summary>
    public void SetFifoCapacity(int capacity)
    {
        _group.Clear();
        _group.Capacity = Math.Max(1, capacity);
    }

    /// <summary>清所有轴的报警标志。注意它只清标志，不会自动重新使能 —— 使能要单独调。</summary>
    public void ResetAlarms() => _group.ResetAlarms();

    /// <summary>
    /// 停掉"整组"。仿真卡里所有轴共享一个组，所以 StopAll 就等于组级急停。
    /// 真机上这一步通常是"逐个轴调 dmc_stop"或"cg_stop 停坐标系"，语义一样。
    /// </summary>
    public void StopAll(bool emergency) => _group.Stop(emergency);

    // ---------------------------------------------------------------- 引擎

    /// <summary>
    /// 启动 1 ms 实时引擎线程。重复调用是安全的（已在跑就直接返回）。
    /// 引擎内部用 Stopwatch 补偿 Sleep 抖动，所以仿真出来的物理时间仍然准确。
    /// </summary>
    public void StartEngine()
    {
        if (_running) return;
        _running = true;
        _clock.Restart();
        _simulatedMs = 0;

        _engine = new Thread(EngineLoop)
        {
            IsBackground = true,
            Name = "SimulatedCard.Engine",
            Priority = ThreadPriority.AboveNormal
        };
        _engine.Start();
    }

    /// <summary>停止引擎线程，最多等 500 ms 让它自然退出（不强杀，避免锁状态不干净）。</summary>
    public void StopEngine()
    {
        _running = false;
        _engine?.Join(500);
        _engine = null;
    }

    /// <summary>
    /// 实时引擎主循环，跑在独立线程上。逻辑只有三步：
    /// ① 算"真实时间已经过去多少、仿真才推进了多少"（due）；
    /// ② 不够一拍就 Sleep 等，够了就按整数拍推进（一次可能补很多拍）；
    /// ③ 把这几拍交给插补组，由它更新指令位置，再让伺服追上去。
    ///
    /// 为什么用"时间差"而不是"每 1 ms 推进一次"？因为 Windows 上 Thread.Sleep(1)
    /// 实际会睡 1~16 ms。按实际流逝时间补拍数，仿真出来的物理时间才和真实时间一致。
    /// </summary>
    private void EngineLoop()
    {
        double lastLoopMs = 0;

        while (_running)
        {
            double nowMs = _clock.Elapsed.TotalMilliseconds;
            ObservedLoopIntervalMs = nowMs - lastLoopMs;
            lastLoopMs = nowMs;

            double due = nowMs - _simulatedMs;
            if (due < TickMs)
            {
                // 这里就是"上位机不是实时系统"的证据：实际睡眠远大于 1 ms
                Thread.Sleep(1);
                continue;
            }

            int steps = (int)(due / TickMs);

            // 防雪崩：如果线程被抢占太久，最多补 50 拍，超出的时间直接丢弃
            // （真实卡这里会报"控制周期超时"，因为下一拍的插补点已经算错了）
            if (steps > 50)
            {
                steps = 50;
                _simulatedMs = nowMs - steps * TickMs;
            }

            for (int i = 0; i < steps; i++)
                _group.Step(TickMs / 1000.0);

            _simulatedMs += steps * TickMs;
            StepCount += steps;
        }
    }

    // ---------------------------------------------------------------- 插补指令

    /// <summary>
    /// 物理轴号 → 数组下标。两者不是一回事：
    /// 轴号是卡上的物理编号（可能 0/1/2，中间可以缺），下标是插补组数组里的位置（必然连续）。
    /// 真实 SDK 里这两种编号混用是常见 bug 来源。
    /// </summary>
    private int IndexOf(int axisId)
    {
        int idx = _axes.FindIndex(a => a.AxisId == axisId);
        if (idx < 0) throw new MotionException($"轴 {axisId} 不在插补组内", 3002);
        return idx;
    }

    /// <summary>
    /// 取所有轴的"当前指令位置"快照。
    /// 注意它读的是执行侧位置（轴真的走到哪了），只适合做显示、回零校验；
    /// 建新指令段的起点必须用 <see cref="MotionGroup.GetPlanningStart"/> 的规划末端，否则会拉飞段长。
    /// </summary>
    private double[] CurrentPositions()
    {
        var p = new double[_axes.Count];
        for (int i = 0; i < _axes.Count; i++) p[i] = _axes[i].CmdPos;
        return p;
    }

    /// <summary>
    /// 直线插补：把"从规划末端走到 (x, y)"这一条段塞进 FIFO，阻塞等空位。
    /// 返回 false = 等待中被取消，该段未投递。
    /// </summary>
    public bool Line2D(int[] axes, double x, double y, double vel, double acc, double dec,
                       CancellationToken ct = default)
    {
        if (axes.Length < 2) throw new ArgumentException("Line2D 需要两个轴", nameof(axes));
        if (ct.IsCancellationRequested) return false;

        int ix = IndexOf(axes[0]);
        int iy = IndexOf(axes[1]);

        // 起点用"规划位置"（队列最后一段的终点），不是轴当前指令位置。
        // 连续下发时 FIFO 里可能压着几十段没执行，用当前位置会把段长拉飞。
        var start = _group.GetPlanningStart();
        var end = (double[])start.Clone();
        end[ix] = x;
        end[iy] = y;

        return _group.EnqueueBlocking(new Segment(start, end, vel, acc, dec, "line"), ct);
    }

    /// <summary>
    /// 圆弧插补：按弦高误差把圆弧离散成若干小线段，一次性全部投递。
    /// 弦高 h 对应圆心角 dθ = 2·acos(1 − h/r)，段数 n = ⌈|扫角| / dθ⌉。
    /// 缓冲不够容纳 n 段时抛 MotionException（code 1002）—— 真实卡也一样，要么加大缓冲要么先分段。
    /// </summary>
    public void Arc2D(int[] axes, double cx, double cy, double ex, double ey,
                      ArcDirection dir, double vel, double acc, double dec)
    {
        if (axes.Length < 2) throw new ArgumentException("Arc2D 需要两个轴", nameof(axes));

        int ix = IndexOf(axes[0]);
        int iy = IndexOf(axes[1]);

        var arcStart = _group.GetPlanningStart();
        double sx = arcStart[ix];
        double sy = arcStart[iy];

        double r = Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
        if (r <= 1e-9) throw new MotionException("圆弧：起点与圆心重合", 4001);

        double a0 = Math.Atan2(sy - cy, sx - cx);
        double a1 = Math.Atan2(ey - cy, ex - cx);

        double sweep = a1 - a0;
        if (dir == ArcDirection.Ccw)
        {
            while (sweep <= 0) sweep += 2 * Math.PI;
        }
        else
        {
            while (sweep >= 0) sweep -= 2 * Math.PI;
        }

        // 弦高误差 → 每段最大圆心角：dθ = 2·acos(1 − tol/r)
        double tol = Math.Clamp(ChordTolerance, 1e-4, r * 0.5);
        double dTheta = 2 * Math.Acos(Math.Clamp(1 - tol / r, -1, 1));
        int n = Math.Max(4, (int)Math.Ceiling(Math.Abs(sweep) / dTheta));

        for (int i = 1; i <= n; i++)
        {
            double th = a0 + sweep * i / n;
            var start = _group.GetPlanningStart();
            var end = (double[])start.Clone();
            end[ix] = cx + r * Math.Cos(th);
            end[iy] = cy + r * Math.Sin(th);

            if (!_group.TryEnqueue(new Segment(start, end, vel, acc, dec, $"arc{i}")))
                throw new MotionException($"圆弧离散共 {n} 段，缓冲区容量不足（{_group.Capacity}）", 1002);
        }
    }

    /// <summary>组缓冲还能再塞几段。返回 0 表示卡忙。</summary>
    public int GroupFifoFree(int[] axes) => _group.FifoFree;

    /// <summary>组缓冲里待执行的段数（不含正在执行的那段）。</summary>
    public int GroupFifoCount(int[] axes) => _group.FifoCount;

    /// <summary>清空组缓冲并复位当前段。不下使能，也不改位置。</summary>
    public void ClearGroupFifo(int[] axes) => _group.Clear();

    /// <summary>释放资源：这里等价于停止引擎线程。</summary>
    public void Dispose() => StopEngine();
}
