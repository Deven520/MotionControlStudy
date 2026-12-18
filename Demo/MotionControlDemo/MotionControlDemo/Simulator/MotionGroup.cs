using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Simulator;

/// <summary>
/// 插补组 —— 这个 demo 的心脏。
///
/// 它模拟真实控制卡的运行方式：
///   · 每 N ms 一个控制周期，每个周期推进一次规划
///   · 指令先进 FIFO（容量有限），周期任务从 FIFO 里取段执行
///   · 取段时根据"FIFO 里还有没有下一段"决定本段的出口速度
///       - 有 → 出口速度 = 下一段速度，段间不停
///       - 没有 → 出口速度 = 0，段末减速停止（这就是"缓冲区下溢 / 接刀痕"）
///   · 位置指令给伺服模型，产生实际位置与跟随误差
/// </summary>
public sealed class MotionGroup
{
    /// <summary>
    /// 全部状态的总锁。引擎线程每拍进来加锁，生产线程入队也加锁。
    /// 一把粗锁是刻意的：控制周期只有 1 ms，锁内代码就几百纳秒，争用比细粒度锁更划算，
    /// 而且不会出现"A 锁住位置、B 锁住队列"的死锁。
    /// </summary>
    private readonly object _sync = new();

    /// <summary>挂在组里的轴。顺序即 Interpolation 时的数组下标，索引 0/1 对应 X/Y。</summary>
    private readonly List<SimulatedAxis> _axes = new();

    /// <summary>指令缓冲本体。FIFO = 先进的段先执行，段之间靠出入口速度衔接。</summary>
    private readonly Queue<Segment> _fifo = new();

    /// <summary>缓冲区有空位时被 Set。生产者阻塞等它，而不是空转抢锁。</summary>
    private readonly ManualResetEventSlim _hasSpace = new(true);

    /// <summary>正在执行的那一段。null 表示当前没在跑（下一拍会去 FIFO 取）。</summary>
    private Segment? _current;

    /// <summary>当前段的梯形规划器。与 <see cref="_current"/> 同生同灭，取段时创建、段末时置空。</summary>
    private TProfile? _profile;

    /// <summary>当前段已经跑了多久（秒）。每拍加上 dt，用来向规划器要"这一拍该走到哪"。</summary>
    private double _elapsed;

    /// <summary>
    /// 上一段的出口速度（mm/s），即下一段的入口速度。
    /// 它是段间速度衔接的唯一纽带 —— 这个值传错，后面每一段都会从错的速度起步。
    /// </summary>
    private double _lastExitVel;

    /// <summary>
    /// 已排队指令的末端位置（规划位置）。为 null 表示队列已空、以当前位置为准。
    /// 连续下发时必须用它当起点 —— 见 GetPlanningStart 的说明。
    /// </summary>
    private double[]? _plannedEnd;

    // ================= 速度模式（JOG）的私有状态 =================
    // 速度模式与 FIFO 模式互斥：进入后不再消费指令队列，直到减速到 0 才退出。

    /// <summary>是否处于速度模式。true 时每个周期走 StepVelocity 而不是 StepFifo。</summary>
    private bool _velocityMode;

    /// <summary>速度模式是否正在减速退出。true 表示目标速度已被置 0，等它降到底就退出模式。</summary>
    private bool _velocityStopping;

    /// <summary>速度模式的目标速度绝对值（mm/s），方向由 <see cref="_velDir"/> 单独记。</summary>
    private double _velTarget;

    /// <summary>速度模式当前的实际速度绝对值（mm/s），按加减速逐步逼近目标。</summary>
    private double _velCurrent;

    /// <summary>速度模式的加速度（mm/s²）。</summary>
    private double _velAcc;

    /// <summary>速度模式的减速度（mm/s²）。</summary>
    private double _velDec;

    /// <summary>速度模式作用的轴在 <see cref="_axes"/> 里的下标。-1 表示没有轴在跑速度模式。</summary>
    private int _velAxis = -1;

    /// <summary>速度模式的方向：+1 正转，-1 反转。与前面对称，速度大小统一存绝对值。</summary>
    private double _velDir = 1;

    /// <summary>FIFO 容量。真实卡通常 8~1024 段。设成 1 就能复现"每段都停"。</summary>
    public int Capacity { get; set; } = 8;

    /// <summary>沿路径的当前速度（mm/s），用于显示。</summary>
    public double PathVelocity { get; private set; }

    /// <summary>最近一次规划的摘要，仅用于自检诊断。</summary>
    public string LastPlanInfo { get; private set; } = "-";

