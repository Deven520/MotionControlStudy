namespace MotionControlDemo.Simulator;

/// <summary>
/// 一条待执行的指令段：从 Start[] 走到 End[]，长度按欧氏距离算。
/// N 个轴共享同一条段 —— 插补的本质就是"多轴按同一时间轴走完同一条路径"。
/// </summary>
public sealed class Segment
{
    /// <summary>起点坐标（mm），长度 = 插补组内的轴数。</summary>
    public double[] Start { get; }

    /// <summary>终点坐标（mm），与 Start 同维度。</summary>
    public double[] End { get; }

    /// <summary>本段限速（mm/s）。</summary>
    public double VMax { get; }

    /// <summary>加速度（mm/s²）。</summary>
    public double Acc { get; }

    /// <summary>减速度（mm/s²）。</summary>
    public double Dec { get; }

    /// <summary>路径长度（mm）。多轴取欧氏距离 —— 插补的本质就是各轴按同一时间轴、同一比例走完。</summary>
    public double Length { get; }

    /// <summary>段标签，仅用于调试显示。</summary>
    public string Tag { get; }

    /// <summary>
    /// 构造一条段，并顺带算出路径长度（各轴位移的欧氏距离）。
    /// 长度在建段时就定死，因为后续的速度规划、前瞻扫描、插补比例都依赖它。
    /// </summary>
    public Segment(double[] start, double[] end, double vMax, double acc, double dec, string tag = "")
    {
        if (start.Length != end.Length)
            throw new ArgumentException("起点与终点维度不一致");

        Start = start;
        End = end;
        VMax = vMax;
        Acc = acc;
        Dec = dec;
        Tag = tag;

        double sum = 0;
        for (int i = 0; i < start.Length; i++)
        {
            double d = end[i] - start[i];
            sum += d * d;
        }
        Length = Math.Sqrt(sum);
    }
}
