using System.Diagnostics;
using MotionControlDemo.Abstractions;
using MotionControlDemo.Vendor;
using MotionControlDemo.Vendor.Leadshine;

namespace MotionControlDemo.Cards;

/// <summary>
/// 雷赛 DMC 系列适配器：把"业务语义（mm / mm·s⁻¹ / mm·s⁻²）"翻译成"雷赛 API（unit / unit·s⁻¹ / 加减速时间）"。
///
/// 这一层是整条链路里**唯一**允许出现厂商函数名的地方。
/// 它只依赖 <see cref="ILeadshineApi"/> 这个影子接口：
///   · 接 <see cref="LeadshineShadowApi"/> → 无硬件跑通，把调用序列打进日志（本 Demo 默认走这条）
///   · 接一个 DllImport 实现 → 同一份代码直接驱动真卡，一个字都不用改
///
/// 三个"翻译"必须在这里做，越往上走越错：
///   ① <b>加速度 → 加减速时间</b>：雷赛给的是 tAcc（秒），业务层给的是 a（mm/s²），tAcc = v / a。
///   ② <b>点位/插补的起点</b>：卡内缓冲的卡不需要上位机记"规划末端"（卡自己算），
///      但**圆弧离散**需要起点，所以适配器必须缓存 <see cref="_planEnd"/>。
///      这就是 README §4 坑一 在适配器层的对应物。
///   ③ <b>状态缓存</b>：DLL 调用不能放在属性 getter 里（一次几微秒到几毫秒，还不可重入），
///      所以有一个 5 ms 的轮询线程把位置/状态抄进缓存，属性只读缓存。
///
/// 还有一个"翻译不了"的地方要老实承认：<see cref="SetFifoCapacity"/> 在真卡上无效 ——
/// 雷赛的连续插补缓冲深度由型号固定，改不了。适配器只能记日志。
/// </summary>
public sealed class LeadshineDmcCard : IMotionCard
{
    /// <summary>卡号。一张卡时固定 0；多卡时由工厂按 PCIe 槽位分配。</summary>
    internal const ushort CardNo = 0;

    /// <summary>坐标系号。DMC3000 支持两个坐标系，本项目只用 0 号（= 一个插补组）。</summary>
    internal const ushort Crd = 0;

    /// <summary>厂商 API（影子或真机）。适配器只认这个接口。</summary>
    private readonly ILeadshineApi _api;

    /// <summary>卡上的轴。本适配器固定两轴，与仿真卡保持一致。</summary>
    private readonly LeadshineDmcAxis[] _axes;

    /// <summary>脉冲当量。只在 <see cref="StartEngine"/> 里通过 dmc_set_equiv 一次性告诉卡。</summary>
    private readonly MotionUnits _units;

    /// <summary>参与插补的轴号数组（X=0, Y=1），复用给组级操作。</summary>
    private readonly int[] _xy = { 0, 1 };

    /// <summary>状态轮询线程与开关。5 ms 一次，纯粹为了"上层的属性读的是快照"。</summary>
    private Thread? _poller;
    private volatile bool _polling;

    /// <summary>引擎（= 卡已打开）是否在跑。</summary>
    private volatile bool _running;

    /// <summary>
    /// 已下发指令的<b>规划末端</b>（mm）。只有圆弧离散真正需要它 ——
    /// 直线插补的起点由卡内缓冲自己推算，所以这里不参与 Line2D。
    /// </summary>
    private readonly double[] _planEnd = { 0, 0 };

    /// <summary>圆弧离散的弦高误差（mm）。语义与仿真卡一致，便于对照。</summary>
    public double ChordTolerance { get; set; } = 0.02;

    /// <summary>建一个雷赛适配器。<paramref name="api"/> 可以是影子实现，也可以是真机 DllImport 实现。</summary>
    public LeadshineDmcCard(ILeadshineApi api)
    {
        _api = api;
        _units = MotionUnits.FromMechanics(encoderBits: 17, pitchMm: 10);

        _axes = new[]
        {
            new LeadshineDmcAxis(this, api, 0, "X", _units, -200, 200),
            new LeadshineDmcAxis(this, api, 1, "Y", _units, -200, 200)
        };
    }

