using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Simulator;

/// <summary>
/// 仿真轴。除了位置/状态，它还要在每一拍里检查跟随误差是否超限——
/// 这正是真实伺服的"位置偏差过大"报警。
/// </summary>
public sealed class SimulatedAxis : IAxis
{
    /// <summary>所属插补组。轴的所有运动都委托给它 —— 这样同组的轴才共用一条规划时间轴。</summary>
    private readonly MotionGroup _group;

    /// <summary>
    /// 指令位置（mm），内部字段。由插补组每拍直接改写。
    /// 用 internal 字段而不是属性，是为了让组内高频写不用付属性调用的开销。
    /// </summary>
    internal double CmdPos;

    /// <summary>实际位置（mm），内部字段。由伺服模型每拍推进一步后写回。</summary>
    internal double ActPos;

    /// <summary>该轴的伺服跟随模型（一阶滞后）。每轴一个，互不影响。</summary>
    internal readonly ServoModel Servo = new();

    /// <summary>报警标志。跟随误差超限时置 true 并断使能，必须 ResetAlarms + 重新使能才能恢复。</summary>
    internal bool Alarm;

    /// <summary>轴号（0 = X，1 = Y）。</summary>
    public int AxisId { get; }

    /// <summary>轴名，界面和日志里用。</summary>
    public string Name { get; }

    /// <summary>该轴的单位换算器（脉冲当量）。</summary>
    public MotionUnits Units { get; }

    /// <summary>
    /// 仿真卡"什么都有"：它自己就是物理世界，跟随误差、软限位、缓冲余量全都拿得出来。
    /// 真机适配器的能力集通常是它的一个真子集 —— 这个反差就是多卡适配要处理的核心。
    /// </summary>
    public AxisCapabilities Capabilities => AxisCapabilities.All;

    /// <summary>软限位下限（mm）。</summary>
    public double SoftLimitMin { get; set; }

    /// <summary>软限位上限（mm）。</summary>
    public double SoftLimitMax { get; set; }

    /// <summary>伺服是否已使能。</summary>
    public bool ServoEnabled { get; private set; }

    /// <summary>对外暴露的使能状态（接口属性）。</summary>
    public bool ServoOn => ServoEnabled;

    /// <summary>到位判定窗口（mm）。跟随误差小于它才算到位，常取 0.01 mm。</summary>
    public double InPositionWindow { get; set; } = 0.01;

    /// <summary>跟随误差报警阈值（mm）。超过立即断使能，模拟驱动的"位置偏差过大"保护。</summary>
    public double FollowingErrorLimit { get; set; } = 2.0;

    /// <summary>
    /// 构造一条仿真轴。轴本身不含运动逻辑，所有规划都交给所属的插补组 ——
    /// 这样多轴才能共享同一条时间轴（插补的前提）。
    /// </summary>
    public SimulatedAxis(int axisId, string name, MotionUnits units, MotionGroup group,
                         double softLimitMin = -200, double softLimitMax = 200)
    {
        AxisId = axisId;
        Name = name;
        Units = units;
        _group = group;
        SoftLimitMin = softLimitMin;
        SoftLimitMax = softLimitMax;
    }

    // ---------------------------------------------------------------- 状态

    /// <summary>当前指令位置（mm）。规划器每拍算出来的目标点。</summary>
    public double CommandPos => CmdPos;

    /// <summary>当前实际位置（mm）。伺服模型追出来的结果，永远略落后于指令位置。</summary>
    public double ActualPos => ActPos;

    /// <summary>跟随误差 = 指令位置 − 实际位置（mm）。匀速时稳定在 v·τ。</summary>
    public double FollowingError => CmdPos - ActPos;

    /// <summary>规划是否结束。注意：规划结束 ≠ 电机到位，还需要等跟随误差收敛。</summary>
    public bool PlanDone => _group.IsPlanDone;

    /// <summary>到位 = 规划结束 + 跟随误差进入窗口。只判第一个条件，高速时会出现"到了但没到"。</summary>
    public bool InPosition => PlanDone && Math.Abs(FollowingError) < InPositionWindow;

    /// <summary>沿路径的当前速度（mm/s），取自插补组的规划速度。</summary>
    public double CommandVel => _group.PathVelocity;

