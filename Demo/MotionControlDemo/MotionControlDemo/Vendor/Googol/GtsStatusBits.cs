namespace MotionControlDemo.Vendor.Googol;

/// <summary>
/// 固高 32 位轴状态字（GT_GetSts 的返回值）的位定义。
///
/// 为什么要把位定义单独做成一个 [Flags] 枚举？
///   · 固高不给你 ServoOn / Moving / Alarm 这种"语义"，只给一个字，语义得自己解；
///   · 写成枚举以后，日志里可以打 "Alarm | ServoOn | PlanningMoving"，比一堆魔数 0x0000_0602 好读；
///   · 最重要的是：<b>这一套位定义能把 IAxis 的四个属性一对一映射出来</b>，
///     这是三家卡里抽象层贴得最紧的一家 —— 也是"抽象层不是凭空设计的，是从各家能力里提炼的"这个说法的证据。
///
/// ⚠ 位定义以固高手册的"轴状态"章节为准；网络型（GTN_）基本一致，个别位（如平滑停止）有增补。
/// </summary>
[Flags]
public enum GtsStatusBits
{
    /// <summary>无任何位。</summary>
    None = 0,

    /// <summary>bit0：规划器正在运行（部分系列）= 规划运动。和 bit10 语义相近，不同型号取值不同，接卡时以手册为准。</summary>
    PlanningRunningBit0 = 1 << 0,

    /// <summary>bit1：驱动器报警（伺服 ALM 信号）。→ <c>AxisState.Error</c>。</summary>
    DriveAlarm = 1 << 1,

    /// <summary>bit2：保留 / 型号相关。</summary>
    Reserved2 = 1 << 2,

    /// <summary>bit3：保留 / 型号相关。</summary>
    Reserved3 = 1 << 3,

    /// <summary>bit4：跟随误差越限（这个轴已经"跑丢"了）。→ 也是 <c>Error</c>，但原因不同，要分开记日志。</summary>
    FollowingErrorOut = 1 << 4,

    /// <summary>bit5：正向硬限位。</summary>
    PositiveLimit = 1 << 5,

    /// <summary>bit6：负向硬限位。</summary>
    NegativeLimit = 1 << 6,

    /// <summary>bit7：由 IO 触发的平滑停止。</summary>
    IoSmothStop = 1 << 7,

    /// <summary>bit8：由 IO 触发的紧急停止。</summary>
    IoEmergencyStop = 1 << 8,

    /// <summary>bit9：伺服使能。→ <c>IAxis.ServoOn</c>。</summary>
    ServoOn = 1 << 9,

    /// <summary>bit10：规划运动中（缓冲区里还有段，或当前段没跑完）。→ <c>!IAxis.PlanDone</c>。</summary>
    PlanningMoving = 1 << 10,

    /// <summary>
    /// bit11：电机到位 —— 规划器已静止 <b>且</b> 跟随误差在到位带宽（GTN_SetAxisBand 设的值）内
    /// <b>保持</b>设定时间后置 1。→ <c>IAxis.InPosition</c>。
    /// 注意它比"规划结束"严格得多，这才是上位机该等的那个位。
    /// </summary>
    InPosition = 1 << 11
}

/// <summary>状态字的小工具：把 32 位整数翻成人能看的一段话。</summary>
public static class GtsStatus
{
    /// <summary>判断某一位是否为 1。</summary>
    public static bool Has(int status, GtsStatusBits bit) => (status & (int)bit) != 0;

    /// <summary>
    /// 把状态字翻成 "ServoOn | PlanningMoving | InPosition" 这种形式，只列置位的项。
    /// 没有置位时返回 "None"（不是空串，空串在日志里看起来像"忘了打"）。
    /// </summary>
    public static string Describe(int status)
    {
        var sb = new System.Text.StringBuilder();
        foreach (GtsStatusBits bit in Enum.GetValues<GtsStatusBits>())
        {
            if (bit == GtsStatusBits.None) continue;
            if (!Has(status, bit)) continue;
            if (sb.Length > 0) sb.Append(" | ");
            sb.Append(bit);
        }
        return sb.Length == 0 ? "None" : sb.ToString();
    }

    /// <summary>
    /// 轴掩码：轴号 → GT_Update / GT_Stop 用的位掩码。
    /// 轴 0 → bit0 → 1；轴 1 → bit1 → 2。**注意不是直接用轴号**，这是新手最容易写错的一处。
    /// </summary>
    public static short Mask(int axisId) => (short)(1 << axisId);
}