    // ================================================================
    // 身份
    // ================================================================

    /// <summary>这张卡是雷赛 DMC。</summary>
    public CardKind Kind => CardKind.LeadshineDmc;

    /// <summary>当前接的是影子层还是真卡。</summary>
    public bool IsShadow => _api is LeadshineShadowApi;

    /// <summary>界面显示名。把"unit = mm"写出来，是因为真项目里单位混用是第一大坑。</summary>
    public string DisplayName => IsShadow
        ? "雷赛 DMC（影子层）· dmc_ 系列 · unit = mm"
        : "雷赛 DMC（真机）· dmc_ 系列 · unit = mm";

    /// <summary>控制周期。雷赛卡的插补周期由卡内部决定，这里只是给界面看的标称值。</summary>
    public double CommandPeriodMs => 1.0;

    /// <summary>卡是否已初始化（dmc_board_init 已成功）。</summary>
    public bool IsEngineRunning => _running;

    /// <summary>所有轴。</summary>
    public IReadOnlyList<IAxis> Axes => _axes;

    /// <summary>按轴号取轴，越界抛异常而不是返回 null。</summary>
    public IAxis GetAxis(int axisId)
        => _axes.FirstOrDefault(a => a.AxisId == axisId)
           ?? throw new MotionException($"轴 {axisId} 不存在", 3002);

    // ================================================================
    // 开卡 / 关卡的"引擎"语义
    // ================================================================