    /// <summary>最近一次规划的段耗时（ms），仅用于自检诊断。</summary>
    public double LastPlanTimeMs { get; private set; }

    /// <summary>FIFO 里待执行的段数（当前正在执行的那段不算）。界面上的"缓冲占用"就是它。</summary>
    public int FifoCount { get { lock (_sync) return _fifo.Count; } }

    /// <summary>FIFO 还能再塞几段。生产者靠它判断"还能不能继续下发"，为 0 表示卡忙。</summary>
    public int FifoFree { get { lock (_sync) return Math.Max(0, Capacity - _fifo.Count); } }

    /// <summary>规划结束：没有当前段、缓冲空、不在速度模式。</summary>
    public bool IsPlanDone
    {
        get { lock (_sync) return _current == null && _fifo.Count == 0 && !_velocityMode; }
    }

    /// <summary>只读的轴列表，供内部遍历（每拍推进所有轴的伺服）。</summary>
    internal IReadOnlyList<SimulatedAxis> Axes => _axes;

    /// <summary>把一个轴挂进本组。只在建卡时调用一次；挂进来就共享本组的 FIFO 和时间轴。</summary>
    internal void Attach(SimulatedAxis axis) => _axes.Add(axis);

    // ---------------------------------------------------------------- 入队

    /// <summary>
    /// 下一条指令该从哪里起步：已排队的最后一段终点（规划位置），
    /// 而不是轴"此刻"的指令位置。
    ///
    /// 为什么？连续下发时 FIFO 里可能还压着几十段没执行，轴一动不动。
    /// 若拿当前指令位置当起点，第二条段就会变成"从圆心起点到第 5 个圆周点"的长弦，
    /// 段长从 2.5 mm 涨到几十毫米，运动直接飞掉。
    /// 真实卡里这个概念叫"规划位置 / 指令位置"，两者必须分开。
    /// </summary>
    public double[] GetPlanningStart()
    {
        lock (_sync)
        {
            if (_plannedEnd != null) return (double[])_plannedEnd.Clone();

            var p = new double[_axes.Count];
            for (int i = 0; i < _axes.Count; i++) p[i] = _axes[i].CmdPos;
            return p;
        }
    }

    /// <summary>尝试入队，缓冲区满返回 false（真实卡此时返回"忙"）。</summary>
    public bool TryEnqueue(Segment seg)
    {
        lock (_sync)
        {
            if (_fifo.Count >= Capacity) return false;
            _fifo.Enqueue(seg);
            _plannedEnd = seg.End;
            return true;
        }
    }

    /// <summary>
    /// 阻塞入队：缓冲区满时在这里等，直到有空位或取消。
    /// 用事件等待而不是 while + Sleep 轮询 —— 轮询会持续抢锁，反过来把引擎线程饿死。
    /// 返回 false 表示已取消，该段没有入队。
    /// </summary>
    public bool EnqueueBlocking(Segment seg, CancellationToken ct = default)
    {
        while (true)
        {
            if (ct.IsCancellationRequested) return false;

            lock (_sync)
            {
                if (_fifo.Count < Capacity)
                {
                    _fifo.Enqueue(seg);
                    _plannedEnd = seg.End;
                    return true;
                }
                _hasSpace.Reset();
            }

            // 5 ms 只是个兜底超时：正常情况靠 NotifySpace 的 Set 唤醒，
            // 有超时是为了不漏掉"Reset 之后、Wait 之前"刚好被消费掉的窗口。
            // 这里刻意不传 ct —— 传了会在取消时抛 OperationCanceledException，
            // 而"用户点停止"是正常流程，不该走异常。
            _hasSpace.Wait(5);
        }
    }

    /// <summary>通知"有空位了"。调用方需持有锁。</summary>
    private void NotifySpace()
    {
        if (_fifo.Count < Capacity) _hasSpace.Set();
    }

    /// <summary>
    /// 投递一条单轴点位指令。起点同样取"规划末端"，这样连续调两次 PTP 会依次排队，
    /// 而不是第二个覆盖第一个。缓冲满时抛 MotionException（code 1001）。
    /// </summary>
    public void EnqueueSingleAxis(SimulatedAxis axis, double target, double vel, double acc, double dec)
    {
        int idx = _axes.IndexOf(axis);
        if (idx < 0) throw new MotionException("轴不属于该插补组", 3001);

        lock (_sync)
        {
            var start = GetPlanningStart();
            var end = (double[])start.Clone();
            end[idx] = target;

            if (_fifo.Count >= Capacity)
                throw new MotionException($"缓冲区已满（容量 {Capacity} 段）", 1001);

            var seg = new Segment(start, end, vel, acc, dec, $"ptp{idx}");
            _fifo.Enqueue(seg);
            _plannedEnd = seg.End;
        }
    }

