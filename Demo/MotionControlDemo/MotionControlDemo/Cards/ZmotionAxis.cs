using MotionControlDemo.Abstractions;
using MotionControlDemo.Vendor.Zmotion;

namespace MotionControlDemo.Cards;

/// <summary>
/// 正运动卡上的"一根轴"。
///
/// 它最大的特点是<b>几乎没有换算代码</b>：开卡时 SetUnits 已经把"1 unit = 多少脉冲"告诉控制器，
/// 所以这里给的每个数字（位置、速度、加速度）都是 mm / mm·s⁻¹ / mm·s⁻²，控制器自己换算成脉冲。
/// 把它和 <see cref="GoogolGtsAxis"/> 并排看，就能理解"脉冲当量到底该在哪一层消化"这件事有三种答案：
///   · 雷赛：dmc_set_equiv → 卡换算；
///   · 正运动：SetUnits → 控制器换算；
///   · 固高：没有这个接口 → 上位机换算（适配器满篇乘除）。
/// 三种都能做出好设备，差别在于"错了以后好不好查"。
///
/// 另一处差别是状态：正运动不用解 32 位状态字，使能和空闲都有专门参数（AXIS_ENABLE / IDLE），
/// 只有报警/限位这类才去看 AXISSTATUS 的位。
/// </summary>
internal sealed class ZmotionAxis : IAxis
{
    /// <summary>所属卡（用来取句柄、记规划末端）。</summary>
    private readonly ZmotionCard _card;

    /// <summary>厂商 API。</summary>
    private readonly IZmotionApi _api;

    // ---------------- 状态缓存（5 ms 轮询线程写，业务层只读） ----------------

    /// <summary>规划位置（mm）。来自 ZAux_Direct_GetDpos。</summary>
    private double _cmdPos;

    /// <summary>反馈位置（mm）。来自 ZAux_Direct_GetMpos。</summary>
    private double _actPos;

    /// <summary>当前速度（mm/s）。来自 ZAux_Direct_GetVpSpeed。</summary>
    private double _vel;

    /// <summary>轴状态字（AXISSTATUS）。只看报警/限位那几位。</summary>
    private int _sts;

    /// <summary>是否空闲（IDLE = 1 表示没有规划在跑）。</summary>
    private bool _idle = true;

    /// <summary>是否已使能（AXIS_ENABLE）。</summary>
    private bool _enabled;

    /// <summary>轴号（全局轴号，0 = X，1 = Y）。</summary>
    public int AxisId { get; }

    /// <summary>轴名。</summary>
    public string Name { get; }

    /// <summary>单位换算器。注意它只用来"告诉控制器一次"，不参与后续计算。</summary>
    public MotionUnits Units { get; }

    /// <summary>能力集：闭环反馈、卡内软限位、能查缓冲余量；使能走 AXIS_ENABLE 而非 IO。</summary>
    public AxisCapabilities Capabilities =>
        AxisCapabilities.ClosedLoopFeedback |
        AxisCapabilities.SoftLimit |
        AxisCapabilities.BufferSpaceQuery;

    /// <summary>软限位下限（mm）。开卡时用 FS_LIMIT / RS_LIMIT 写进控制器。</summary>
    public double SoftLimitMin { get; }

    /// <summary>软限位上限（mm）。</summary>
    public double SoftLimitMax { get; }

    /// <summary>到位判定窗口（mm）。ZMC 有 INP 到位信号，这里用误差窗口做等价判断。</summary>
    public double InPositionWindow { get; set; } = 0.01;

    /// <summary>跟随误差报警阈值（mm）。真机上由 FELIMIT 参数在控制器里判。</summary>
    public double FollowingErrorLimit { get; set; } = 2.0;

