using System.Diagnostics;
using MotionControlDemo.Abstractions;
using MotionControlDemo.Vendor;
using MotionControlDemo.Vendor.Googol;

namespace MotionControlDemo.Cards;

/// <summary>
/// 固高 GTS / GTN 系列适配器：把"mm / mm·s⁻¹ / mm·s⁻²"翻译成"脉冲 / 脉冲·ms⁻¹ / 脉冲·ms⁻²"。
///
/// 和 <see cref="LeadshineDmcCard"/> 对比着看，能看清"同一套业务语义，两家实现差在哪"：
///
/// | 差异 | 雷赛 DMC | 固高 GTS |
/// | --- | --- | --- |
/// | 单位 | 卡认 unit（mm），脉冲当量用 dmc_set_equiv 告诉卡 | 卡只认脉冲，换算全在上位机 |
/// | 启动方式 | dmc_pmove/dmc_line_unit 一调用就走 | 点位要 <b>GT_Update</b>；插补写缓冲区即走 |
/// | 加减速 | tAcc/tDec<b>时间</b>（秒） | acc/dec<b>加速度</b>（脉冲/ms²），插补只有一个 synAcc |
/// | 使能 | 写 IO（伺服 SON 信号） | <b>GT_AxisOn</b> 独立 API |
/// | 状态 | 一个 done 布尔 + 位置 | <b>32 位状态字</b>，按位解 |
/// | 速度/误差 | 只能自己差分/相减 | <b>直接给</b>（GT_GetVel / GT_GetAxisError） |
/// | 缓冲 | 连续插补缓冲，深度固定 | 只报剩余空间（GT_CrdSpace），已用要自己算 |
///
/// 这个类只依赖 <see cref="IGoogolApi"/>：
///   · 接 <see cref="GoogolShadowApi"/> → 无硬件跑通，把 GT_ 调用序列打进日志；
///   · 接一个 DllImport 实现 → 直接驱动真卡，本文件一行都不用改。
/// </summary>
public sealed class GoogolGtsCard : IMotionCard
{
    /// <summary>坐标系号。固高可以建多个坐标系，本项目只用 0 号（= 一个插补组）。</summary>
    internal const short CrdNo = 0;

    /// <summary>固高的配置文件。轴参数（限位电平、报警电平、编码器方向…）都在里面，不在程序里。</summary>
    private const string CfgFile = "GTS800.cfg";

    /// <summary>厂商 API（影子或真机）。适配器只认这个接口。</summary>
    private readonly IGoogolApi _api;

    /// <summary>卡上的轴。本项目固定两轴，与仿真卡保持一致。</summary>
    private readonly GoogolGtsAxis[] _axes;

    /// <summary>脉冲当量。固高没有"把当量告诉卡"的接口，所以它只活在上位机这一侧。</summary>
    private readonly MotionUnits _units;

    /// <summary>参与插补的轴号数组（X=0, Y=1）。</summary>
    private readonly int[] _xy = { 0, 1 };

    /// <summary>状态轮询线程与开关（5 ms 一次）。</summary>
    private Thread? _poller;
    private volatile bool _polling;

    /// <summary>卡是否已打开。</summary>
    private volatile bool _running;

    /// <summary>
    /// 插补缓存区<b>总深度</b>（段）。固高只提供"剩余空间"（GT_CrdSpace），
    /// 想知道"已用几段"只能拿总深度减 —— 所以这里在开卡时（缓冲空着）读一次存起来。
    /// 真机上这就是"型号决定的 32 或 1024 段"。
    /// </summary>
    private int _crdDepth = 64;

    /// <summary>已下发指令的规划末端（mm）。只给圆弧用（半径要用起点算）。</summary>
    private readonly double[] _planEnd = { 0, 0 };

    /// <summary>圆弧离散弦高（mm）。固高适配器走硬件圆弧，这个值只在影子层内部离散时生效。</summary>
    public double ChordTolerance { get; set; } = 0.02;

    /// <summary>建一个固高适配器。<paramref name="api"/> 可以是影子实现，也可以是真机 DllImport 实现。</summary>
    public GoogolGtsCard(IGoogolApi api)
    {
        _api = api;
        _units = MotionUnits.FromMechanics(encoderBits: 17, pitchMm: 10);

        // 影子层活在 mm 世界里，需要知道脉冲当量才能把脉冲还原成 mm。
        // 真机不需要这一步 —— 真机只认脉冲，根本不关心 1 mm 是多少脉冲。
        if (_api is GoogolShadowApi shadow) shadow.BindUnit(_units.PulsesPerMm);

        _axes = new[]
        {
            new GoogolGtsAxis(this, api, 0, "X", _units, -200, 200),
            new GoogolGtsAxis(this, api, 1, "Y", _units, -200, 200)
        };
    }

