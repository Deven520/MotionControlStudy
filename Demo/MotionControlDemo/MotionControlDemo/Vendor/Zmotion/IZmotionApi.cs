namespace MotionControlDemo.Vendor.Zmotion;

/// <summary>
/// 正运动 ZMC 系列（zauxdll.dll，<c>ZAux_</c> 前缀）的**影子层接口**。
///
/// 正运动和雷赛、固高不是同一个"物种"，这一点必须先想明白，否则会一直别扭：
///
/// 1. <b>它本质上是一个跑 BASIC（RTBasic）程序的控制器</b>。
///    <c>ZAux_Direct_Single_MoveAbs</c> 这类函数内部只做一件事：拼一句 <c>MOVEABS(100)</c>
///    发给控制器（官方文档原话：ZAux 库是直接利用 BASIC 命令通过 ZAux_Execute / ZAux_DirectCommand 发送到控制器上）。
///    所以：
///      · 用"直接方式"（ZAux_DirectCommand）时，参数<b>必须是具体数值</b>，不能是表达式；
///      · 用"缓冲方式"（ZAux_Execute）时可以写表达式，但慢一些；
///      · 任何没被封装的命令，你都可以自己拼字符串发下去 —— 这是它和其它两家最大的不同。
///
/// 2. <b>单位换算是控制器做的</b>。用 <see cref="SetUnits"/> 告诉它"1 个用户单位 = 多少脉冲"，
///    之后的 DPOS / MPOS / SPEED / ACCEL <b>全是用户单位</b>。
///    对比：雷赛用 dmc_set_equiv 同样把换算交给卡；固高只认脉冲，换算必须在上位机做。
///    三家三种做法，这才是"适配层"真正要吸收的差异。
///
/// 3. <b>没有"坐标系"概念</b>。轴号是全局的，插补就是"给一组轴号 + 一组目标"（MOVEABS）。
///    雷赛有 crd、固高有 crd，正运动没有 —— 所以 IMotionCard 里那些 <c>int[] axes</c> 参数
///    对它是"天然贴合"，对另外两家是"要映射到 crd"。
///
/// 4. <b>连接是以太网</b>（ZAux_OpenEth("192.168.0.11", out handle)），默认 IP 就是 192.168.0.11。
///    好处：不需要装 PCIe 驱动，有控制器、能 ping 通就能联调 —— 三家里面最容易先跑通的一家。
///
/// ⚠ 接真卡前把方法名和参数顺序对着《ZMotion PC 函数库编程手册》核一遍；
///   下面带"（待核）"标记的，是按手册风格写的封装名，不同版本可能不同。
/// </summary>
public interface IZmotionApi
{
    // ================================================================
    // 连接
    // ================================================================

    /// <summary>
    /// ZAux_OpenEth(ip, &amp;handle)——以太网连接控制器，返回 0 = 成功。
    /// handle 是后续所有调用的第一个参数；<b>没连上时后续调用全部返回错误码</b>，不会抛异常。
    /// </summary>
    int OpenEth(string ip, out IntPtr handle);

    /// <summary>ZAux_Close(handle)——断开连接。</summary>
    int Close(IntPtr handle);

    /// <summary>
    /// ZAux_Execute(handle, cmd, ack, len)——<b>缓冲方式</b>发一条 BASIC 字符串，支持表达式。
    /// 这是正运动的"万能入口"：没有封装的功能都从这里发。
    /// </summary>
    int Execute(IntPtr handle, string basicCommand);

    // ================================================================
    // 轴参数（单位：用户单位 = unit）
    // ================================================================

    /// <summary>
    /// ZAux_Direct_SetUnits(handle, axis, pulsesPerUnit)——设置脉冲当量（1 unit = 多少脉冲）。
    /// <b>设完之后所有位置/速度/加速度都是 unit</b>，换算由控制器做。
    /// 对应 BASIC 的 <c>UNITS(轴) = 值</c>。
    /// </summary>
    int SetUnits(IntPtr handle, int axis, double pulsesPerUnit);

