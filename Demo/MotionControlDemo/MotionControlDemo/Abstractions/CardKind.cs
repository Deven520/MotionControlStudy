namespace MotionControlDemo.Abstractions;

/// <summary>
/// 控制卡厂商/型号标识。业务层只把它当"配置项"，永远不 switch 它去做业务分支 ——
/// 一旦你在业务里写了 if (kind == Leadshine)，分层就白做了。
/// 它只应该出现在两处：工厂（创建适配器）和界面（下拉框）。
/// </summary>
public enum CardKind
{
    /// <summary>内置仿真卡：纯 C# 模拟，不需要任何硬件，用来开发界面和跑自检。</summary>
    Simulated = 0,

    /// <summary>雷赛 DMC 系列脉冲卡（LTDMC.dll，dmc_ 前缀）。</summary>
    LeadshineDmc = 1,

    /// <summary>固高 GTS/GTN 系列（gts.dll / GT_ 前缀）。接的是影子层：单位是脉冲，点位必须 GT_Update。</summary>
    GoogolGts = 2,

    /// <summary>正运动 ZMC 系列（zauxdll.dll / ZAux_ 前缀）。接的是影子层：以 Basic 命令为本体，以太网连接。</summary>
    Zmotion = 3
}