    // ================================================================
    // 身份
    // ================================================================

    /// <summary>这张卡是固高 GTS。</summary>
    public CardKind Kind => CardKind.GoogolGts;

    /// <summary>当前接的是影子层还是真卡。</summary>
    public bool IsShadow => _api is GoogolShadowApi;

    /// <summary>界面显示名。把"单位 = 脉冲"写出来，因为它和雷赛的 unit = mm 是两种世界观。</summary>
    public string DisplayName => IsShadow
        ? "固高 GTS（影子层）· GT_ 系列 · 单位 = 脉冲（必须 Update）"
        : "固高 GTS（真机）· GT_ 系列 · 单位 = 脉冲（必须 Update）";

    /// <summary>控制周期。GTS 系列常见 250 μs / 500 μs / 1 ms，这里取 1 ms。</summary>
    public double CommandPeriodMs => 1.0;

    /// <summary>卡是否已打开。</summary>
    public bool IsEngineRunning => _running;

    /// <summary>所有轴。</summary>
    public IReadOnlyList<IAxis> Axes => _axes;

    /// <summary>按轴号取轴，越界抛异常而不是返回 null。</summary>
    public IAxis GetAxis(int axisId)
        => _axes.FirstOrDefault(a => a.AxisId == axisId)
           ?? throw new MotionException($"轴 {axisId} 不存在", 3002);

    // ================================================================
    // 开卡 / 关卡
    // ================================================================

    /// <summary>
    /// 开卡四步，顺序不能改：
    /// ① GT_Open（打开卡）→ ② GT_LoadConfig（载入轴参数，少了它轴的行为全是默认值）
    /// → ③ 逐轴 GT_ClrSts + GT_SetSoftLimit → ④ GT_SetCrdPrm（建坐标系，否则插补指令直接报错）。
    ///
    /// 最后再起一个状态轮询线程 —— 注意<b>它不是运动引擎</b>，插补是卡内 CPU 跑的。
    /// </summary>
    public void StartEngine()
    {
        if (_running) return;

        GoogolCheck.Ok(_api.Open(), "GT_Open");
        GoogolCheck.Ok(_api.LoadConfig(CfgFile), "GT_LoadConfig");

        for (int i = 0; i < _axes.Length; i++)
        {
            GoogolCheck.Ok(_api.ClrSts((short)i, 1), $"GT_ClrSts(轴{i})");

            // 软限位：卡要脉冲，业务层给的是 mm，这里换算（固高没别的选择）
            GoogolCheck.Ok(_api.SetSoftLimit((short)i, ToPulse(_axes[i].SoftLimitMax), ToPulse(_axes[i].SoftLimitMin)),
                           $"GT_SetSoftLimit(轴{i})");
        }

        // 建立坐标系：把规划器 0/1 映射成 X/Y，并给出合成速度/加速度上限（脉冲/ms、脉冲/ms²）
        double synVelMax = ToPulsePerMs(200);      // 200 mm/s 的合成速度上限
        double synAccMax = ToPulsePerMs2(2000);    // 2000 mm/s² 的合成加速度上限
        GoogolCheck.Ok(_api.SetCrdPrm(CrdNo, 2, 0, 1, synVelMax, synAccMax), "GT_SetCrdPrm");

        // 空载读一次剩余空间 = 总深度。以后"已用 = 总深度 − 剩余"。
        GoogolCheck.Ok(_api.BufClear(CrdNo), "GT_BufClear");
        GoogolCheck.Ok(_api.CrdSpace(CrdNo, out int space), "GT_CrdSpace");
        if (space > 0) _crdDepth = space;

        for (int i = 0; i < _axes.Length; i++) _planEnd[i] = 0;

        _running = true;
        _polling = true;
        _poller = new Thread(PollLoop)
        {
            IsBackground = true,
            Name = "Googol.StatusPoller",
            Priority = ThreadPriority.BelowNormal
        };
        _poller.Start();
    }

    /// <summary>停轮询 → GT_Close。顺序不能反。</summary>
    public void StopEngine()
    {
        _polling = false;
        _poller?.Join(500);
        _poller = null;

        if (_running)
        {
            _running = false;
            try { GoogolCheck.Ok(_api.Close(), "GT_Close"); }
            catch (MotionException) { /* 关卡失败不影响退出 */ }
        }
    }

