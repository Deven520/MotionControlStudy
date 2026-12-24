using System.Runtime.CompilerServices;
using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Cards;

/// <summary>
/// "尚未实现的厂商卡"基类：把 <see cref="IMotionCard"/> 的每个成员都实现成"抛异常 + 说清楚该去哪儿看"。
///
/// 为什么留这种空壳？
///   ① 工厂和界面可以安心列出"固高 / 正运动"，不用写一堆 if；
///   ② 它就是一张"待填的表"—— 每个成员下面写着该厂商对应哪个函数，
///      照着 <c>厂商API对照表.md</c> 把 LeadshineDmcCard 复制一份改名替换，就能接下一家。
///
/// 一个厂商真正要写的只有两个文件：<c>XxxCard.cs</c>（组）和 <c>XxxAxis.cs</c>（轴），
/// 加上 <c>Vendor/Xxx</c> 下的影子接口 + 影子实现。其余全是共享的。
///
/// 现状：雷赛、固高、正运动三家都已实现（各自有影子层，能无硬件跑通），
/// 所以这个基类目前<b>没有子类</b> —— 留着是给"第四家"用的：先继承它把界面和工厂跑通，
/// 再一个成员一个成员地按对照表填实。
/// </summary>
public abstract class UnimplementedCard : IMotionCard
{
    /// <summary>厂商名，用于报错文案（"固高 GTS" / "正运动 ZMC"）。</summary>
    protected abstract string VendorName { get; }

    /// <summary>身份。</summary>
    public abstract CardKind Kind { get; }

    /// <summary>空壳没有影子层之分。</summary>
    public bool IsShadow => false;

    /// <summary>界面显示名。</summary>
    public string DisplayName => $"{VendorName}（未实现）";

    /// <summary>控制周期占位。</summary>
    public double CommandPeriodMs => 1.0;

    /// <summary>永远不会运行。</summary>
    public bool IsEngineRunning => false;

    /// <summary>没有轴。</summary>
    public IReadOnlyList<IAxis> Axes => Array.Empty<IAxis>();

    /// <summary>圆弧离散弦高占位。</summary>
    public double ChordTolerance { get; set; } = 0.02;

    /// <summary>取轴：直接抛"未实现"。</summary>
    public IAxis GetAxis(int axisId) => throw NotYet();

    /// <summary>开卡：未实现。固高对应 GT_Open + GT_LoadConfig + GT_ClrSts。</summary>
    public void StartEngine() => throw NotYet();

    /// <summary>关卡：未实现。</summary>
    public void StopEngine() => throw NotYet();

    /// <summary>直线插补：未实现。固高对应 GT_LnXY，正运动对应 ZAux_Direct_... 的插补命令。</summary>
    public bool Line2D(int[] axes, double x, double y, double vel, double acc, double dec,
                       CancellationToken ct = default) => throw NotYet();

    /// <summary>圆弧插补：未实现。固高对应 GT_ArcXYC（圆心 + 终点 + 方向）。</summary>
    public void Arc2D(int[] axes, double cx, double cy, double ex, double ey,
                      ArcDirection dir, double vel, double acc, double dec) => throw NotYet();

    /// <summary>缓冲余量：未实现。固高对应 GT_PtSpace。</summary>
    public int GroupFifoFree(int[] axes) => throw NotYet();

    /// <summary>缓冲占用：未实现。</summary>
    public int GroupFifoCount(int[] axes) => throw NotYet();

    /// <summary>清缓冲：未实现。固高对应 GT_BufClear / GT_Stop。</summary>
    public void ClearGroupFifo(int[] axes) => throw NotYet();

    /// <summary>缓冲深度：未实现（真卡大多不可配）。</summary>
    public void SetFifoCapacity(int capacity) => throw NotYet();

    /// <summary>停所有轴：未实现。固高对应 GT_Stop，正运动对应 ZAux_Direct_Single_Cancel。</summary>
    public void StopAll(bool emergency) => throw NotYet();

    /// <summary>清报警：未实现。固高对应 GT_ClrSts。</summary>
    public void ResetAlarms() => throw NotYet();

    /// <summary>什么资源都没占，Dispose 无害。</summary>
    public void Dispose() { }

    /// <summary>统一的"未实现"异常。带上方法名，一眼知道卡在哪一步。</summary>
    protected MotionException NotYet([CallerMemberName] string op = "")
        => new($"{VendorName} 适配器尚未实现（{op}）。映射关系见 Demo/MotionControlDemo/厂商API对照表.md", 5001);
}