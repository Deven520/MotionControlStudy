using MotionControlDemo.Abstractions;
using MotionControlDemo.Vendor.Googol;

namespace MotionControlDemo.Cards;

/// <summary>
/// 固高卡上的"一根轴"。它的工作比雷赛轴少一点，因为固高把很多东西替你算好了：
///   · 状态是一个 32 位字，按位解就行（不用像雷赛那样自己拼 done/报警/使能）；
///   · 速度和跟随误差都有现成函数，不用位置差分。
///
/// 但换算一点没省：<b>mm → 脉冲、mm/s → 脉冲/ms、mm/s² → 脉冲/ms²</b>，全在这个类里做。
/// 这三条换算写错任何一条，现象都很像"卡坏了"：走飞、慢 1000 倍、加速像撞墙。
///
/// 关于能力集：固高<b>没有</b> <see cref="AxisCapabilities.ServoEnableByIo"/> ——
/// 它有独立的 GT_AxisOn，这是它和雷赛脉冲卡最实用的一处差别。
/// 界面应该按能力集决定"使能按钮走哪条路径"，而不是按厂商名 if/else。
/// </summary>
internal sealed class GoogolGtsAxis : IAxis
{
    /// <summary>所属卡（用来换算单位、记规划末端）。</summary>
    private readonly GoogolGtsCard _card;

    /// <summary>厂商 API。</summary>
    private readonly IGoogolApi _api;

    // ---------------- 状态缓存（由 5 ms 轮询线程写，业务层只读） ----------------

    /// <summary>指令位置（mm）。来自 GT_GetPrfPos（脉冲 → mm）。</summary>
    private double _cmdPos;

    /// <summary>实际位置（mm）。来自 GT_GetEncPos。</summary>
    private double _actPos;

    /// <summary>
    /// 跟随误差（mm）。<b>固高直接给</b>（GT_GetAxisError），
    /// 所以这里优先用它，而不是像雷赛那样拿指令减实际。
    /// </summary>
    private double _errFromCard;

    /// <summary>
    /// 是否已经拿到过卡给的误差。没有就用"指令 − 实际"兜底，
    /// 这样同一个 IAxis 在两种卡上行为一致 —— 这就是抽象层该干的事。
    /// </summary>
    private bool _hasCardError;

    /// <summary>规划速度（mm/s）。来自 GT_GetVel（脉冲/ms → mm/s）。</summary>
    private double _vel;

    /// <summary>
    /// 32 位状态字原样存下来。<b>这是固高最该培养的习惯</b>：
    /// 出问题时先把状态字打印成二进制/十六进制，再看是哪一位，比猜快十倍。
    /// </summary>
    private int _sts;

    /// <summary>卡上的物理轴号（0 = X，1 = Y）。</summary>
    public int AxisId { get; }

    /// <summary>轴名。</summary>
    public string Name { get; }

    /// <summary>单位换算器。注意它只在适配器内部用，卡本身不知道这个东西。</summary>
    public MotionUnits Units { get; }

    /// <summary>能力集：闭环反馈、卡内软限位、能查缓冲余量；使能走 GT_AxisOn，不是 IO。</summary>
    public AxisCapabilities Capabilities =>
        AxisCapabilities.ClosedLoopFeedback |
        AxisCapabilities.SoftLimit |
        AxisCapabilities.BufferSpaceQuery;

    /// <summary>软限位下限（mm）。开卡时会换算成脉冲写进卡（GT_SetSoftLimit）。</summary>
    public double SoftLimitMin { get; }

    /// <summary>软限位上限（mm）。</summary>
    public double SoftLimitMax { get; }

    /// <summary>到位判定窗口（mm）。真机上对应 GTN_SetAxisBand 设的到位带宽。</summary>
    public double InPositionWindow { get; set; } = 0.01;

    /// <summary>跟随误差报警阈值（mm）。真机上这个保护在驱动器/卡内做，这里只用于仿真对照。</summary>
    public double FollowingErrorLimit { get; set; } = 2.0;

    /// <summary>构造一根轴。由 <see cref="GoogolGtsCard"/> 创建。</summary>
    internal GoogolGtsAxis(GoogolGtsCard card, IGoogolApi api, int axisId, string name,
                           MotionUnits units, double softLimitMin, double softLimitMax)
    {
        _card = card;
        _api = api;
        AxisId = axisId;
        Name = name;
        Units = units;
        SoftLimitMin = softLimitMin;
        SoftLimitMax = softLimitMax;
    }