    /// <summary>构造一根轴。</summary>
    internal ZmotionAxis(ZmotionCard card, IZmotionApi api, int axisId, string name,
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
    // 只读状态
    // ================================================================

    /// <summary>指令位置（mm）。</summary>
    public double CommandPos => _cmdPos;

    /// <summary>实际位置（mm）。</summary>
    public double ActualPos => _actPos;

    /// <summary>
    /// 跟随误差 = 指令 − 实际（mm）。
    /// ZMC 也有现成的 FE 参数，但两家位置都在手上，相减更省一次查询 ——
    /// 差别只在"谁负责"，这里选上位机算。
    /// </summary>
    public double FollowingError => _cmdPos - _actPos;

    /// <summary>规划是否结束 = IDLE(轴) = 1。</summary>
    public bool PlanDone => _idle;

    /// <summary>到位 = 空闲 + 误差进入窗口。（真机上还可以看 INP 信号，那更准。）</summary>
    public bool InPosition => _idle && Math.Abs(FollowingError) < InPositionWindow;

    /// <summary>伺服是否使能 = AXIS_ENABLE。</summary>
    public bool ServoOn => _enabled;

    /// <summary>当前速度（mm/s）。</summary>
    public double CommandVel => _vel;

    /// <summary>轴状态。优先级：报警/限位 &gt; 未使能 &gt; 运动中 &gt; 就绪。</summary>
    public AxisState State
    {
        get
        {
            if (ZmcStatus.Has(_sts, ZmcStatusBits.DriveAlarm) ||
                ZmcStatus.Has(_sts, ZmcStatusBits.FollowingErrorOut) ||
                ZmcStatus.Has(_sts, ZmcStatusBits.ForwardLimit) ||
                ZmcStatus.Has(_sts, ZmcStatusBits.ReverseLimit) ||
                ZmcStatus.Has(_sts, ZmcStatusBits.ForwardSoftLimit) ||
                ZmcStatus.Has(_sts, ZmcStatusBits.ReverseSoftLimit))
                return AxisState.Error;

            if (!_enabled) return AxisState.Disabled;
            return _idle ? AxisState.Ready : AxisState.Moving;
        }
    }

    /// <summary>状态字可读形式，便于日志。</summary>
    public string StatusText => ZmcStatus.Describe(_sts);

    // ================================================================
    // 命令
    // ================================================================

    /// <summary>伺服使能。AXIS_ENABLE(轴) = 1 / 0，语义清楚，不用像雷赛那样找 IO。</summary>
    public void ServoEnable(bool on)
    {
        if (on && State == AxisState.Error)
            throw new MotionException($"{Name}: 轴在报警（{StatusText}），不能使能", 2101);

        ZmotionCheck.Ok(_api.SetAxisEnable(_card.RequireHandle(), AxisId, on ? 1 : 0),
                       $"ZAux_Direct_SetAxisEnable(轴{AxisId})");
    }

    /// <summary>
    /// 单轴绝对定位：先写 SPEED / ACCEL / DECEL，再 MOVEABS。
    /// 正运动<b>不需要 Update</b> —— MOVEABS 本身就是"下发即执行"。
    /// 对比固高：同样的动作要 GT_Update，少了不动。
    /// </summary>
    public void MoveAbsolute(double posMm, double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();

        if (posMm < SoftLimitMin || posMm > SoftLimitMax)
            throw new MotionException(
                $"{Name}: 目标 {posMm:F3} mm 超出软限位 [{SoftLimitMin:F1}, {SoftLimitMax:F1}]", 2003);

        if (velMmS <= 0 || accMmS2 <= 0 || decMmS2 <= 0)
            throw new MotionException($"{Name}: 速度/加减速度必须大于 0", 2004);

        IntPtr h = _card.RequireHandle();
        ZmotionCheck.Ok(_api.SetSpeed(h, AxisId, velMmS), $"ZAux_Direct_SetSpeed(轴{AxisId})");
        ZmotionCheck.Ok(_api.SetAccel(h, AxisId, accMmS2), $"ZAux_Direct_SetAccel(轴{AxisId})");
        ZmotionCheck.Ok(_api.SetDecel(h, AxisId, decMmS2), $"ZAux_Direct_SetDecel(轴{AxisId})");
        ZmotionCheck.Ok(_api.SingleMoveAbs(h, AxisId, posMm), $"ZAux_Direct_Single_MoveAbs(轴{AxisId})");

        _card.NotePlanEnd(AxisId, posMm);
    }

    /// <summary>速度模式（Jog）：VMOVE(轴)，方向由 dir 给。停下只能靠 Cancel。</summary>
    public void MoveVelocity(double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();
        if (Math.Abs(velMmS) < 1e-9)
            throw new MotionException($"{Name}: 速度不能为 0", 2004);

        IntPtr h = _card.RequireHandle();
        ZmotionCheck.Ok(_api.SetSpeed(h, AxisId, Math.Abs(velMmS)), $"ZAux_Direct_SetSpeed(轴{AxisId})");
        ZmotionCheck.Ok(_api.SetAccel(h, AxisId, accMmS2), $"ZAux_Direct_SetAccel(轴{AxisId})");
        ZmotionCheck.Ok(_api.SetDecel(h, AxisId, decMmS2), $"ZAux_Direct_SetDecel(轴{AxisId})");
        ZmotionCheck.Ok(_api.SingleVmove(h, AxisId, velMmS >= 0 ? 1 : -1), $"ZAux_Direct_Single_Vmove(轴{AxisId})");
    }

    /// <summary>停止。imode 1 = 立即停，0 = 减速停。</summary>
    public void Stop(bool emergency = false)
    {
        _api.SingleCancel(_card.RequireHandle(), AxisId, emergency ? 1 : 0);
    }

    /// <summary>清该轴所在组的缓冲（CANCEL 2 = 减速停并清缓冲）。</summary>
    public void ClearFifo() => _card.ClearGroupFifo(new[] { AxisId });

    /// <summary>改写规划位置（DPOS(轴) = 值）。回零后必须调。</summary>
    public void SetPosition(double posMm)
    {
        ZmotionCheck.Ok(_api.SetDpos(_card.RequireHandle(), AxisId, posMm), $"ZAux_Direct_SetDpos(轴{AxisId})");
        _cmdPos = posMm;
        _card.NotePlanEnd(AxisId, posMm);
    }

    // ================================================================
    // 缓存更新（轮询线程调用）
    // ================================================================

    /// <summary>更新指令位置。</summary>
    internal void UpdateCommandPos(double mm) => _cmdPos = mm;

    /// <summary>更新实际位置。</summary>
    internal void UpdateActualPos(double mm) => _actPos = mm;

    /// <summary>更新速度。</summary>
    internal void UpdateVelocity(double mmPerS) => _vel = mmPerS;

    /// <summary>更新状态字。</summary>
    internal void UpdateStatus(int sts) => _sts = sts;

    /// <summary>更新空闲标志（IDLE 参数）。</summary>
    internal void UpdateIdle(bool idle) => _idle = idle;

    /// <summary>更新使能标志（AXIS_ENABLE 参数）。</summary>
    internal void UpdateEnable(bool enabled) => _enabled = enabled;

    /// <summary>清报警缓存（卡级 ResetAlarms 调用后）。</summary>
    internal void ClearAlarm()
    {
        _sts &= ~(int)ZmcStatusBits.DriveAlarm;
        _sts &= ~(int)ZmcStatusBits.FollowingErrorOut;
    }

    /// <summary>下指令前的准入检查。</summary>
    private void EnsureReady()
    {
        if (State == AxisState.Error)
            throw new MotionException($"{Name}: 轴处于报警状态（{StatusText}），需先复位", 2001);
        if (!_enabled)
            throw new MotionException($"{Name}: 伺服未使能（AXIS_ENABLE = 0）", 2002);
    }
}