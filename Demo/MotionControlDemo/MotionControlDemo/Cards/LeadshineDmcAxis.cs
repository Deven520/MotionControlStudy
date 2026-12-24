using MotionControlDemo.Abstractions;
using MotionControlDemo.Vendor.Leadshine;

namespace MotionControlDemo.Cards;

/// <summary>
/// 雷赛卡上的"一根轴"。它的全部工作只有三件：
///   ① 下发前做安全检查（报警 / 未使能 / 软限位）——适配器是最后一道闸，UI 的检查会被脚本绕过；
///   ② 把 mm、mm/s² 翻译成 dmc_* 的参数（加速度→加减速时间是关键换算）；
///   ③ 把卡返回的状态<b>缓存</b>下来，给上层读（绝不能把 DLL 调用放进 getter）。
///
/// 关于能力集：脉冲卡默认按"有编码器回读"配置（本项目用 17 位编码器仿真），
/// 所以 <see cref="Capabilities"/> 里带 ClosedLoopFeedback。
/// 如果你的型号没接编码器，把这一位去掉，界面就该把跟随误差显示成 "—"。
/// </summary>
internal sealed class LeadshineDmcAxis : IAxis
{
    private readonly LeadshineDmcCard _card;
    private readonly ILeadshineApi _api;

    // ---------------- 状态缓存（由 5 ms 轮询线程写，业务层只读） ----------------
    //
    // 注意：这里刻意<b>不加</b> volatile。C# 的 volatile 不能修饰 double（CS0677），
    // 而 64 位平台上 8 字节写入本身是原子的，读到的只会是"上一拍"或"这一拍"的完整值 —— 对显示足够。
    // 真要严格一致（比如拿位置去做安全联锁），就得上 lock 或 Interlocked.Exchange，
    // 但那会把界面线程和轮询线程耦合起来，得不偿失 —— 这也是"快照式状态"常见的取舍。

    /// <summary>指令位置缓存（mm）。来自 dmc_get_position_unit。</summary>
    private double _cmdPos;

    /// <summary>编码器位置缓存（mm）。来自 dmc_get_encoder_position_unit。</summary>
    private double _actPos;

    /// <summary>规划是否结束。来自 dmc_check_done（1 = 结束）。</summary>
    private volatile bool _planDone = true;

    /// <summary>由位置差分算出来的指令速度（mm/s）。卡不提供这个量，只能自己差分。</summary>
    private double _vel;

    /// <summary>上一拍的指令位置，用来算差分速度。</summary>
    private double _lastCmdPos;

    /// <summary>伺服使能状态（我们是发 IO 让它变的，所以要自己记）。</summary>
    private volatile bool _servoOn;

    /// <summary>报警标志（轮询到这里时卡不会主动说，只能靠"指令位置不动而指令还在发"之类的判据，简化处理）。</summary>
    private volatile bool _alarm;

    /// <summary>轴号（卡内物理轴号，0 = X，1 = Y）。</summary>
    public int AxisId { get; }

    /// <summary>轴名，界面与日志用。</summary>
    public string Name { get; }

    /// <summary>脉冲当量。注意它只在 StartEngine 时用于 dmc_set_equiv，不参与每段换算（换算由卡内做）。</summary>
    public MotionUnits Units { get; }

    /// <summary>
    /// 脉冲卡的能力集：有编码器回读、卡能判软限位、伺服使能走 IO、能查缓冲余量。
    /// 没有比较输出和探针（那要型号支持，本项目不演示）。
    /// </summary>
    public AxisCapabilities Capabilities =>
        AxisCapabilities.ClosedLoopFeedback |
        AxisCapabilities.SoftLimit |
        AxisCapabilities.ServoEnableByIo |
        AxisCapabilities.BufferSpaceQuery;

    /// <summary>软限位下限（mm）。由机械行程决定，在适配器里拦截。</summary>
    public double SoftLimitMin { get; }