    // ================================================================
    // 只读状态（全部来自状态字/缓存，不碰 DLL）
    // ================================================================

    /// <summary>指令位置（mm）。</summary>
    public double CommandPos => _cmdPos;

    /// <summary>实际位置（mm）。</summary>
    public double ActualPos => _actPos;

    /// <summary>跟随误差（mm）。卡给了就用卡的，没给就用"指令 − 实际"。</summary>
    public double FollowingError => _hasCardError ? _errFromCard : _cmdPos - _actPos;

    /// <summary>
    /// 规划是否结束 = 状态字 bit10（PlanningMoving）取反。
    /// 注意"规划结束"不等于"电机到位"，后者要看 bit11。
    /// </summary>
    public bool PlanDone => !GtsStatus.Has(_sts, GtsStatusBits.PlanningMoving);

    /// <summary>到位 = 状态字 bit11。它比 PlanDone 严格：要求误差进入带宽并保持一段时间。</summary>
    public bool InPosition => GtsStatus.Has(_sts, GtsStatusBits.InPosition);

    /// <summary>伺服是否使能 = 状态字 bit9。这是"读卡"而不是"记自己发过什么"，更可靠。</summary>
    public bool ServoOn => GtsStatus.Has(_sts, GtsStatusBits.ServoOn);

    /// <summary>规划速度（mm/s）。固高直接给（GT_GetVel），不用差分。</summary>
    public double CommandVel => _vel;

    /// <summary>
    /// 轴状态。优先级：报警/误差越限/限位 &gt; 未使能 &gt; 规划中 &gt; 就绪。
    /// 一位一位往下判，和真实项目里"状态机先判故障"的写法一致。
    /// </summary>
    public AxisState State
    {
        get
        {
            if (GtsStatus.Has(_sts, GtsStatusBits.DriveAlarm) ||
                GtsStatus.Has(_sts, GtsStatusBits.FollowingErrorOut) ||
                GtsStatus.Has(_sts, GtsStatusBits.PositiveLimit) ||
                GtsStatus.Has(_sts, GtsStatusBits.NegativeLimit))
                return AxisState.Error;

            if (!ServoOn) return AxisState.Disabled;
            return PlanDone ? AxisState.Ready : AxisState.Moving;
        }
    }

    /// <summary>状态字的可读形式，便于日志（"ServoOn | PlanningMoving"）。</summary>
    public string StatusText => GtsStatus.Describe(_sts);

    // ================================================================
    // 命令
    // ================================================================

    /// <summary>
    /// 伺服使能。固高有独立的 GT_AxisOn / GT_AxisOff ——
    /// 对比雷赛"只能写 IO"（dmc_write_outbit），这条差异直接影响你写不写 IO 映射表。
    /// </summary>
    public void ServoEnable(bool on)
    {
        if (on && GtsStatus.Has(_sts, GtsStatusBits.DriveAlarm))
            throw new MotionException($"{Name}: 驱动器报警未清除，不能使能（先 GT_ClrSts）", 2101);

        GoogolCheck.Ok(on ? _api.AxisOn((short)AxisId) : _api.AxisOff((short)AxisId),
                       on ? $"GT_AxisOn(轴{AxisId})" : $"GT_AxisOff(轴{AxisId})");
    }

    /// <summary>
    /// 点位运动。<b>四步一条都不能少，最后一步是 GT_Update</b>：
    /// PrfTrap（切模式）→ SetTrapPrm（加减速）→ SetVel + SetPos（速度与目标）→ Update（启动）。
    ///
    /// 少了 Update，前面全白做：不报错、不动、日志看着还特别正常。这是固高第一大坑。
    /// </summary>
    public void MoveAbsolute(double posMm, double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();

        if (posMm < SoftLimitMin || posMm > SoftLimitMax)
            throw new MotionException(
                $"{Name}: 目标 {posMm:F3} mm 超出软限位 [{SoftLimitMin:F1}, {SoftLimitMax:F1}]", 2003);

        if (velMmS <= 0 || accMmS2 <= 0 || decMmS2 <= 0)
            throw new MotionException($"{Name}: 速度/加减速度必须大于 0", 2004);

        short ax = (short)AxisId;

        GoogolCheck.Ok(_api.PrfTrap(ax), $"GT_PrfTrap(轴{AxisId})");
        GoogolCheck.Ok(_api.SetTrapPrm(ax, _card.ToPulsePerMs2(accMmS2), _card.ToPulsePerMs2(decMmS2), 0),
                       $"GT_SetTrapPrm(轴{AxisId})");
        GoogolCheck.Ok(_api.SetVel(ax, _card.ToPulsePerMs(velMmS)), $"GT_SetVel(轴{AxisId})");
        GoogolCheck.Ok(_api.SetPos(ax, _card.ToPulse(posMm)), $"GT_SetPos(轴{AxisId})");

        // ★ 没有这一句，车永远不动
        GoogolCheck.Ok(_api.Update(GtsStatus.Mask(AxisId)), $"GT_Update(轴{AxisId})");

        _card.NotePlanEnd(AxisId, posMm);
    }

