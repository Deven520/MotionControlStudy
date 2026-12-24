using MotionControlDemo.Abstractions;
using MotionControlDemo.Vendor;
using MotionControlDemo.Vendor.Zmotion;

namespace MotionControlDemo.Cards;

/// <summary>
/// 正运动 ZMC 系列适配器。它和雷赛/固高最大的不同，是"世界观"层面的：
///
/// 1. <b>没有坐标系（crd）</b>。雷赛 dmc_line_unit(crd, …)、固高 GT_LnXY(crd, …) 都要先建坐标系；
///    正运动是"给一组轴号 + 一组目标"（MOVEABS），轴号是全局的。
///    所以 IMotionCard 里那些 <c>int[] axes</c> 参数对它最自然，对另外两家反而要映射。
///
/// 2. <b>单位换算在控制器里</b>。开卡时 ZAux_Direct_SetUnits 告诉它"1 unit = 多少脉冲"，
///    之后 DPOS / SPEED / ACCEL 全是 unit。这个适配器里<b>一个乘法都没有</b> ——
///    和 <see cref="GoogolGtsCard"/> 满篇的 ×脉冲当量 ÷1e6 形成鲜明对比。
///
/// 3. <b>速度参数是"轴上的状态"，不是"每段的参数"</b>。ZMC 的插补速度取 BASE 之后第一个轴的 SPEED，
///    所以每下发一段之前都要重设 SPEED/ACCEL/DECEL ——
///    这一条和雷赛"每段调 dmc_set_vector_profile_unit"是同一个意思，只是接口长相不同。
///
/// 4. <b>停止靠 imode</b>：ZAux_Direct_Single_Cancel(axis, imode)，0 减速停 / 1 立即停 /
///    2 减速停并清缓冲 / 3 立即停并清缓冲。一个函数四种语义，写错一个数字就是"停不下来"或"停太猛"。
///
/// 这个类只依赖 <see cref="IZmotionApi"/>：影子层（<see cref="ZmotionShadowApi"/>）让它在无硬件时也能跑，
/// 接真机只换工厂里那一行。
/// </summary>
public sealed class ZmotionCard : IMotionCard
{
    /// <summary>默认控制器 IP。正运动出厂默认就是 192.168.0.11，网线直连、PC 改同网段即可。</summary>
    internal const string DefaultIp = "192.168.0.11";

    /// <summary>参与插补的两个轴号（全局轴号，X=0, Y=1）。</summary>
    private readonly int[] _xy = { 0, 1 };

    /// <summary>厂商 API（影子或真机）。</summary>
    private readonly IZmotionApi _api;

    /// <summary>卡上的轴。</summary>
    private readonly ZmotionAxis[] _axes;

    /// <summary>脉冲当量。只用于 ZAux_Direct_SetUnits —— 之后就交给控制器换算了。</summary>
    private readonly MotionUnits _units;

    /// <summary>控制器句柄（ZAux_OpenEth 分配）。所有 API 的第一个参数。</summary>
    private IntPtr _handle = IntPtr.Zero;

    /// <summary>状态轮询线程与开关（5 ms 一次）。</summary>
    private Thread? _poller;
    private volatile bool _polling;

    /// <summary>是否已连上控制器。</summary>
    private volatile bool _running;

    /// <summary>
    /// 连续插补缓冲总深度。ZMC 也只报"剩余"（REMAIN），
    /// 所以在缓冲空着时读一次存起来，之后"已用 = 总深度 − 剩余"。
    /// </summary>
    private int _bufferDepth = 64;

    /// <summary>已下发指令的规划末端（mm）。圆弧离散要用它当起点。</summary>
    private readonly double[] _planEnd = { 0, 0 };

    /// <summary>圆弧离散弦高（mm）。ZMC 的硬件圆弧是 MOVECIRC 类 BASIC 指令，本项目为与仿真一致选择离散。</summary>
    public double ChordTolerance { get; set; } = 0.02;

    /// <summary>建一个正运动适配器。</summary>
    public ZmotionCard(IZmotionApi api)
    {
        _api = api;
        _units = MotionUnits.FromMechanics(encoderBits: 17, pitchMm: 10);

        _axes = new[]
        {
            new ZmotionAxis(this, api, 0, "X", _units, -200, 200),
            new ZmotionAxis(this, api, 1, "Y", _units, -200, 200)
        };
    }

