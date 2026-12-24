using MotionControlDemo.Abstractions;
using MotionControlDemo.Simulator;
using MotionControlDemo.Vendor.Googol;
using MotionControlDemo.Vendor.Leadshine;
using MotionControlDemo.Vendor.Zmotion;

namespace MotionControlDemo.Cards;

/// <summary>
/// 控制卡工厂。整个项目里**只有这里**知道"某个枚举值对应哪个具体类"。
///
/// 这一行 switch 是必要的恶：总得有个地方把配置翻译成对象。
/// 关键是别让它扩散 —— 业务层（MotionService、ViewModel）、界面都只认 <see cref="IMotionCard"/>，
/// 一旦你在别处写了 <c>kind == CardKind.LeadshineDmc</c>，分层就漏了。
///
/// 三家现在都接影子层，所以<b>无硬件就能跑</b>，界面下拉框切一下就能对比调用序列。
/// 接真机时只改下面三个括号里的 API 实现类，适配器和业务代码一行都不用动。
/// </summary>
public static class MotionCardFactory
{
    /// <summary>按类型建卡。默认全部接影子层；接真机时把 ShadowApi 换成对应的 RealApi 即可。</summary>
    public static IMotionCard Create(CardKind kind) => kind switch
    {
        CardKind.Simulated => new SimulatedCard(),

        // 雷赛：接真卡时换成 new LeadshineDmcCard(new LeadshineRealApi())
        CardKind.LeadshineDmc => new LeadshineDmcCard(new LeadshineShadowApi()),

        // 固高：接真卡时换成 new GoogolGtsCard(new GoogolRealApi())
        CardKind.GoogolGts => new GoogolGtsCard(new GoogolShadowApi()),

        // 正运动：接真卡时换成 new ZmotionCard(new ZmotionRealApi())
        CardKind.Zmotion => new ZmotionCard(new ZmotionShadowApi()),

        _ => throw new MotionException($"未知的控制卡类型：{kind}", 5002)
    };

    /// <summary>下拉框里的显示文字。把这家的"性格"写进去，选之前就知道会看到什么。</summary>
    public static string Describe(CardKind kind) => kind switch
    {
        CardKind.Simulated => "仿真卡（内置，无需硬件）",
        CardKind.LeadshineDmc => "雷赛 DMC（影子层 · dmc_ · 加减速给时间）",
        CardKind.GoogolGts => "固高 GTS（影子层 · GT_ · 脉冲单位 · 必须 Update）",
        CardKind.Zmotion => "正运动 ZMC（影子层 · ZAux_ · 以太网 · 发 BASIC）",
        _ => kind.ToString()
    };
}