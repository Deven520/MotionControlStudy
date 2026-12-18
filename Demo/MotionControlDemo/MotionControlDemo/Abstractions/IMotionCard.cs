namespace MotionControlDemo.Abstractions;

/// <summary>圆弧方向。注意判断方向时要用"扫过的角度"，不能只看起点终点 —— 同样的两点可以逆时针也可以顺时针。</summary>
public enum ArcDirection
{
    /// <summary>顺时针（角度递减）。</summary>
    Cw,

    /// <summary>逆时针（角度递增）。</summary>
    Ccw
}

/// <summary>
/// 控制卡抽象。在这个 demo 里只有一张卡、一个插补组（X/Y 两轴）。
/// 真实项目里一个组通常是 2~3 个轴（XY、XYZ），组内轴共享一个插补器。
/// </summary>
public interface IMotionCard : IDisposable
{
    /// <summary>控制周期（ms）。真实卡常见 1 ms，高速卡 0.25~0.5 ms。</summary>
    double CommandPeriodMs { get; }

    /// <summary>实时引擎是否在运行。相当于"卡已打开 + 周期任务已启动"。</summary>
    bool IsEngineRunning { get; }

    /// <summary>卡上的所有轴。业务层遍历它做使能、复位等批量操作。</summary>
    IReadOnlyList<IAxis> Axes { get; }

    /// <summary>按轴号取轴。轴号不存在时抛 MotionException（而不是返回 null 让上层空引用）。</summary>
    IAxis GetAxis(int axisId);

    /// <summary>启动控制卡的实时引擎（相当于打开卡 + 开始跑周期任务）。</summary>
    void StartEngine();

    /// <summary>停止实时引擎并等待线程退出。关程序、切卡时必须调，否则线程会一直占着。</summary>
    void StopEngine();

    /// <summary>
    /// 二维直线插补（绝对坐标，mm）。缓冲满时阻塞，直到有空位或取消。
    /// 返回 false 表示被取消、该段没有投递（调用方应停止继续下发）。
    ///
    /// 真实卡 SDK 这里通常返回错误码（0 = 成功，非 0 = 缓冲满/参数越界），
    /// 上位机拿到"忙"要自己退避重试 —— 用返回值而不是异常，正是因为"忙"是常态不是故障。
    /// </summary>
    bool Line2D(int[] axes, double x, double y, double vel, double acc, double dec,
                CancellationToken ct = default);

    /// <summary>二维圆弧插补（圆心 + 终点 + 方向）。半径给法在近半圆时数值不稳定，优先用圆心给法。</summary>
    void Arc2D(int[] axes, double cx, double cy, double ex, double ey,
               ArcDirection dir, double vel, double acc, double dec);

    /// <summary>组缓冲区剩余可写入的段数。生产者靠它做"边执行边补"。</summary>
    int GroupFifoFree(int[] axes);

    /// <summary>组缓冲区内待执行的段数。</summary>
    int GroupFifoCount(int[] axes);

    /// <summary>清空组缓冲。急停后必须调，否则卡会继续执行残留指令。</summary>
    void ClearGroupFifo(int[] axes);

    /// <summary>圆弧离散时的弦高误差（mm），越小段越多。</summary>
    double ChordTolerance { get; set; }
}