    /// <summary>ZAux_Direct_SetSpeed(handle, axis, speed)——目标速度，单位 unit/s。对应 <c>SPEED(轴)=值</c>。</summary>
    int SetSpeed(IntPtr handle, int axis, double unitsPerS);

    /// <summary>ZAux_Direct_SetAccel(handle, axis, accel)——加速度，单位 unit/s²。对应 <c>ACCEL(轴)=值</c>。</summary>
    int SetAccel(IntPtr handle, int axis, double unitsPerS2);

    /// <summary>ZAux_Direct_SetDecel(handle, axis, decel)——减速度，单位 unit/s²。对应 <c>DECEL(轴)=值</c>。</summary>
    int SetDecel(IntPtr handle, int axis, double unitsPerS2);

    /// <summary>ZAux_Direct_SetAxisEnable(handle, axis, enable)——伺服使能（1 开 / 0 关）。对应 <c>AXIS_ENABLE(轴)=值</c>。</summary>
    int SetAxisEnable(IntPtr handle, int axis, int enable);

    /// <summary>ZAux_Direct_GetAxisEnable(handle, axis, &amp;enable)——读使能状态。</summary>
    int GetAxisEnable(IntPtr handle, int axis, out int enable);

    /// <summary>ZAux_Direct_SetFsLimit / SetRsLimit——正/反向软限位，单位 unit。</summary>
    int SetFsLimit(IntPtr handle, int axis, double positiveUnits);

    /// <summary>反向软限位，单位 unit。</summary>
    int SetRsLimit(IntPtr handle, int axis, double negativeUnits);

    // ================================================================
    // 单轴运动
    // ================================================================

    /// <summary>ZAux_Direct_Single_MoveAbs(handle, axis, pos)——单轴绝对定位。对应 <c>MOVEABS(轴) = 位置</c>。</summary>
    int SingleMoveAbs(IntPtr handle, int axis, double posUnits);

    /// <summary>ZAux_Direct_Single_Move(handle, axis, dist)——单轴相对运动。</summary>
    int SingleMove(IntPtr handle, int axis, double distUnits);

    /// <summary>ZAux_Direct_Single_Vmove(handle, axis, dir)——单轴连续运动，dir：1 正 / -1 反。</summary>
    int SingleVmove(IntPtr handle, int axis, int dir);

    /// <summary>
    /// ZAux_Direct_Single_Cancel(handle, axis, imode)——停单轴。imode：
    /// 0 = 减速停，1 = 立即停（急停），2 = 减速停<b>并清空缓冲</b>，3 = 立即停并清缓冲。
    /// 这就是正运动的"Stop"：同一个函数靠 imode 表达四种语义。
    /// </summary>
    int SingleCancel(IntPtr handle, int axis, int imode);

    /// <summary>ZAux_Direct_Rapidstop(handle)——所有轴立即停（包括正在插补的运动）。</summary>
    int Rapidstop(IntPtr handle);

    // ================================================================
    // 反馈
    // ================================================================

    /// <summary>ZAux_Direct_GetDpos(handle, axis, &amp;pos)——读规划位置（指令位置），单位 unit。</summary>
    int GetDpos(IntPtr handle, int axis, out double posUnits);

    /// <summary>ZAux_Direct_GetMpos(handle, axis, &amp;pos)——读反馈位置（编码器），单位 unit。</summary>
    int GetMpos(IntPtr handle, int axis, out double posUnits);

    /// <summary>
    /// ZAux_Direct_SetDpos(handle, axis, pos)——把规划位置改写为 pos（unit）。
    /// 对应 BASIC 的 <c>DPOS(轴) = 值</c>。回零成功后必须调，否则卡的坐标系和机械对不上。
    /// </summary>
    int SetDpos(IntPtr handle, int axis, double posUnits);

    /// <summary>ZAux_Direct_GetVpSpeed(handle, axis, &amp;speed)——读当前速度，单位 unit/s。</summary>
    int GetVpSpeed(IntPtr handle, int axis, out double unitsPerS);