    /// <summary>
    /// 状态轮询（5 ms）。固高的好处是<b>一个状态字把该知道的都说了</b>，
    /// 速度、跟随误差也有现成函数，所以这里不像雷赛那样要自己差分。
    ///
    /// 为什么要轮询而不是在属性 getter 里直接调？见 <c>LeadshineDmcCard.PollLoop</c> 的说明 ——
    /// 一句话：厂商 DLL 不是线程安全的，界面上万次/秒的读会把卡读崩。
    /// </summary>
    private void PollLoop()
    {
        while (_polling)
        {
            Thread.Sleep(5);

            for (int i = 0; i < _axes.Length; i++)
            {
                if (_api.GetSts((short)i, out int sts) == 0) _axes[i].UpdateStatus(sts);

                if (_api.GetPrfPos((short)i, out double prf) == 0) _axes[i].UpdateCommandPos(ToMm(prf));
                if (_api.GetEncPos((short)i, out double enc) == 0) _axes[i].UpdateActualPos(ToMm(enc));

                // 固高直接给速度（脉冲/ms）和跟随误差（脉冲），不用自己算
                if (_api.GetVel((short)i, out double v) == 0) _axes[i].UpdateVelocity(v * 1000.0 / _units.PulsesPerMm);
                if (_api.GetAxisError((short)i, out double e) == 0) _axes[i].UpdateErrorFromCard(ToMm(e));
            }
        }
    }

    // ================================================================
    // 插补
    // ================================================================

    /// <summary>
    /// 二维直线插补：等缓存区有空位 → GT_LnXY。
    ///
    /// 三个固高特色：
    ///   · 坐标是"坐标系里的绝对位置"，单位脉冲，起点由缓存区末尾自动接；
    ///   · <b>不用 GT_Update</b> —— 缓存区指令写进去就参与运动（点位运动才要 Update，别搞混）；
    ///   · 只有一个 synAcc，<b>加减速对称</b>，业务层传进来的 dec 在这里用不上（雷赛可以分开给）。
    /// </summary>
    public bool Line2D(int[] axes, double x, double y, double vel, double acc, double dec,
                       CancellationToken ct = default)
    {
        if (axes.Length < 2) throw new ArgumentException("Line2D 需要两个轴", nameof(axes));

        while (!ct.IsCancellationRequested && GroupFifoFree(axes) <= 0)
            Thread.Sleep(1);
        if (ct.IsCancellationRequested) return false;

        GoogolCheck.Ok(
            _api.LnXY(CrdNo, ToPulse(x), ToPulse(y), ToPulsePerMs(vel), ToPulsePerMs2(acc), 0, 0),
            "GT_LnXY");

        _planEnd[IndexInCard(axes[0])] = x;
        _planEnd[IndexInCard(axes[1])] = y;
        return true;
    }

    /// <summary>
    /// 二维圆弧插补：这里<b>用硬件圆弧</b> GT_ArcXYC，不自己离散 —— 这是固高比雷赛省事的一处。
    ///
    /// 但半径给法有个固有缺陷：同样两点、同样半径有两个圆心（劣弧/优弧），
    /// 半径给法只能表达 &lt;180° 的弧。要画大弧得换圆心给法（GT_ArcXYCZ）或拆段。
    /// 这就是 IMotionCard.Arc2D 选"圆心 + 终点"而不是"半径"的原因。
    /// </summary>
    public void Arc2D(int[] axes, double cx, double cy, double ex, double ey,
                      ArcDirection dir, double vel, double acc, double dec)
    {
        int ix = IndexInCard(axes[0]);
        int iy = IndexInCard(axes[1]);
        double sx = _planEnd[ix], sy = _planEnd[iy];

        double r = Math.Sqrt((sx - cx) * (sx - cx) + (sy - cy) * (sy - cy));
        if (r <= 1e-9) throw new MotionException("圆弧：起点与圆心重合", 4001);

        // 固高用 0 = 顺时针、1 = 逆时针
        short gtsDir = (short)(dir == ArcDirection.Cw ? 0 : 1);

        GoogolCheck.Ok(_api.ArcXYC(CrdNo, ToPulse(ex), ToPulse(ey), r * _units.PulsesPerMm, gtsDir), "GT_ArcXYC");

        _planEnd[ix] = ex;
        _planEnd[iy] = ey;
    }