    /// <summary>速度模式（Jog）：PrfJog → SetJogPrm → SetVel（带符号）→ Update。</summary>
    public void MoveVelocity(double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();
        if (Math.Abs(velMmS) < 1e-9)
            throw new MotionException($"{Name}: 速度不能为 0", 2004);

        short ax = (short)AxisId;

        GoogolCheck.Ok(_api.PrfJog(ax), $"GT_PrfJog(轴{AxisId})");
        GoogolCheck.Ok(_api.SetJogPrm(ax, _card.ToPulsePerMs2(accMmS2), _card.ToPulsePerMs2(decMmS2)),
                       $"GT_SetJogPrm(轴{AxisId})");
        GoogolCheck.Ok(_api.SetVel(ax, _card.ToPulsePerMs(velMmS)), $"GT_SetVel(轴{AxisId})");
        GoogolCheck.Ok(_api.Update(GtsStatus.Mask(AxisId)), $"GT_Update(轴{AxisId})");
    }

    /// <summary>停止。option：0 = 平滑减速停，1 = 立即停（急停）。</summary>
    public void Stop(bool emergency = false)
    {
        _api.Stop(GtsStatus.Mask(AxisId), (short)(emergency ? 1 : 0));
    }

    /// <summary>清该轴所在坐标系的缓存区。</summary>
    public void ClearFifo() => _card.ClearGroupFifo(new[] { AxisId });

    /// <summary>改写规划位置（回零后必须调，否则卡认为自己在别处）。</summary>
    public void SetPosition(double posMm)
    {
        GoogolCheck.Ok(_api.SetPrfPos((short)AxisId, _card.ToPulse(posMm)), $"GT_SetPrfPos(轴{AxisId})");
        _cmdPos = posMm;
        _hasCardError = false;
        _errFromCard = 0;
        _card.NotePlanEnd(AxisId, posMm);
    }

    // ================================================================
    // 缓存更新（轮询线程调用）
    // ================================================================

    /// <summary>更新状态字。所有布尔属性都是从它解出来的。</summary>
    internal void UpdateStatus(int sts) => _sts = sts;

    /// <summary>更新指令位置缓存。</summary>
    internal void UpdateCommandPos(double mm) => _cmdPos = mm;

    /// <summary>更新编码器位置缓存。</summary>
    internal void UpdateActualPos(double mm) => _actPos = mm;

    /// <summary>更新速度缓存（卡直接给，不用差分）。</summary>
    internal void UpdateVelocity(double mmPerS) => _vel = mmPerS;

    /// <summary>更新跟随误差缓存（卡直接给，不用相减）。</summary>
    internal void UpdateErrorFromCard(double mm)
    {
        _errFromCard = mm;
        _hasCardError = true;
    }

    /// <summary>清报警缓存（卡级 ResetAlarms 调用后）。</summary>
    internal void ClearAlarm()
    {
        _sts &= ~(int)GtsStatusBits.DriveAlarm;
        _sts &= ~(int)GtsStatusBits.FollowingErrorOut;
    }

    /// <summary>下指令前的准入检查：报警、未使能两种状态直接抛异常，而不是"默默不动"。</summary>
    private void EnsureReady()
    {
        if (State == AxisState.Error)
            throw new MotionException($"{Name}: 轴处于报警状态（{StatusText}），需先 GT_ClrSts", 2001);
        if (!ServoOn)
            throw new MotionException($"{Name}: 伺服未使能（先 GT_AxisOn）", 2002);
    }
}