    /// <summary>
    /// 轴状态。优先级：报警 &gt; 未使能 &gt; 规划中 &gt; 就绪。
    /// 注意 Moving 只代表"卡里还有规划在跑"，不代表电机真的在动。
    /// </summary>
    public AxisState State
    {
        get
        {
            if (Alarm) return AxisState.Error;
            if (!ServoEnabled) return AxisState.Disabled;
            return PlanDone ? AxisState.Ready : AxisState.Moving;
        }
    }

    // ---------------------------------------------------------------- 周期推进（由控制卡调用）

    /// <summary>
    /// 推进一拍伺服。由控制卡的引擎线程每 1 ms 调一次，不在界面线程调。
    /// 顺序很重要：先看使能（断了就冻结位置），再让伺服追指令位置，
    /// 最后判跟随误差是否超限 —— 超限就报警 + 断使能，模拟真实伺服的"位置偏差过大"。
    /// </summary>
    internal void AdvanceServo(double dt)
    {
        // 报警后伺服立即断使能，实际位置冻结（真实伺服就是这个行为）
        if (!ServoEnabled)
        {
            Servo.Reset(ActPos);
            return;
        }

        ActPos = Servo.Step(CmdPos, dt);

        if (Math.Abs(CmdPos - ActPos) > FollowingErrorLimit)
        {
            Alarm = true;
            ServoEnabled = false;
        }
    }

    // ---------------------------------------------------------------- 命令

    /// <summary>伺服使能 / 断使能。报警未复位时使能会抛 MotionException（code 2101）。</summary>
    public void ServoEnable(bool on)
    {
        if (on && Alarm)
            throw new MotionException($"{Name}: 报警未复位，不能使能", 2101);
        ServoEnabled = on;
        if (on) Servo.Reset(ActPos);
    }

    /// <summary>点位运动（单轴 PTP）。会先校验：报警/未使能/超软限位/参数非法，四种情况各有错误码。</summary>
    public void MoveAbsolute(double posMm, double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();
        if (posMm < SoftLimitMin || posMm > SoftLimitMax)
            throw new MotionException(
                $"{Name}: 目标 {posMm:F3} mm 超出软限位 [{SoftLimitMin:F1}, {SoftLimitMax:F1}]", 2003);
        if (velMmS <= 0 || accMmS2 <= 0 || decMmS2 <= 0)
            throw new MotionException($"{Name}: 速度/加减速度必须大于 0", 2004);

        _group.EnqueueSingleAxis(this, posMm, velMmS, accMmS2, decMmS2);
    }

    /// <summary>速度模式（JOG）。按给定速度一直走，直到 Stop —— 与点位运动的区别是没有终点。</summary>
    public void MoveVelocity(double velMmS, double accMmS2, double decMmS2)
    {
        EnsureReady();
        if (Math.Abs(velMmS) < 1e-9)
            throw new MotionException($"{Name}: 速度不能为 0", 2004);
        _group.StartVelocity(this, velMmS, accMmS2, decMmS2);
    }

    /// <summary>停止。emergency = true 立即断速并清缓冲；false 让当前段减速走完（仍在缓冲里的段被丢弃）。</summary>
    public void Stop(bool emergency = false) => _group.Stop(emergency);

    /// <summary>清空该轴所在插补组的缓冲。急停后必须调，否则残留指令会被继续执行。</summary>
    public void ClearFifo() => _group.Clear();

    /// <summary>把当前位置改写为指定值。回零成功、或界面"归位"时调用。</summary>
    public void SetPosition(double posMm) => _group.SetPosition(this, posMm);

    /// <summary>
    /// 下指令前的准入检查：报警未复位、伺服未使能，都直接抛 MotionException。
    /// 真实卡也这样 —— 报警状态下发的运动指令会被直接拒绝（返回错误码），
    /// 而不是"默默接受然后不动"，那样上层会以为在跑，很难排查。
    /// </summary>
    private void EnsureReady()
    {
        if (Alarm)
            throw new MotionException($"{Name}: 轴处于报警状态，需先复位", 2001);
        if (!ServoEnabled)
            throw new MotionException($"{Name}: 伺服未使能", 2002);
    }
}