    // ================================================================
    // 身份
    // ================================================================

    /// <summary>这张卡是正运动 ZMC。</summary>
    public CardKind Kind => CardKind.Zmotion;

    /// <summary>当前接的是影子层还是真卡。</summary>
    public bool IsShadow => _api is ZmotionShadowApi;

    /// <summary>界面显示名。突出"以太网 + BASIC"两条特征。</summary>
    public string DisplayName => IsShadow
        ? "正运动 ZMC（影子层）· ZAux_ 系列 · 以太网 192.168.0.11 · unit = mm"
        : "正运动 ZMC（真机）· ZAux_ 系列 · 以太网 · unit = mm";

    /// <summary>控制周期。ZMC 的插补周期通常 1 ms（可配 0.25~4 ms）。</summary>
    public double CommandPeriodMs => 1.0;

    /// <summary>是否已连上控制器。</summary>
    public bool IsEngineRunning => _running;

    /// <summary>所有轴。</summary>
    public IReadOnlyList<IAxis> Axes => _axes;

    /// <summary>按轴号取轴。</summary>
    public IAxis GetAxis(int axisId)
        => _axes.FirstOrDefault(a => a.AxisId == axisId)
           ?? throw new MotionException($"轴 {axisId} 不存在", 3002);

    /// <summary>当前句柄，供调试查看（真机是个不透明指针）。</summary>
    internal IntPtr Handle => _handle;

    // ================================================================
    // 连接 / 断开
    // ================================================================