    // ---------------------------------------------------------------- 周期推进

    /// <summary>推进一个控制周期。</summary>
    public void Step(double dt)
    {
        lock (_sync)
        {
            if (_velocityMode) StepVelocity(dt);
            else StepFifo(dt);

            foreach (var a in _axes) a.AdvanceServo(dt);
        }
    }

    /// <summary>
    /// 推进一步 FIFO 运动，是引擎每拍调用的核心。
    /// 流程：没当前段就去取一段 → 问规划器这一拍走了多远 → 按比例写指令位置 →
    /// 段跑完了就结算出口速度、去取下一段。
    ///
    /// 出口速度怎么定，决定了段间"停不停"：FIFO 里还有段就走高速衔接，
    /// 空了就必须在本段内减速到 0 —— 这正是真实卡缓冲下溢时的表现。
    /// </summary>
    private void StepFifo(double dt)
    {
        if (_current == null) EnsureCurrent();
        if (_current == null || _profile == null)
        {
            PathVelocity = 0;
            return;
        }

        _elapsed += dt;
        double len = _current.Length;
        double s = _profile.DistanceAt(_elapsed);

        if (s >= len - 1e-9)
        {
            ApplyPosition(_current, len, len);
            // 规划好的出口速度就是段末速度
            _lastExitVel = _profile.VExit;
            _current = null;
            _profile = null;
            _elapsed = 0;

            // 同一周期内立刻取下一段，不浪费一个周期
            EnsureCurrent();
            PathVelocity = _profile?.VEntry ?? 0;
            return;
        }

        ApplyPosition(_current, s, len);
        PathVelocity = _profile.VelocityAt(_elapsed);
    }

    /// <summary>
    /// 前瞻反向扫描：从队尾往前推每段允许的出口速度。
    ///
    /// 约束只有一个 —— 从本段出口速度，必须在下一段长度内减到下一段的出口速度：
    ///     v_i ≤ sqrt( v_{i+1}² + 2·Dec·L_{i+1} )
    /// 队尾那段的出口速度固定为 0：缓冲见底就可能没有下一段了，必须能停住。
    ///
    /// 这就是真实卡"前瞻（look-ahead）"的核心。少了这一步，
    /// 要么每段都按"减速到 0"跑（4 倍慢），要么到急弯处刹不住（撞机）。
    /// </summary>
    private double[] ScanExitLimits()
    {
        int n = _fifo.Count;
        var arr = _fifo.ToArray();
        var lim = new double[n];
        if (n == 0) return lim;

        lim[n - 1] = 0;   // 队末必须能停
        for (int i = n - 2; i >= 0; i--)
        {
            double byDecel = Math.Sqrt(lim[i + 1] * lim[i + 1] + 2 * arr[i + 1].Dec * arr[i + 1].Length);
            lim[i] = Math.Min(arr[i].VMax, byDecel);
        }
        return lim;
    }

    /// <summary>
    /// 从 FIFO 取一条段并做速度规划。
    /// 出口速度的取法决定了"段间是否停顿"——这是整个 demo 的关键。
    /// </summary>
    private void EnsureCurrent()
    {
        while (_current == null && _fifo.Count > 0)
        {
            var limits = ScanExitLimits();
            double vExit = limits.Length > 0 ? limits[0] : 0;

            var seg = _fifo.Dequeue();
            NotifySpace();
            if (seg.Length <= 1e-9) continue;

            var prof = new TProfile(seg.Length, seg.VMax, seg.Acc, seg.Dec, _lastExitVel, vExit);
            if (prof.TotalTime <= 1e-9) continue;

            _current = seg;
            _profile = prof;
            _elapsed = 0;
            PathVelocity = prof.VEntry;
            LastPlanInfo = $"L={seg.Length:F3} vmax={seg.VMax:F0} a={seg.Acc:F0} d={seg.Dec:F0} " +
                           $"vIn={prof.VEntry:F1} vOut={prof.VExit:F1} vp={prof.VPeak:F1}";
            LastPlanTimeMs = prof.TotalTime * 1000;
            return;
        }

        if (_current == null)
        {
            _lastExitVel = 0;
            // 队列真的空了，规划末端失效，下次以当前位置为起点
            if (_fifo.Count == 0) _plannedEnd = null;
        }
    }

