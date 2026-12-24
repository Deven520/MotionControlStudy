namespace MotionControlDemo.Vendor.Googol;

/// <summary>
/// 固高 GTS / GSN / GXN 系列（gts.dll，<c>GT_</c> / <c>GTN_</c> 前缀）的**影子层接口**。
///
/// 和雷赛（<see cref="Leadshine.ILeadshineApi"/>）并排放着看，能立刻发现三处根本差异：
///
/// 1. <b>单位是脉冲、脉冲/ms、脉冲/ms²</b>。雷赛有 <c>dmc_set_equiv</c> 可以把"用户单位"告诉卡，
///    固高<b>没有</b>这个概念 —— 卡只认脉冲。所以 mm↔pulse 的换算全部在上位机适配器里做，
///    这是"同一件事两家做法不同"的典型，也是固高程序里最常见的 bug 源（速度差 1000 倍就是这里）。
///
/// 2. <b>设参数不等于开始动</b>。点位运动要 GT_PrfTrap → GT_SetTrapPrm → GT_SetPos → <b>GT_Update</b>，
///    少了最后那句，程序一切正常、电机一动不动。插补指令（GT_LnXY / GT_ArcXYC）是"缓存区指令"，
///    写进缓冲区就自动参与运动，<b>不需要</b> Update，这一点要分清。
///
/// 3. <b>状态是一个 32 位字</b>，不是一个"done"布尔。GT_GetSts 读回来按位解，
///    位定义见 <see cref="GtsStatusBits"/>。本项目 IAxis 的 ServoOn / PlanDone / InPosition / State
///    四个属性正好对上其中四位 —— 三家卡里抽象层最贴得住的一家。
///
/// ⚠ 接真卡前请把方法名和参数顺序对着手册核一遍（不同系列 <c>GT_</c> / <c>GTN_</c> 前缀不同、
///   有的多一个 core 参数，网络型控制器还多一个 core 号）。
/// </summary>
public interface IGoogolApi
{
    // ================================================================
    // 开卡 / 关卡
    // ================================================================

    /// <summary>GT_Open()——打开卡。之后必须 LoadConfig，否则轴参数全是默认值。</summary>
    short Open();

    /// <summary>
    /// GT_LoadConfig(cfgFile)——载入配置文件（.cfg）。
    /// 固高的轴参数（脉冲当量、限位有效电平、伺服报警电平…）都在这份文件里，
    /// 所以"程序里看不到参数却能动"很正常 —— 参数在 cfg 里。这也是固高项目实施时最容易被漏掉的一步。
    /// </summary>
    short LoadConfig(string cfgFile);

    /// <summary>GT_Close()——释放卡资源。</summary>
    short Close();

    // ================================================================
    // 轴状态 / 使能 / 限位
    // ================================================================

    /// <summary>GT_ClsSts 实为 GT_ClrSts(axis, count)——清轴状态字里的报警位。改完 cfg 后也要调它才生效。</summary>
    short ClrSts(short axis, short count);

    /// <summary>GT_AxisOn(axis)——伺服使能。<b>固高有独立的使能 API</b>（雷赛脉冲卡只能写 IO）。</summary>
    short AxisOn(short axis);

    /// <summary>GT_AxisOff(axis)——断使能。</summary>
    short AxisOff(short axis);

    /// <summary>GT_SetSoftLimit(axis, positivePulse, negativePulse)——软限位，单位脉冲。</summary>
    short SetSoftLimit(short axis, int positiveLimitPulse, int negativeLimitPulse);

    /// <summary>GT_GetSts(axis, &amp;status)——读 32 位状态字。位定义见 <see cref="GtsStatusBits"/>。</summary>
    short GetSts(short axis, out int status);

    // ================================================================
    // 点位运动（Trap 模式）—— 必须 Update
    // ================================================================

    /// <summary>GT_PrfTrap(axis)——把轴切到"点位运动"模式。切模式本身不产生运动。</summary>
    short PrfTrap(short axis);

    /// <summary>
    /// GT_SetTrapPrm(axis, {acc, dec, velStart})——点位运动参数。
    /// <b>acc / dec 单位是 脉冲/ms²</b>，velStart 单位 脉冲/ms。
    /// 业务层给 mm/s²，换算：pulse/ms² = mm/s² × 脉冲当量 ÷ 1e6。
    /// </summary>
    short SetTrapPrm(short axis, double accPulsePerMs2, double decPulsePerMs2, double velStartPulsePerMs);

    /// <summary>GT_SetPos(axis, pos)——设目标位置，单位脉冲。只写寄存器，不启动。</summary>
    short SetPos(short axis, int targetPulse);

    /// <summary>GT_SetVel(axis, vel)——设目标速度，单位 脉冲/ms。</summary>
    short SetVel(short axis, double velPulsePerMs);

    /// <summary>
    /// GT_SetPrfPos(axis, pos)——把<b>规划位置</b>改写为 pos（脉冲）。
    /// 回零成功后必须调，否则卡认为自己在 10000 脉冲处，而机械实际在 0 位 —— 之后每个绝对定位都会飞。
    /// 对应 IAxis.SetPosition。
    /// </summary>
    short SetPrfPos(short axis, double posPulse);

