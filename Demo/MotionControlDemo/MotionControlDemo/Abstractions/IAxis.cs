namespace MotionControlDemo.Abstractions;

/// <summary>
/// 单轴抽象。真实项目里这个接口由各厂商适配器实现（LeadshineAxis / GoogolAxis / ...），
/// 业务代码只依赖这个接口。
/// </summary>
public interface IAxis
{
    /// <summary>轴号（卡内物理轴号，从 0 开始）。</summary>
    int AxisId { get; }

    /// <summary>轴名，用于界面和日志（"X" / "Y"）。</summary>
    string Name { get; }

    /// <summary>该轴的单位换算器（脉冲当量）。业务层不必自己算脉冲。</summary>
    MotionUnits Units { get; }

    /// <summary>
    /// 该轴具备哪些可选能力。业务层（尤其是界面）必须按它降级：
    /// 没有 <see cref="AxisCapabilities.ClosedLoopFeedback"/> 就别显示跟随误差，显示 "—"。
    /// 这一条是多厂商适配里最容易被忽略、又最容易骗人的地方。
    /// </summary>
    AxisCapabilities Capabilities { get; }

    /// <summary>软限位下限（mm）。由机械行程决定，越界指令在卡内就被拒绝。</summary>
    double SoftLimitMin { get; }

    /// <summary>软限位上限（mm）。</summary>
    double SoftLimitMax { get; }

    /// <summary>伺服是否已使能。未使能时下发指令直接抛异常，而不是"静默不动"。</summary>
    bool ServoOn { get; }

    /// <summary>轴状态：未使能 / 就绪 / 运动中 / 报警。</summary>
    AxisState State { get; }

    /// <summary>规划是否结束（缓冲空且当前段执行完）。注意：不等于电机到位。</summary>
    bool PlanDone { get; }

    /// <summary>到位：规划结束 且 跟随误差进入窗口。</summary>
    bool InPosition { get; }

    /// <summary>到位判定窗口（mm）。跟随误差绝对值小于它才算到位，常取 0.01 mm。</summary>
    double InPositionWindow { get; }

    /// <summary>指令位置（mm）。</summary>
    double CommandPos { get; }

    /// <summary>实际位置（mm），来自编码器。</summary>
    double ActualPos { get; }

    /// <summary>跟随误差 = 指令位置 − 实际位置（mm）。</summary>
    double FollowingError { get; }

    /// <summary>跟随误差报警阈值（mm）。超了立即断使能 —— 真实驱动的"位置偏差过大"。</summary>
    double FollowingErrorLimit { get; }

    /// <summary>沿路径的当前速度（mm/s）。</summary>
    double CommandVel { get; }

    /// <summary>伺服使能 / 断使能。报警未复位时使能会抛异常。</summary>
    void ServoEnable(bool on);

    /// <summary>点位运动（单轴 PTP）。</summary>
    void MoveAbsolute(double posMm, double velMmS, double accMmS2, double decMmS2);

    /// <summary>速度模式：按速度一直走，直到 Stop。</summary>
    void MoveVelocity(double velMmS, double accMmS2, double decMmS2);

    /// <summary>停止。emergency = true 立即断速并清缓冲；false 让当前段按规划减速走完。</summary>
    void Stop(bool emergency = false);

    /// <summary>清空该轴所在组的指令缓冲（急停后必须清，否则会继续执行残留指令）。</summary>
    void ClearFifo();

    /// <summary>把当前位置设为指定值（回零成功后必须调用）。</summary>
    void SetPosition(double posMm);
}
