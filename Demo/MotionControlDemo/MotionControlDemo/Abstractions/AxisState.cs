namespace MotionControlDemo.Abstractions;

/// <summary>
/// 轴状态。注意：真实控制卡的状态字比这四个多得多，
/// 这里只保留业务层真正需要区分的四种。
/// </summary>
public enum AxisState
{
    /// <summary>伺服未使能，不能下发运动指令。</summary>
    Disabled,

    /// <summary>已使能、可接受指令。</summary>
    Ready,

    /// <summary>有规划在执行（不等于电机在动）。</summary>
    Moving,

    /// <summary>报警：跟随误差超限、限位、驱动器故障等。</summary>
    Error
}
