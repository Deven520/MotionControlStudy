namespace MotionControlDemo.Abstractions;

/// <summary>
/// 轴的可选能力。用"能力集"而不是"每加一个厂商就往 IAxis 里塞一个成员"，
/// 是为了让业务层能**按能力降级**，而不是让适配器假装自己什么都会。
///
/// 典型场景：雷赛脉冲卡不开编码器回读时根本没有跟随误差，
/// 适配器要是硬返回 0.0000，界面就会骗你说"到位了"。
/// 正确做法是这里是 None，界面显示 "—"。
/// </summary>
[Flags]
public enum AxisCapabilities
{
    /// <summary>什么都不支持（只支持最基本的点位运动）。</summary>
    None = 0,

    /// <summary>
    /// 有编码器回读 → <see cref="IAxis.ActualPos"/> / <see cref="IAxis.FollowingError"/> 有意义。
    /// 固高有 GTN_GetAxisError，雷赛开编码器时用 dmc_get_encoder_position_unit，正运动可读 MPOS。
    /// </summary>
    ClosedLoopFeedback = 1 << 0,

    /// <summary>卡内能判软限位（雷赛 dmc_set_softlimit / 固高 GT_SetSoftLimit），越界由卡兜住。</summary>
    SoftLimit = 1 << 1,

    /// <summary>伺服使能靠 IO 或对象字典，而不是运动 API（脉冲卡基本都是这一类）。</summary>
    ServoEnableByIo = 1 << 2,

    /// <summary>能查询"卡内缓冲还剩几段"。固高有 GT_PtSpace；雷赛连续插补要自己数。</summary>
    BufferSpaceQuery = 1 << 3,

    /// <summary>位置比较输出（色标、飞拍、点胶开关胶都靠它）。</summary>
    PositionCompare = 1 << 4,

    /// <summary>探针锁存：外部信号一到就把编码器位置抓下来。</summary>
    ProbeLatch = 1 << 5,

    /// <summary>仿真卡的全部能力：它什么都能给，因为它自己就是物理世界。</summary>
    All = ClosedLoopFeedback | SoftLimit | ServoEnableByIo | BufferSpaceQuery | PositionCompare | ProbeLatch
}