    /// <summary>
    /// ZAux_Direct_GetAxisStatus(handle, axis, &amp;status)——读轴状态字（BASIC 的 AXISSTATUS）。
    /// 位定义见 <see cref="ZmcStatusBits"/>。<b>各固件位表略有差异，接卡以手册为准。</b>
    /// </summary>
    int GetAxisStatus(IntPtr handle, int axis, out int status);

    /// <summary>
    /// ZAux_Direct_GetIfIdle(handle, axis, &amp;idle)——1 = 该轴空闲（没有规划在跑）。
    /// 对应 BASIC 的 <c>IDLE(轴)</c>。这就是正运动的"PlanDone"。
    /// （待核：部分版本函数名是 ZAux_Direct_GetIdle。）
    /// </summary>
    int GetIfIdle(IntPtr handle, int axis, out int idle);

    // ================================================================
    // 插补
    // ================================================================

    /// <summary>
    /// ZAux_Direct_MoveAbs(handle, axisCount, axes[], dist[])——<b>多轴直线插补，绝对坐标</b>。
    /// 内部先 <c>BASE(轴1,轴2)</c> 再 <c>MOVEABS(x,y)</c>。单位 unit。
    ///
    /// 对比：雷赛是 dmc_line_unit(crd, …)，固高是 GT_LnXY(crd, …)，都要先有坐标系；
    /// 正运动直接把轴号数组塞进来，没有 crd 这个东西。
    /// </summary>
    int MoveAbs(IntPtr handle, int axisCount, int[] axes, double[] distUnits);

    /// <summary>
    /// 查连续插补缓冲还剩多少段（待核：手册里叫 ZAux_Direct_GetRemain_LineBuffer，
    /// 对应 BASIC 的 <c>REMAIN</c>）。返回 0 = 控制器忙。
    /// </summary>
    int GetRemainLineBuffer(IntPtr handle, int axis, out int remain);
}

/// <summary>
/// 正运动轴状态字（AXISSTATUS）的位定义。
///
/// 只列本项目用得到、且各固件一致的那几位。使能、空闲分别用 <c>AXIS_ENABLE</c>、<c>IDLE</c>
/// 两个专门参数去读，不靠猜位 —— 这是看手册时该有的习惯：
/// <b>能读到语义化参数就别去解位</b>，位表是最容易随固件版本变的东西。
/// </summary>
[Flags]
public enum ZmcStatusBits
{
    /// <summary>无。</summary>
    None = 0,

    /// <summary>bit0：随动误差超限（跑丢了）。</summary>
    FollowingErrorOut = 1 << 0,

    /// <summary>bit1：驱动器报警（伺服 ALM）。</summary>
    DriveAlarm = 1 << 1,

    /// <summary>bit2：正向硬限位。</summary>
    ForwardLimit = 1 << 2,

    /// <summary>bit3：反向硬限位。</summary>
    ReverseLimit = 1 << 3,

    /// <summary>bit4：急停信号输入有效。</summary>
    EmergencyStop = 1 << 4,

    /// <summary>bit6：正向软限位。</summary>
    ForwardSoftLimit = 1 << 6,

    /// <summary>bit7：反向软限位。</summary>
    ReverseSoftLimit = 1 << 7
}

/// <summary>状态字小工具：判断位 + 翻成人话。</summary>
public static class ZmcStatus
{
    /// <summary>判断某一位是否为 1。</summary>
    public static bool Has(int status, ZmcStatusBits bit) => (status & (int)bit) != 0;

    /// <summary>把状态字翻成 "DriveAlarm | ForwardLimit" 这种形式。</summary>
    public static string Describe(int status)
    {
        var sb = new System.Text.StringBuilder();
        foreach (ZmcStatusBits bit in Enum.GetValues<ZmcStatusBits>())
        {
            if (bit == ZmcStatusBits.None) continue;
            if (!Has(status, bit)) continue;
            if (sb.Length > 0) sb.Append(" | ");
            sb.Append(bit);
        }
        return sb.Length == 0 ? "None" : sb.ToString();
    }
}