    /// <summary>缓存区剩余段数。固高只报这个，0 = 卡忙。</summary>
    public int GroupFifoFree(int[] axes)
    {
        GoogolCheck.Ok(_api.CrdSpace(CrdNo, out int space), "GT_CrdSpace");
        return space;
    }

    /// <summary>缓存区已用段数 = 总深度 − 剩余。固高没有直接查"已用"的函数，这就是为什么要缓存总深度。</summary>
    public int GroupFifoCount(int[] axes) => Math.Max(0, _crdDepth - GroupFifoFree(axes));

    /// <summary>清缓存区（GT_BufClear）。急停后必须调。</summary>
    public void ClearGroupFifo(int[] axes)
    {
        GoogolCheck.Ok(_api.BufClear(CrdNo), "GT_BufClear");
        for (int i = 0; i < _axes.Length; i++) _planEnd[i] = _axes[i].CommandPos;
    }

    /// <summary>
    /// 设置缓冲深度。真卡上无效（深度由型号/固件决定，常见 32 或 1024 段），
    /// 只有影子层才真调 —— 这条 <c>is</c> 判断本身就是知识点。
    /// </summary>
    public void SetFifoCapacity(int capacity)
    {
        if (_api is GoogolShadowApi shadow)
        {
            shadow.SetBackendFifoCapacity(capacity);
            _crdDepth = capacity;       // 深度变了，总深度缓存要同步，否则"已用"会算错
            VendorApiLog.Command($"‹影子层› 插补缓存区深度设为 {capacity} 段");
        }
        else
        {
            VendorApiLog.Command($"‹忽略› 该型号插补缓存区深度固定（当前 {_crdDepth} 段），不能设为 {capacity} 段");
        }
    }

    /// <summary>停所有轴。固高的 GT_Stop 支持一次停多个轴（掩码），比逐个停省事。</summary>
    public void StopAll(bool emergency)
    {
        short mask = (short)((1 << _axes.Length) - 1);
        GoogolCheck.Ok(_api.Stop(mask, (short)(emergency ? 1 : 0)), "GT_Stop");
    }

    /// <summary>清报警位（GT_ClrSts）。只清标志，不会自动重新使能。</summary>
    public void ResetAlarms()
    {
        for (int i = 0; i < _axes.Length; i++)
        {
            GoogolCheck.Ok(_api.ClrSts((short)i, 1), $"GT_ClrSts(轴{i})");
            _axes[i].ClearAlarm();
        }
    }

    /// <summary>释放 = 停轮询 + 关卡。</summary>
    public void Dispose() => StopEngine();

    // ================================================================
    // 单位换算（固高适配器的核心工作，全在这几个小函数里）
    // ================================================================

    /// <summary>mm → 脉冲（四舍五入到整脉冲，卡只要整数）。</summary>
    internal int ToPulse(double mm) => (int)Math.Round(mm * _units.PulsesPerMm);

    /// <summary>脉冲 → mm。</summary>
    internal double ToMm(double pulse) => pulse / _units.PulsesPerMm;

    /// <summary>
    /// mm/s → 脉冲/ms。<b>除以 1000</b> 是这一步唯一的陷阱：
    /// 100 mm/s = 100 × 13107.2 = 1.31 M 脉冲/s，但固高要的是"每毫秒"，所以是 1310.72 脉冲/ms。
    /// 忘了除 1000，卡会按 1000 倍速度冲出去。
    /// </summary>
    internal double ToPulsePerMs(double mmPerS) => mmPerS * _units.PulsesPerMm / 1000.0;

    /// <summary>
    /// mm/s² → 脉冲/ms²。<b>除以 1e6</b>（不是 1000）：mm/s² → 脉冲/s² → 脉冲/ms² 要再除 1000。
    /// 500 mm/s² × 13107.2 ÷ 1e6 = 6.55 脉冲/ms²，和手册例程里 synAccMax = 10 是同一个量级。
    /// </summary>
    internal double ToPulsePerMs2(double mmPerS2) => mmPerS2 * _units.PulsesPerMm / 1e6;

    /// <summary>物理轴号 → 本卡轴数组下标。</summary>
    private int IndexInCard(int axisId)
    {
        int idx = Array.FindIndex(_axes, a => a.AxisId == axisId);
        if (idx < 0) throw new MotionException($"轴 {axisId} 不在本卡内", 3002);
        return idx;
    }

    /// <summary>由轴调用：记下"已下发的规划末端"。圆弧要用它算半径。</summary>
    internal void NotePlanEnd(int axisId, double pos) => _planEnd[IndexInCard(axisId)] = pos;
}