    /// <summary>
    /// 连接控制器：ZAux_OpenEth → 逐轴 SetUnits（把换算交给控制器）→ 软限位 → 读一次缓冲深度。
    ///
    /// 注意这三家开卡的顺序完全不同：
    ///   雷赛 BoardInit → 关卡；固高 Open → LoadConfig → SetCrdPrm；
    ///   正运动 OpenEth → 设 Units（没有配置文件，参数都在控制器里，也可以写 BASIC 存进控制器）。
    /// </summary>
    public void StartEngine()
    {
        if (_running) return;

        ZmotionCheck.Ok(_api.OpenEth(DefaultIp, out IntPtr h), "ZAux_OpenEth");
        _handle = h;

        for (int i = 0; i < _axes.Length; i++)
        {
            // 1 unit = 13107.2 pulse。设完之后 DPOS/SPEED/ACCEL 全是 mm —— 换算由控制器做。
            ZmotionCheck.Ok(_api.SetUnits(_handle, i, _units.PulsesPerMm), $"ZAux_Direct_SetUnits(轴{i})");

            // 软限位也用 unit 给（这里就是 mm）
            ZmotionCheck.Ok(_api.SetFsLimit(_handle, i, _axes[i].SoftLimitMax), $"ZAux_Direct_SetFsLimit(轴{i})");
            ZmotionCheck.Ok(_api.SetRsLimit(_handle, i, _axes[i].SoftLimitMin), $"ZAux_Direct_SetRsLimit(轴{i})");
        }

        // 缓冲空着时读一次剩余 = 总深度
        if (_api.GetRemainLineBuffer(_handle, 0, out int remain) == 0 && remain > 0) _bufferDepth = remain;

        for (int i = 0; i < _axes.Length; i++) _planEnd[i] = 0;

        _running = true;
        _polling = true;
        _poller = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "Zmotion.StatusPoller",
            Priority = ThreadPriority.BelowNormal
        };
        _poller.Start();
    }

    /// <summary>停轮询 → ZAux_Close。</summary>
    public void StopEngine()
    {
        _polling = false;
        _poller?.Join(500);
        _poller = null;

        if (_running)
        {
            _running = false;
            try { ZmotionCheck.Ok(_api.Close(_handle), "ZAux_Close"); }
            catch (MotionException) { /* 断开失败不影响退出 */ }
        }
    }

    /// <summary>
    /// 状态轮询（5 ms）。正运动的查询函数都是"一个参数一个函数"的风格（DPOS / MPOS / VP_SPEED / IDLE），
    /// 好消息是语义清楚、不用解位；坏消息是一个轴要读 4~5 次。
    /// </summary>
    private void PollLoop()
    {
        while (_polling)
        {
            Thread.Sleep(5);

            for (int i = 0; i < _axes.Length; i++)
            {
                if (_api.GetDpos(_handle, i, out double dpos) == 0) _axes[i].UpdateCommandPos(dpos);
                if (_api.GetMpos(_handle, i, out double mpos) == 0) _axes[i].UpdateActualPos(mpos);
                if (_api.GetVpSpeed(_handle, i, out double v) == 0) _axes[i].UpdateVelocity(v);
                if (_api.GetAxisStatus(_handle, i, out int sts) == 0) _axes[i].UpdateStatus(sts);
                if (_api.GetIfIdle(_handle, i, out int idle) == 0) _axes[i].UpdateIdle(idle != 0);
                if (_api.GetAxisEnable(_handle, i, out int en) == 0) _axes[i].UpdateEnable(en != 0);
            }
        }
    }

    // ================================================================
    // 插补
    // ================================================================

    /// <summary>
    /// 二维直线插补：等缓冲有空位 → 设 SPEED/ACCEL/DECEL → ZAux_Direct_MoveAbs。
    ///
    /// 为什么每段都要重设速度参数？因为 ZMC 的插补速度取的是 BASE 之后<b>第一个轴</b>的 SPEED，
    /// 是"轴上的当前状态"，不是"这一段的参数"。不重设就沿用上一段的 —— 和雷赛 profile 一个道理。
    /// </summary>
    public bool Line2D(int[] axes, double x, double y, double vel, double acc, double dec,
                       CancellationToken ct = default)
    {
        if (axes.Length < 2) throw new ArgumentException("Line2D 需要两个轴", nameof(axes));

        while (!ct.IsCancellationRequested && GroupFifoFree(axes) <= 0)
            Thread.Sleep(1);
        if (ct.IsCancellationRequested) return false;

        ApplyProfile(axes[0], vel, acc, dec);

        ZmotionCheck.Ok(_api.MoveAbs(_handle, 2, new[] { axes[0], axes[1] }, new[] { x, y }), "ZAux_Direct_MoveAbs");

        _planEnd[IndexInCard(axes[0])] = x;
        _planEnd[IndexInCard(axes[1])] = y;
        return true;
    }

    /// <summary>
    /// 二维圆弧插补：按弦高离散成小线段。
    ///
    /// ZMC 有硬件圆弧（BASIC 的 MOVECIRC / MOVE_CIRC），但本项目刻意离散，
    /// 因为它要和仿真卡、雷赛走同一条路 —— 这样"圆弧段数 → 缓冲深度 → 段间是否停顿"
    /// 这条因果链在三家卡上都成立，才便于对照。
    /// 想试硬件圆弧的话，在适配器里加一个 if 分支调用对应命令即可，业务层无感。
    /// </summary>
    public void Arc2D(int[] axes, double cx, double cy, double ex, double ey,
                      ArcDirection dir, double vel, double acc, double dec)
    {
        int ix = IndexInCard(axes[0]);
        int iy = IndexInCard(axes[1]);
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

        ApplyProfile(axes[0], vel, acc, dec);

        for (int i = 1; i <= n; i++)
        {
            double th = a0 + sweep * i / n;
            double x = cx + r * Math.Cos(th);
            double y = cy + r * Math.Sin(th);

            // 缓冲满就等。真机这里返回"忙"（负错误码），上位机必须退避重试。
            while (GroupFifoFree(axes) <= 0) Thread.Sleep(1);

            ZmotionCheck.Ok(_api.MoveAbs(_handle, 2, new[] { axes[0], axes[1] }, new[] { x, y }),
                            "ZAux_Direct_MoveAbs(圆弧段)");
        }

        _planEnd[ix] = ex;
        _planEnd[iy] = ey;
    }

    /// <summary>缓冲剩余段数。0 = 控制器忙。</summary>
    public int GroupFifoFree(int[] axes)
    {
        ZmotionCheck.Ok(_api.GetRemainLineBuffer(_handle, axes[0], out int remain), "ZAux_Direct_GetRemain_LineBuffer");
        return remain;
    }

    /// <summary>缓冲已用段数 = 总深度 − 剩余。</summary>
    public int GroupFifoCount(int[] axes) => Math.Max(0, _bufferDepth - GroupFifoFree(axes));

    /// <summary>
    /// 清缓冲：对每个轴发 CANCEL(2)（减速停并清缓冲）。
    /// 注意正运动没有"清坐标系缓冲"这种函数，因为压根没有坐标系 —— 清的是每个轴的缓冲。
    /// </summary>
    public void ClearGroupFifo(int[] axes)
    {
        foreach (var a in _axes)
            ZmotionCheck.Ok(_api.SingleCancel(_handle, a.AxisId, 2), $"ZAux_Direct_Single_Cancel(轴{a.AxisId},2)");

        for (int i = 0; i < _axes.Length; i++) _planEnd[i] = _axes[i].CommandPos;
    }

    /// <summary>缓冲深度：真卡由控制器固件决定，只有影子层能改。</summary>
    public void SetFifoCapacity(int capacity)
    {
        if (_api is ZmotionShadowApi shadow)
        {
            shadow.SetBackendFifoCapacity(capacity);
            _bufferDepth = capacity;
            VendorApiLog.Command($"‹影子层› 控制器缓冲深度设为 {capacity} 段");
        }
        else
        {
            VendorApiLog.Command($"‹忽略› 缓冲深度由控制器固件决定（当前 {_bufferDepth} 段），不能设为 {capacity} 段");
        }
    }

    /// <summary>
    /// 停所有轴。急停直接 Rapidstop（一次停全部、连插补一起停）；
    /// 否则逐轴 CANCEL(0) 减速停。这个区别在真机上是"会不会丢步/撞件"的区别。
    /// </summary>
    public void StopAll(bool emergency)
    {
        if (emergency)
        {
            ZmotionCheck.Ok(_api.Rapidstop(_handle), "ZAux_Direct_Rapidstop");
            return;
        }

        foreach (var a in _axes)
            _api.SingleCancel(_handle, a.AxisId, 0);
    }

    /// <summary>
    /// 清报警。ZMC 的报警位在驱动器/控制器侧，清除命令随固件不同（BASIC 里通常是 ALMCLR 类），
    /// 所以这里只在<b>上位机缓存</b>上清标志 + 记日志，不假装自己清了卡 —— 老实说不清楚比乱发命令安全。
    /// </summary>
    public void ResetAlarms()
    {
        VendorApiLog.Command("‹待实现› ZMC 清报警要在控制器里发 BASIC（ALMCLR 类，随固件而定），本项目只清上位机缓存");
        foreach (var a in _axes) a.ClearAlarm();
    }

    /// <summary>释放 = 停轮询 + 断开连接。</summary>
    public void Dispose() => StopEngine();

    // ================================================================
    // 内部工具
    // ================================================================

    /// <summary>把业务速度/加减速度写到某个轴上（插补的合成速度取 BASE 首轴的 SPEED）。</summary>
    private void ApplyProfile(int axis, double vel, double acc, double dec)
    {
        ZmotionCheck.Ok(_api.SetSpeed(_handle, axis, vel), $"ZAux_Direct_SetSpeed(轴{axis})");
        ZmotionCheck.Ok(_api.SetAccel(_handle, axis, acc), $"ZAux_Direct_SetAccel(轴{axis})");
        ZmotionCheck.Ok(_api.SetDecel(_handle, axis, dec), $"ZAux_Direct_SetDecel(轴{axis})");
    }

    /// <summary>物理轴号 → 本卡轴数组下标。</summary>
    private int IndexInCard(int axisId)
    {
        int idx = Array.FindIndex(_axes, a => a.AxisId == axisId);
        if (idx < 0) throw new MotionException($"轴 {axisId} 不在本卡内", 3002);
        return idx;
    }

    /// <summary>由轴调用：记下"已下发的规划末端"。圆弧离散要用它当起点。</summary>
    internal void NotePlanEnd(int axisId, double pos) => _planEnd[IndexInCard(axisId)] = pos;

    /// <summary>由轴调用：拿句柄（轴自己发指令也要句柄）。</summary>
    internal IntPtr RequireHandle()
        => _handle == IntPtr.Zero ? throw new MotionException("控制器未连接（先 StartEngine）", 2005) : _handle;
}