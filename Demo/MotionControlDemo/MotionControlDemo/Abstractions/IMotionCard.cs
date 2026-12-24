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
    /// <summary>卡的身份（厂商/型号）。只供工厂与界面显示，业务代码不许拿它做分支。</summary>
    CardKind Kind { get; }

    /// <summary>
    /// true = 这张卡背后是"影子层"（纯 C# 模拟厂商 API），false = 真机。
    /// 同一个适配器类可以跑在两种模式上，这是本项目能"无硬件学真卡 API"的关键。
    /// </summary>
    bool IsShadow { get; }

    /// <summary>界面上显示的一行说明，例如"雷赛 DMC（影子）· dmc_ 系列 · unit = mm"。</summary>
    string DisplayName { get; }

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

    /// <summary>
    /// 设置卡内缓冲深度（段）。仿真卡可以随便改（它是软件队列）；
    /// 真实卡的缓冲深度由型号决定，适配器收到这个调用只能记日志 + 忽略 ——
    /// 这正是"仿真能演示、真卡不能配"的一处差别，别在上层写死依赖它。
    /// </summary>
    void SetFifoCapacity(int capacity);

    /// <summary>停掉所有轴。相当于"组级急停"：先停住再清缓冲，顺序不能反。</summary>
    void StopAll(bool emergency);

    /// <summary>清轴报警标志。只清标志，不自动重新使能 —— 使能要单独调。</summary>
    void ResetAlarms();

    /// <summary>圆弧离散时的弦高误差（mm），越小段越多。</summary>
    double ChordTolerance { get; set; }
}
