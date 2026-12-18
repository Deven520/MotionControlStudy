namespace MotionControlDemo.Abstractions;

/// <summary>
/// 单位换算的唯一入口。
/// 业务层永远只看到 mm / mm·s⁻¹ / mm·s⁻²，pulse 只在适配器里出现。
/// </summary>
public sealed class MotionUnits
{
    /// <summary>每毫米对应的脉冲数（脉冲当量的倒数）。</summary>
    public double PulsesPerMm { get; }

    /// <summary>编码器位数，仅用于展示。</summary>
    public int EncoderBits { get; }

    /// <summary>丝杠导程 / 每转行程（mm）。</summary>
    public double PitchMm { get; }

    /// <summary>电子齿轮比（电机转 / 丝杠转）。</summary>
    public double GearRatio { get; }

    /// <summary>
    /// 直接给定脉冲当量构造。一般不用它，改用 <see cref="FromMechanics"/> 从机械参数推。
    /// </summary>
    public MotionUnits(double pulsesPerMm, int encoderBits = 17, double pitchMm = 10, double gearRatio = 1.0)
    {
        if (pulsesPerMm <= 0) throw new ArgumentOutOfRangeException(nameof(pulsesPerMm));
        PulsesPerMm = pulsesPerMm;
        EncoderBits = encoderBits;
        PitchMm = pitchMm;
        GearRatio = gearRatio;
    }

    /// <summary>
    /// 按机械参数推算脉冲当量：
    /// pulsesPerMm = 2^bits × 齿轮比 / 每转行程
    /// </summary>
    public static MotionUnits FromMechanics(int encoderBits, double pitchMm, double gearRatio = 1.0)
    {
        if (pitchMm <= 0) throw new ArgumentOutOfRangeException(nameof(pitchMm));
        if (gearRatio <= 0) throw new ArgumentOutOfRangeException(nameof(gearRatio));
        double ppr = Math.Pow(2, encoderBits) * gearRatio;
        return new MotionUnits(ppr / pitchMm, encoderBits, pitchMm, gearRatio);
    }

    /// <summary>毫米 → 脉冲（四舍五入到整脉冲）。下发位置指令前必须过这一关。</summary>
    public int MmToPulse(double mm) => (int)Math.Round(mm * PulsesPerMm);

    /// <summary>脉冲 → 毫米。读回编码器位置后用它还原成 mm，业务层才看得到人类单位。</summary>
    public double PulseToMm(long pulse) => pulse / PulsesPerMm;

    /// <summary>mm/s → pulse/s。下发速度指令用。</summary>
    public int MmPerSecToPulsePerSec(double mmPerSec) => (int)Math.Round(mmPerSec * PulsesPerMm);

    /// <summary>给定速度下需要的脉冲频率（Hz），用来校核控制卡的输出上限。</summary>
    public double PulseFrequencyHz(double mmPerSec) => mmPerSec * PulsesPerMm;

    /// <summary>给界面显示的一行说明文字，例如"13,107.2 pulse/mm（17 位编码器，导程 10 mm，齿轮比 1）"。</summary>
    public override string ToString() =>
        $"{PulsesPerMm:N1} pulse/mm（{EncoderBits} 位编码器，导程 {PitchMm} mm，齿轮比 {GearRatio}）";
}
