namespace MotionControlDemo.Simulator;

/// <summary>
/// 梯形（或三角形）速度规划器。
///
/// 给定：段长、限速、加减速度、入口速度、出口速度
/// 求：s(t) —— 任意时刻沿路径已走的距离。
///
/// 为什么不简单用"匀速"？因为真实控制卡每段都要做加减速规划，
/// 而入口/出口速度决定了段与段之间会不会停顿：
///   - 出口速度 = 0  → 段末必须减速到停止（缓冲区空了就是这个行为）
///   - 出口速度 = v  → 段间平滑衔接（缓冲里有下一段）
/// 这个差别就是"接刀痕"的根源。
/// </summary>
public sealed class TProfile
{
    /// <summary>本段路径长度（mm）。</summary>
    public double Length { get; }

    /// <summary>本段限速（mm/s）。来自指令里的 vel，卡会用参数上限再夹一次。</summary>
    public double VMax { get; }

    /// <summary>加速度（mm/s²）。</summary>
    public double Acc { get; }

    /// <summary>减速度（mm/s²）。允许和加速度不同 —— 很多工艺要求"慢加速、快刹车"。</summary>
    public double Dec { get; }

    /// <summary>入口速度（mm/s），即上一段的出口速度。0 表示从静止起步。</summary>
    public double VEntry { get; }

    /// <summary>出口速度（mm/s）。0 表示本段末必须停住；非 0 才能和下段无缝衔接。</summary>
    public double VExit { get; }

    /// <summary>段内实际达到的峰值速度（mm/s）。够长就是 VMax，太短就退化成三角形，比 VMax 小。</summary>
    public double VPeak { get; private set; }

    /// <summary>加速段时长（s）。</summary>
    public double TAcc { get; private set; }

    /// <summary>匀速段时长（s）。三角形规划时为 0。</summary>
    public double TConst { get; private set; }

    /// <summary>减速段时长（s）。</summary>
    public double TDec { get; private set; }

    /// <summary>本段总时长（s）= TAcc + TConst + TDec。整条轨迹的耗时就是各段之和。</summary>
    public double TotalTime => TAcc + TConst + TDec;

    /// <summary>加速段走过的距离（mm）。</summary>
    public double AccDist { get; private set; }

    /// <summary>匀速段走过的距离（mm）。</summary>
    public double ConstDist { get; private set; }

    /// <summary>减速段走过的距离（mm）。</summary>
    public double DecDist { get; private set; }

    /// <summary>实际使用的减速度（退化情形下会临时加大）。</summary>
    public double DecEffective { get; private set; }

    /// <summary>
    /// 构造即规划。构造过程中会做两件事：
    /// ① 把 VExit 压到"本段长度内从 VEntry 能达到的速度"以内，避免解出负时间；
    /// ② 判断是梯形（够长、有匀速段）还是三角形（太短、加速完立刻减速）。
    /// </summary>
    public TProfile(double length, double vMax, double acc, double dec, double vEntry, double vExit)
    {
        Length = Math.Max(0, length);
        VMax = Math.Max(1e-6, vMax);
        Acc = Math.Max(1e-3, acc);
        Dec = Math.Max(1e-3, dec);
        DecEffective = Dec;
        VEntry = Math.Clamp(vEntry, 0, VMax);
        VExit = Math.Clamp(vExit, 0, VMax);

        // 物理约束：段长不足以把速度从 VEntry 加速到 VExit 时，VExit 必须下调，
        // 否则后面的规划会解出"负时间"。这是短段（圆弧离散段）最容易踩的坑。
        double reachable = Math.Sqrt(VEntry * VEntry + 2 * Acc * Length);
        if (VExit > reachable) VExit = reachable;

        Compute();
    }

    /// <summary>
    /// 真正解算三段式（加速 / 匀速 / 减速）。构造末尾调一次，之后本对象只读。
    ///
    /// 两种情形：
    /// ① 距离够 → 能加到 VMax，中间有匀速段（梯形）；
    /// ② 距离不够 → 加速到某个 VPeak 就得立刻减速（三角形）。
    /// 两种情况统一用同一组 DistanceAt / VelocityAt 公式对外提供结果，
    /// 所以调用方不需要关心是哪一种。
    /// </summary>
    private void Compute()
    {
        if (Length <= 1e-9)
        {
            VPeak = 0;
            TAcc = TConst = TDec = 0;
            AccDist = ConstDist = DecDist = 0;
            return;
        }

        // 情形一：能加速到限速，中间有匀速段
        double dAcc = (VMax * VMax - VEntry * VEntry) / (2 * Acc);
        double dDec = (VMax * VMax - VExit * VExit) / (2 * Dec);

        if (dAcc + dDec <= Length)
        {
            VPeak = VMax;
            AccDist = dAcc;
            DecDist = dDec;
            ConstDist = Length - dAcc - dDec;
            TAcc = (VMax - VEntry) / Acc;
            TDec = (VMax - VExit) / Dec;
            TConst = ConstDist / VMax;
            return;
        }

        // 情形二：距离不够，三角形，求可达峰值
        double vp2 = (2 * Length + VEntry * VEntry / Acc + VExit * VExit / Dec) / (1.0 / Acc + 1.0 / Dec);
        double vp = Math.Sqrt(Math.Max(0, vp2));

        if (vp >= Math.Max(VEntry, VExit) - 1e-9)
        {
            VPeak = vp;
            AccDist = (vp * vp - VEntry * VEntry) / (2 * Acc);
            DecDist = (vp * vp - VExit * VExit) / (2 * Dec);
            ConstDist = 0;
            TAcc = (vp - VEntry) / Acc;
            TDec = (vp - VExit) / Dec;
            TConst = 0;
            return;
        }

        // 情形三：入口速度已高于段内可达峰值 —— 只能全程减速
        // （VExit 已在构造时被压到可达范围内，所以这里 VEntry >= VExit 恒成立）
        double decNeeded = (VEntry * VEntry - VExit * VExit) / (2 * Length);
        DecEffective = Math.Max(1e-3, decNeeded);
        VPeak = VEntry;
        AccDist = 0;
        ConstDist = 0;
        DecDist = Length;
        TAcc = 0;
        TConst = 0;
        TDec = Math.Max(0, (VEntry - VExit) / DecEffective);
    }

    /// <summary>t 时刻沿路径已走的距离（mm）。</summary>
    public double DistanceAt(double t)
    {
        if (t <= 0) return 0;
        if (t >= TotalTime) return Length;

        if (t < TAcc)
            return VEntry * t + 0.5 * Acc * t * t;

        t -= TAcc;
        if (t < TConst)
            return AccDist + VPeak * t;

        t -= TConst;
        double d = AccDist + ConstDist + VPeak * t - 0.5 * DecEffective * t * t;
        return Math.Clamp(d, 0, Length);
    }

    /// <summary>t 时刻的速度（mm/s）。</summary>
    public double VelocityAt(double t)
    {
        if (t <= 0) return VEntry;
        if (t >= TotalTime) return VExit;

        if (t < TAcc) return VEntry + Acc * t;

        t -= TAcc;
        if (t < TConst) return VPeak;

        t -= TConst;
        return Math.Max(VExit, VPeak - DecEffective * t);
    }
}