    /// <summary>
    /// 对应仿真卡的"启动引擎"，在真卡上是三件事：
    /// dmc_board_init（打开卡）→ dmc_set_equiv（把脉冲当量告诉卡）→ 起一个上位机状态轮询线程。
    ///
    /// 注意最后一件：<b>真实卡没有"引擎线程"给你启动</b>，插补是卡内 CPU 跑的。
    /// 这里起的线程只是读状态的，别把它当成"运动引擎" —— 这是从仿真切真卡时最容易误解的一处。
    /// </summary>
    public void StartEngine()
    {
        if (_running) return;

        LeadshineCheck.Ok(_api.BoardInit(), "dmc_board_init");

        for (int i = 0; i < _axes.Length; i++)
            LeadshineCheck.Ok(_api.SetEquiv(CardNo, (ushort)i, _units.PulsesPerMm), $"dmc_set_equiv(轴{i})");

        // 初始规划末端 = 当前位置（上电时卡内缓冲为空）
        for (int i = 0; i < _axes.Length; i++)
            _planEnd[i] = 0;

        _running = true;
        _polling = true;
        _poller = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "Leadshine.StatusPoller",
            Priority = ThreadPriority.BelowNormal
        };
        _poller.Start();
    }

    /// <summary>停轮询线程 + dmc_board_close。顺序不能反：先停读的，再关卡。</summary>
    public void StopEngine()
    {
        _polling = false;
        _poller?.Join(500);
        _poller = null;

        if (_running)
        {
            _running = false;
            try { LeadshineCheck.Ok(_api.BoardClose(), "dmc_board_close"); }
            catch (MotionException) { /* 关卡失败不影响退出 */ }
        }
    }

    /// <summary>
    /// 状态轮询：5 ms 一次，把"指令位置 / 编码器位置 / 规划结束"抄进缓存。
    ///
    /// 为什么要轮询？因为 IAxis 的属性会被界面每 20 ms 读一遍、被运动线程每 1 ms 读一遍，
    /// 如果在 getter 里直接调 DLL，就是每秒上万次 DLL 调用 —— 多数厂商 DLL 不是线程安全的，
    /// 并发调轻则返回"设备忙"，重则直接崩。这是文档 §10.4 那条"一张卡所有 API 必须串行"的落地。
    /// </summary>
    private void PollLoop()
    {
        var sw = Stopwatch.StartNew();
        double lastT = 0;

        while (_polling)
        {
            Thread.Sleep(5);

            double now = sw.Elapsed.TotalSeconds;
            double dt = now - lastT;
            lastT = now;

            for (int i = 0; i < _axes.Length; i++)
            {
                if (_api.GetPositionUnit(CardNo, (ushort)i, out double cmd) == 0)
                    _axes[i].UpdateCommandPos(cmd);

                if (_api.GetEncoderPositionUnit(CardNo, (ushort)i, out double act) == 0)
                    _axes[i].UpdateActualPos(act);

                _axes[i].UpdatePlanDone(_api.CheckDone(CardNo, (ushort)i) == 1);
                _axes[i].UpdateVelocityFromDelta(dt);
            }
        }
    }

    // ================================================================
    // 插补指令
    // ================================================================

    /// <summary>
    /// 二维直线插补：等卡内缓冲有空位 → 设矢量速度曲线 → dmc_line_unit。
    ///
    /// 起点不用给：卡按缓冲区末尾的规划位置自己接（这就是"卡内缓冲"的价值）。
    /// 但速度曲线每段都要重设 —— 因为业务层是"每段带宽参数"的语义，
    /// 而雷赛的 profile 是"卡上的当前值"，不设就会沿用上一段的。
    /// </summary>
    public bool Line2D(int[] axes, double x, double y, double vel, double acc, double dec,
                       CancellationToken ct = default)
    {
        if (axes.Length < 2) throw new ArgumentException("Line2D 需要两个轴", nameof(axes));

        // ① 等空位。"忙"在真机上是常态，不是故障 —— 所以这里等待，不抛异常。
        while (!ct.IsCancellationRequested && GroupFifoFree(axes) <= 0)
            Thread.Sleep(1);
        if (ct.IsCancellationRequested) return false;

        // ② 加速度 → 加减速时间。这一步是雷赛与仿真/固高的核心差异。
        ApplyVectorProfile(vel, acc, dec);

        // ③ 下发绝对终点（unit = mm）
        var dist = new[] { x, y };
        var ax = new[] { (ushort)axes[0], (ushort)axes[1] };
        LeadshineCheck.Ok(_api.LineUnit(CardNo, Crd, (ushort)axes.Length, ax, dist, 1), "dmc_line_unit");

        _planEnd[IndexInCard(axes[0])] = x;
        _planEnd[IndexInCard(axes[1])] = y;
        return true;
    }

    /// <summary>
    /// 二维圆弧插补：按弦高误差离散成小线段，逐段进卡内缓冲。
    ///
    /// 真卡有硬件圆弧（dmc_arc_move_unit），这里刻意<b>不用</b>，理由是：
    /// 仿真卡也是按弦高离散的，走同一条路才能让"圆弧→小线段→缓冲深度"这条因果链保持一致。
    /// 想学硬件圆弧的话，在适配器里加一个 if 分支切成 dmc_arc_move_unit 即可，业务层无感。
    /// </summary>
    public void Arc2D(int[] axes, double cx, double cy, double ex, double ey,
                      ArcDirection dir, double vel, double acc, double dec)
    {
        int ix = IndexInCard(axes[0]);
        int iy = IndexInCard(axes[1]);

        // 圆弧离散必须知道起点 —— 卡不会告诉你"缓冲区末尾在哪"，只能自己缓存
        double sx = _planEnd[ix], sy = _planEnd[iy];

        double r = Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
        if (r <= 1e-9) throw new MotionException("圆弧：起点与圆心重合", 4001);

        double a0 = Math.Atan2(sy - cy, sx - cx);
        double a1 = Math.Atan2(ey - cy, ex - cx);

        double sweep = a1 - a0;
        if (dir == ArcDirection.Ccw) { while (sweep <= 0) sweep += 2 * Math.PI; }
        else { while (sweep >= 0) sweep -= 2 * Math.PI; }

        double tol = Math.Clamp(ChordTolerance, 1e-4, r * 0.5);
        double dTheta = 2 * Math.Acos(Math.Clamp(1 - tol / r, -1, 1));
        int n = Math.Max(4, (int)Math.Ceiling(Math.Abs(sweep) / dTheta));

        ApplyVectorProfile(vel, acc, dec);

        for (int i = 1; i <= n; i++)
        {
            double th = a0 + sweep * i / n;
            double x = cx + r * Math.Cos(th);
            double y = cy + r * Math.Sin(th);

            // 卡内缓冲满了就等 —— 真实卡这里会返回"忙"，上位机必须退避重试
            while (GroupFifoFree(axes) <= 0) Thread.Sleep(1);

            LeadshineCheck.Ok(_api.LineUnit(CardNo, Crd, 2,
                new[] { (ushort)axes[0], (ushort)axes[1] }, new[] { x, y }, 1), "dmc_line_unit(圆弧段)");
        }

        _planEnd[ix] = ex;
        _planEnd[iy] = ey;
    }

    /// <summary>组缓冲还能再塞几段。0 = 卡忙。</summary>
    public int GroupFifoFree(int[] axes) => _api.GetLineSpace(CardNo, Crd);

    /// <summary>组缓冲里还有几段没执行完。</summary>
    public int GroupFifoCount(int[] axes) => _api.GetLineCount(CardNo, Crd);

    /// <summary>清空卡内插补列表（对应 dmc_conti_close_list）。急停后必须调。</summary>
    public void ClearGroupFifo(int[] axes)
    {
        LeadshineCheck.Ok(_api.ContiCloseList(CardNo, Crd), "dmc_conti_close_list");
        for (int i = 0; i < _axes.Length; i++) _planEnd[i] = _axes[i].CommandPos;
    }

    /// <summary>
    /// 设置缓冲深度。**真卡上无效**：雷赛连续插补缓冲深度由型号固定。
    /// 影子层才可以真的调（它是软件队列），所以这里用 is 判断 —— 这条判断本身就是知识点。
    /// </summary>
    public void SetFifoCapacity(int capacity)
    {
        if (_api is LeadshineShadowApi shadow)
        {
            shadow.SetBackendFifoCapacity(capacity);
            VendorApiLog.Command($"‹影子层› 卡内缓冲深度设为 {capacity} 段");
        }
        else
        {
            VendorApiLog.Command($"‹忽略› 该型号缓冲深度固定，不能设为 {capacity} 段");
        }
    }

    /// <summary>停所有轴。真实卡上就是逐个 dmc_stop。</summary>
    public void StopAll(bool emergency)
    {
        foreach (var a in _axes) a.Stop(emergency);
    }

    /// <summary>清报警。</summary>
    public void ResetAlarms()
    {
        for (int i = 0; i < _axes.Length; i++)
        {
            _api.ClrAlarm(CardNo, (ushort)i);
            _axes[i].ClearAlarm();
        }
    }

    /// <summary>释放 = 停轮询 + 关卡。</summary>
    public void Dispose() => StopEngine();

    // ================================================================
    // 内部工具
    // ================================================================

    /// <summary>把业务加速度换成雷赛的"加减速时间"并下发矢量速度曲线。</summary>
    private void ApplyVectorProfile(double vel, double acc, double dec)
    {
        double tAcc = acc > 1e-6 ? vel / acc : 0.001;   // tAcc = Δv / a
        double tDec = dec > 1e-6 ? vel / dec : 0.001;
        LeadshineCheck.Ok(
            _api.SetVectorProfileUnit(CardNo, Crd, 0, vel, Math.Max(0.001, tAcc), Math.Max(0.001, tDec), 0),
            "dmc_set_vector_profile_unit");
    }

    /// <summary>物理轴号 → 本卡轴数组下标。两者在真机上经常不一致（轴号可以缺号），混用是 bug 温床。</summary>
    private int IndexInCard(int axisId)
    {
        int idx = Array.FindIndex(_axes, a => a.AxisId == axisId);
        if (idx < 0) throw new MotionException($"轴 {axisId} 不在本卡内", 3002);
        return idx;
    }

    /// <summary>
    /// 由轴调用：记下"已下发的规划末端"。
    /// 只有圆弧离散需要它（直线插补的起点由卡内缓冲自己接），但必须记 —— 否则圆弧会从原点起算。
    /// </summary>
    internal void NotePlanEnd(int axisId, double pos) => _planEnd[IndexInCard(axisId)] = pos;
}