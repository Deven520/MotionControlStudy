namespace MotionControlDemo.Simulator;

/// <summary>
/// 伺服跟随模型：实际位置对指令位置做一阶滞后。
///
/// 为什么用一阶滞后而不是直接等于指令？
/// 因为真实伺服的速度环是有限带宽的，指令位置突变时必须"追"一段时间。
/// 稳态跟随误差 ≈ v × τ：
///     v = 100 mm/s，τ = 5 ms  →  e_ss ≈ 0.5 mm
/// 这个数字和真实伺服（Kv ≈ 200 /s）是一个量级，所以能用来演示"跟随误差超差"。
/// </summary>
public sealed class ServoModel
{
    /// <summary>等效时间常数（秒）。τ 越小跟随越好，对应速度环带宽越高。</summary>
    public double TauSeconds { get; set; } = 0.005;

    /// <summary>当前实际位置（mm）。这是伺服"追"出来的值，永远落后于指令位置。</summary>
    public double Actual { get; set; }

    /// <summary>把实际位置对齐到给定值。上电、回零、报警复位后必须调用，否则会凭空产生一次巨大跟随误差。</summary>
    public void Reset(double value) => Actual = value;

    /// <summary>推进一个控制周期，返回新的实际位置。</summary>
    public double Step(double command, double dt)
    {
        if (dt <= 0) return Actual;
        double alpha = dt / (TauSeconds + dt);
        Actual += (command - Actual) * alpha;
        return Actual;
    }
}