    /// <summary>
    /// 把一个段内的弧长进度 <paramref name="s"/> 摊到各轴上，算出各自的指令位置。
    /// 插补的本质就是这个线性比例：段是直线，所以按 frac = s / len 直接线性插值即可。
    /// 圆弧能画出来，是因为它被离散成了上百条很短的直线段。
    /// </summary>
    private void ApplyPosition(Segment seg, double s, double len)
    {
        double frac = len <= 1e-9 ? 1 : Math.Clamp(s / len, 0, 1);
        for (int i = 0; i < _axes.Count; i++)
            _axes[i].CmdPos = seg.Start[i] + (seg.End[i] - seg.Start[i]) * frac;
    }

    // ---------------------------------------------------------------- 速度模式

    /// <summary>
    /// 启动速度模式（JOG）。与 FIFO 互斥：进入速度模式后不再消费指令队列，
    /// 直到 Stop 把它减速到 0 才退出该模式。
    /// </summary>
    public void StartVelocity(SimulatedAxis axis, double vel, double acc, double dec)
    {
        lock (_sync)
        {
            _velAxis = _axes.IndexOf(axis);
            _velDir = Math.Sign(vel);
            _velTarget = Math.Abs(vel);
            _velAcc = Math.Max(1e-3, acc);
            _velDec = Math.Max(1e-3, dec);
            _velCurrent = 0;
            _velocityStopping = false;
            _velocityMode = true;
        }
    }

    /// <summary>
    /// 推进一拍速度模式（JOG）。每拍按加减速把当前速度逼近目标速度，
    /// 再乘以 dt 累到指定轴上。这一段不消费 FIFO，所以和插补模式互斥。
    /// </summary>
    private void StepVelocity(double dt)
    {
        double target = _velocityStopping ? 0 : _velTarget;

        if (_velCurrent < target)
            _velCurrent = Math.Min(target, _velCurrent + _velAcc * dt);
        else
            _velCurrent = Math.Max(target, _velCurrent - _velDec * dt);

        if (_velAxis >= 0 && _velAxis < _axes.Count)
        {
            var a = _axes[_velAxis];
            a.CmdPos += _velDir * _velCurrent * dt;
            a.CmdPos = Math.Clamp(a.CmdPos, a.SoftLimitMin, a.SoftLimitMax);
        }

        PathVelocity = _velCurrent;

        if (_velocityStopping && _velCurrent <= 1e-9)
        {
            _velocityMode = false;
            _velocityStopping = false;
            _velAxis = -1;
        }
    }

    // ---------------------------------------------------------------- 停止 / 清除 / 复位

    /// <summary>停止。急停立即断速并清空缓冲；减速停则让当前段按规划走完。</summary>
    public void Stop(bool emergency)
    {
        lock (_sync)
        {
            if (emergency)
            {
                _fifo.Clear();
                _current = null;
                _profile = null;
                _elapsed = 0;
                _lastExitVel = 0;
                _velocityMode = false;
                _velCurrent = 0;
                PathVelocity = 0;
                _plannedEnd = null;
                _hasSpace.Set();
                return;
            }

            if (_velocityMode) _velocityStopping = true;
            else _fifo.Clear();   // 减速停：清掉未执行的段，当前段按已规划的减速走完
        }
    }

    /// <summary>
    /// 彻底清空：队列、当前段、规划末端、速度模式全部复位，并唤醒阻塞中的生产者。
    /// 注意它不会让轴停下来 —— 轴会停在最后一条指令位置。要停轴用 Stop(true)。
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _fifo.Clear();
            _current = null;
            _profile = null;
            _elapsed = 0;
            _lastExitVel = 0;
            _velocityMode = false;
            _velocityStopping = false;
            _velCurrent = 0;
            PathVelocity = 0;
            _plannedEnd = null;
            _hasSpace.Set();
        }
    }

    /// <summary>把某轴的当前指令位置和实际位置同时改写为给定值（回零 / 归位用）。</summary>
    public void SetPosition(SimulatedAxis axis, double posMm)
    {
        lock (_sync)
        {
            axis.CmdPos = posMm;
            axis.ActPos = posMm;
            axis.Servo.Reset(posMm);
            // 位置被直接改写，之前的规划末端不再有效
            if (_fifo.Count == 0 && _current == null) _plannedEnd = null;
        }
    }

    /// <summary>
    /// 清所有轴的报警标志。真实流程是"清报警 → 重新使能 → 回零"，
    /// 少任何一步都会在下一步抛异常，这是现场最常见的顺序错误。
    /// </summary>
    public void ResetAlarms()
    {
        lock (_sync)
        {
            foreach (var a in _axes) a.Alarm = false;
        }
    }
}