    /// <summary>
    /// GT_Update(axisMask)——把上面写的参数"提交"给规划器，运动从这一句开始。
    /// 位掩码：bit0 = 轴 1，bit1 = 轴 2 ……（注意是 bit(n-1)，不是 axis 号本身）。
    ///
    /// 这是固高最著名的坑：不调它，前面所有设置都只是"改了寄存器"，电机不动、也不报错。
    /// </summary>
    short Update(short axisMask);

    // ================================================================
    // Jog 运动（速度模式）—— 同样必须 Update
    // ================================================================

    /// <summary>GT_PrfJog(axis)——切到 Jog（速度）模式。</summary>
    short PrfJog(short axis);

    /// <summary>GT_SetJogPrm(axis, {acc, dec})——Jog 的加减速度，单位 脉冲/ms²。</summary>
    short SetJogPrm(short axis, double accPulsePerMs2, double decPulsePerMs2);

    // ================================================================
    // 反馈
    // ================================================================

    /// <summary>GT_GetPrfPos(axis, &amp;pos)——读规划位置（指令位置），单位脉冲。</summary>
    short GetPrfPos(short axis, out double posPulse);

    /// <summary>GT_GetEncPos(axis, &amp;pos)——读编码器位置（实际位置），单位脉冲。</summary>
    short GetEncPos(short axis, out double posPulse);

    /// <summary>
    /// GT_GetVel(axis, &amp;vel)——读规划速度，单位 脉冲/ms。
    /// <b>固高直接给你速度</b>，雷赛不给（只能靠位置差分），这一处差别很能说明"卡的能力不一样"。
    /// </summary>
    short GetVel(short axis, out double velPulsePerMs);

    /// <summary>
    /// GT_GetAxisError(axis, &amp;err)——读跟随误差，单位脉冲。
    /// 固高也给现成的（网络型是 GTN_GetAxisError）；雷赛要拿两个位置相减。
    /// </summary>
    short GetAxisError(short axis, out double errPulse);

    // ================================================================
    // 插补（缓存区指令）—— 不需要 Update
    // ================================================================

    /// <summary>GT_Stop(axisMask, option)——停止。option：0 = 平滑减速停，1 = 立即停（急停）。</summary>
    short Stop(short axisMask, short option);

    /// <summary>
    /// GT_SetCrdPrm(crd, ...)——建立坐标系：把哪几个规划器映射成 X/Y，并给出最大合成速度/加速度。
    ///
    /// 真机上这一步传的是一个结构体（crdPrm：profile1、profile2、synVelMax、synAccMax、
    /// evenTime、setOriginFlag、originPos[8]……），这里压成 6 个参数，只为把"必须建坐标系"这件事讲清楚。
    /// 注意 <b>synVelMax 单位 脉冲/ms、synAccMax 单位 脉冲/ms²</b>，和手册例程一致。
    /// </summary>
    short SetCrdPrm(short crd, short dimension, short axisX, short axisY,
                    double synVelMaxPulsePerMs, double synAccMaxPulsePerMs2);

    /// <summary>
    /// GT_LnXY(crd, x, y, synVel, synAcc, velEnd, option)——二维直线插补，<b>缓存区指令</b>。
    ///
    /// 关键点：
    ///   · 坐标是<b>坐标系里的绝对位置</b>（脉冲），起点由坐标系缓冲区末尾自动接上 —— 和雷赛 dmc_line_unit 一样；
    ///   · 只有一个 synAcc，加减速对称（雷赛可以给不同的 tAcc/tDec）；
    ///   · 写进缓冲区就参与运动，<b>不用 Update</b>；
    ///   · 缓冲区满会返回"缓存区满"错误码，上位机要退避重试。
    /// </summary>
    short LnXY(short crd, double xPulse, double yPulse,
               double synVelPulsePerMs, double synAccPulsePerMs2, double velEndPulsePerMs, short option);

    /// <summary>
    /// GT_ArcXYC(crd, x, y, r, dir)——XY 平面圆弧插补，<b>圆心由"终点 + 半径 + 方向"反推</b>。
    /// dir：0 = 顺时针，1 = 逆时针。r 单位脉冲。
    ///
    /// 半径给法的固有缺陷：同样两点、同样半径有<b>两个</b>可能的圆心（劣弧/优弧），
    /// 半径给法只能表达 &lt;180° 的弧。要画大弧，得用圆心给法的 GT_ArcXYCZ 或拆成多段。
    /// 这就是本项目 IMotionCard.Arc2D 用"圆心 + 终点"而不是"半径"的原因。
    /// </summary>
    short ArcXYC(short crd, double xPulse, double yPulse, double rPulse, short dir);

    /// <summary>GT_BufClear(crd)——清空坐标系插补缓冲区。急停后必须调。</summary>
    short BufClear(short crd);

    /// <summary>
    /// 查坐标系插补缓冲的<b>剩余空间</b>（段）。
    /// 手册里这个函数在不同系列叫 GT_CrdSpace / GT_LnSpace，网络型是 GTN_ 前缀 —— 接真卡时按你手上那版核对。
    ///
    /// 注意固高<b>只报剩余、不报已用</b>：占用量要自己用"总深度 − 剩余"算。
    /// 总深度又在空载时读一次才知道（或查型号），这就是本适配器为什么要缓存一个 _crdDepth。
    /// </summary>
    short CrdSpace(short crd, out int space);

    /// <summary>GT_GetCrdPos(crd, dim, pos[])——读坐标系当前位置（合成坐标），单位脉冲。</summary>
    short GetCrdPos(short crd, short dimension, double[] posPulse);
}