    /// <summary>软限位上限（mm）。</summary>
    public double SoftLimitMax { get; }

    /// <summary>到位判定窗口（mm）。</summary>
    public double InPositionWindow { get; set; } = 0.01;

    /// <summary>跟随误差报警阈值（mm）。真机上这个保护通常在驱动器里做（位置偏差过大报警）。</summary>
    public double FollowingErrorLimit { get; set; } = 2.0;

    /// <summary>构造一根轴。由 <see cref="LeadshineDmcCard"/> 在创建时调用。</summary>
    internal LeadshineDmcAxis(LeadshineDmcCard card, ILeadshineApi api, int axisId, string name,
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
    // 只读状态（全部读缓存，不碰 DLL）
    // ================================================================

    /// <summary>指令位置（mm），缓存值。</summary>
    public double CommandPos => _cmdPos;

    /// <summary>实际位置（mm），缓存值，来源于编码器。</summary>
    public double ActualPos => _actPos;

    /// <summary>跟随误差 = 指令 − 实际。</summary>
    public double FollowingError => _cmdPos - _actPos;

    /// <summary>规划是否结束（缓冲空 + 当前段跑完）。</summary>
    public bool PlanDone => _planDone;

    /// <summary>到位 = 规划结束 + 误差进入窗口。</summary>
    public bool InPosition => _planDone && Math.Abs(FollowingError) < InPositionWindow;

    /// <summary>伺服是否已使能。</summary>
    public bool ServoOn => _servoOn;

    /// <summary>轴状态。优先级：报警 &gt; 未使能 &gt; 规划中 &gt; 就绪。</summary>
    public AxisState State
    {
        get
        {
            if (_alarm) return AxisState.Error;
            if (!_servoOn) return AxisState.Disabled;
            return _planDone ? AxisState.Ready : AxisState.Moving;
        }
    }

    /// <summary>指令速度（mm/s）。卡不给你，是用两次轮询的位置差除以时间差算出来的。</summary>
    public double CommandVel => _vel;

    // ================================================================
    // 命令
    // ================================================================

    /// <summary>
    /// 伺服使能。脉冲卡上没有"使能"这个运动 API，实际做法是给驱动器一个 SON 信号，
    /// 所以这里走 dmc_write_outbit —— 这就是 ServoEnableByIo 能力位的来由。
    /// </summary>
    public void ServoEnable(bool on)
    {
        if (on && _alarm)
            throw new MotionException($"{Name}: 报警未复位，不能使能", 2101);

        LeadshineCheck.Ok(_api.WriteOutbit(LeadshineDmcCard.CardNo, (ushort)AxisId, (ushort)(on ? 1 : 0)),
                          $"dmc_write_outbit(轴{AxisId})");
        _servoOn = on;
    }

    /// <summary>
    /// 点位运动。三步：安全检查 → 设单轴速度曲线（把 a 换成 tAcc）→ dmc_pmove_unit 绝对定位。
    /// 顺序不能反：安全闸在最前面，因为它要拦的是"参数换算之前就该拒掉"的请求。
    /// </summary>
    public void MoveAbsolute(double posMm, double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();

        if (posMm < SoftLimitMin || posMm > SoftLimitMax)
            throw new MotionException(
                $"{Name}: 目标 {posMm:F3} mm 超出软限位 [{SoftLimitMin:F1}, {SoftLimitMax:F1}]", 2003);

        if (velMmS <= 0 || accMmS2 <= 0 || decMmS2 <= 0)
            throw new MotionException($"{Name}: 速度/加减速度必须大于 0", 2004);

        double tAcc = Math.Max(0.001, velMmS / accMmS2);
        double tDec = Math.Max(0.001, velMmS / decMmS2);

        LeadshineCheck.Ok(_api.SetProfileUnit(LeadshineDmcCard.CardNo, (ushort)AxisId,
                          0, velMmS, tAcc, tDec, 0), $"dmc_set_profile_unit(轴{AxisId})");
        LeadshineCheck.Ok(_api.PmoveUnit(LeadshineDmcCard.CardNo, (ushort)AxisId, posMm, 1),
                          $"dmc_pmove_unit(轴{AxisId})");

        _card.NotePlanEnd(AxisId, posMm);
    }

    /// <summary>速度模式（JOG）。没有终点，一直走到 Stop。</summary>
    public void MoveVelocity(double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();
        if (Math.Abs(velMmS) < 1e-9)
            throw new MotionException($"{Name}: 速度不能为 0", 2004);

        double tAcc = Math.Max(0.001, Math.Abs(velMmS) / accMmS2);
        double tDec = Math.Max(0.001, Math.Abs(velMmS) / decMmS2);

        LeadshineCheck.Ok(_api.SetProfileUnit(LeadshineDmcCard.CardNo, (ushort)AxisId,
                          0, Math.Abs(velMmS), tAcc, tDec, 0), $"dmc_set_profile_unit(轴{AxisId})");
        LeadshineCheck.Ok(_api.VmoveUnit(LeadshineDmcCard.CardNo, (ushort)AxisId,
                          Math.Abs(velMmS), (ushort)(velMmS >= 0 ? 1 : 0)), $"dmc_vmove_unit(轴{AxisId})");
    }

    /// <summary>停止。mode 1 = 立即停（急停），0 = 按规划减速停。</summary>
    public void Stop(bool emergency = false)
    {
        _api.Stop(LeadshineDmcCard.CardNo, (ushort)AxisId, (ushort)(emergency ? 1 : 0));
    }

    /// <summary>清该轴所在组的缓冲。</summary>
    public void ClearFifo() => _card.ClearGroupFifo(new[] { AxisId });

    /// <summary>改写指令位置（回零成功后必须调）。</summary>
    public void SetPosition(double posMm)
    {
        LeadshineCheck.Ok(_api.SetPositionUnit(LeadshineDmcCard.CardNo, (ushort)AxisId, posMm),
                          $"dmc_set_position_unit(轴{AxisId})");
        _cmdPos = posMm;
        _lastCmdPos = posMm;
        _card.NotePlanEnd(AxisId, posMm);
    }

    // ================================================================
    // 缓存更新（由轮询线程调用）
    // ================================================================

    /// <summary>更新指令位置缓存。</summary>
    internal void UpdateCommandPos(double mm) => _cmdPos = mm;

    /// <summary>更新编码器位置缓存。</summary>
    internal void UpdateActualPos(double mm) => _actPos = mm;

    /// <summary>更新"规划结束"标志。</summary>
    internal void UpdatePlanDone(bool done) => _planDone = done;

    /// <summary>
    /// 用两次采样之间的位置差算速度。dt 太小（时钟抖动）时跳过，避免除出天文数字。
    /// 真实项目里也可以直接读厂商的"当前速度"函数，但很多型号没有，差分是通用做法。
    /// </summary>
    internal void UpdateVelocityFromDelta(double dt)
    {
        if (dt <= 1e-4) return;
        double v = (_cmdPos - _lastCmdPos) / dt;
        _lastCmdPos = _cmdPos;
        // 一阶低通，避免单次抖动导致曲线全是毛刺
        _vel = 0.7 * _vel + 0.3 * v;
    }

    /// <summary>清报警标志（由卡级 ResetAlarms 调用）。</summary>
    internal void ClearAlarm() => _alarm = false;

    /// <summary>下指令前的准入检查：报警、未使能两种状态直接抛异常，而不是"默默不动"。</summary>
    private void EnsureReady()
    {
        if (_alarm)
            throw new MotionException($"{Name}: 轴处于报警状态，需先复位", 2001);
        if (!_servoOn)
            throw new MotionException($"{Name}: 伺服未使能", 2002);
    }
}