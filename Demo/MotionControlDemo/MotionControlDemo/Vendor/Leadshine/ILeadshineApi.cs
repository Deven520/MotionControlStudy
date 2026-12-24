namespace MotionControlDemo.Vendor.Leadshine;

/// <summary>
/// 雷赛 DMC 系列（LTDMC.dll）的**影子层接口**——故意把函数名、参数顺序、返回值类型
/// 都照着厂商手册写，让你在 C# 里看到的就是手册那一页。
///
/// 为什么要多这一层？
///   ① <b>可替换</b>：同一个 <c>LeadshineDmcCard</c> 适配器，既能接 <see cref="LeadshineShadowApi"/>（纯 C#，
///      无硬件，把每次调用打进日志），也能接真 DllImport 实现。换卡只换一行。
///   ② <b>可学习</b>：DllImport 那层是"死的"，没有硬件就什么都跑不了；影子层让调用序列真的跑起来，
///      你能看到"画一个圆到底发了多少条指令、参数是怎么算的"。
///   ③ <b>可对比</b>：固高、正运动的影子接口是各自独立的一套，并排放着看，
///      三家"世界观"的差异一眼就出来（详见 Docs/控制卡适配器API对照表.md）。
///
/// 约定：
///   · 返回 <c>short</c>，0 = 成功，非 0 = 错误码（和真 DLL 一致）。适配器必须在边界把它转成
///     <c>MotionException</c>，不许让 short 渗透到业务层。
///   · 带 <c>Unit</c> 后缀的函数收发的是"用户单位"，本项目里 1 unit = 1 mm，
///     脉冲当量通过 <see cref="SetEquiv"/> 一次性告诉卡。
///   · 带 <c>tAcc/tDec</c> 的参数是<b>加减速时间（秒）</b>，不是加速度！这是雷赛和固高/仿真的关键差异，
///     适配器负责把 mm/s² 换算成秒。
///
/// ⚠ 接真卡前请做一件事：把下面每个方法名对着你手上那版手册核一遍，
///   然后把 <c>LeadshineRealApi</c>（待实现）里的 DllImport 名字改对即可 —— 适配器一行都不用动。
///   已在本项目文档中确认存在的：dmc_board_init / dmc_board_close / dmc_set_equiv /
///   dmc_set_profile_unit / dmc_line_unit / dmc_set_vector_profile_unit / dmc_conti_arc_move_radius_unit。
/// </summary>
public interface ILeadshineApi
{
    /// <summary>dmc_board_init()——打开卡、加载驱动资源。对应"卡已上电可用"。</summary>
    short BoardInit();

    /// <summary>dmc_board_close()——释放卡资源。程序退出必须调，否则下次打开会报"设备被占用"。</summary>
    short BoardClose();

    /// <summary>
    /// dmc_set_equiv(card, axis, equiv)——设置脉冲当量：1 个用户单位等于多少脉冲。
    /// 这是"业务层只看 mm、脉冲只在适配器里出现"的那道闸门。
    /// </summary>
    short SetEquiv(ushort card, ushort axis, double pulsesPerUnit);

    /// <summary>
    /// dmc_set_profile_unit(card, axis, minVel, maxVel, tAcc, tDec, stopVel)——单轴速度曲线。
    /// 注意 tAcc / tDec 是<b>时间（秒）</b>：同样的 maxVel，tAcc 越小加速越猛。
    /// 业务层给的是加速度 a（mm/s²），换算公式：tAcc = maxVel / a。
    /// </summary>
    short SetProfileUnit(ushort card, ushort axis, double minVel, double maxVel,
                         double tAcc, double tDec, double stopVel);

    /// <summary>dmc_pmove_unit(card, axis, dist, posiMode)——单轴点位运动。posiMode：1 = 绝对，0 = 相对。</summary>
    short PmoveUnit(ushort card, ushort axis, double dist, ushort posiMode);

    /// <summary>dmc_vmove_unit(card, axis, vel, dir)——速度模式（JOG），一直走直到 Stop。</summary>
    short VmoveUnit(ushort card, ushort axis, double vel, ushort dir);

    /// <summary>dmc_get_position_unit(card, axis, out pos)——读<b>指令位置</b>（卡自己算的规划位置）。</summary>
    short GetPositionUnit(ushort card, ushort axis, out double pos);

    /// <summary>
    /// dmc_get_encoder_position_unit(card, axis, out pos)——读<b>编码器位置</b>（电机真的到哪了）。
    /// 指令位置 − 编码器位置 = 跟随误差。没有编码器回读的型号，这个函数不存在，能力集里也就没有
    /// ClosedLoopFeedback。
    /// </summary>
    short GetEncoderPositionUnit(ushort card, ushort axis, out double pos);

    /// <summary>dmc_check_done(card, axis)——返回 1 = 该轴规划结束，0 = 还在动。</summary>
    short CheckDone(ushort card, ushort axis);

    /// <summary>dmc_stop(card, axis, mode)——停止。mode：0 = 按规划减速停，1 = 立即停（急停）。</summary>
    short Stop(ushort card, ushort axis, ushort mode);

    /// <summary>dmc_set_position_unit(card, axis, pos)——把指令位置改写为 pos。回零成功后必须调。</summary>
    short SetPositionUnit(ushort card, ushort axis, double pos);

    /// <summary>
    /// dmc_write_outbit(card, node, on)——写通用输出口。
    /// 脉冲卡的伺服使能一般就是"给驱动器一个 SON 信号"，所以走 IO 而不是运动 API。
    /// 这就是 <c>AxisCapabilities.ServoEnableByIo</c> 的来由。
    /// </summary>
    short WriteOutbit(ushort card, ushort node, ushort on);

    /// <summary>
    /// dmc_set_vector_profile_unit(card, crd, minVel, maxVel, tAcc, tDec, stopVel)——
    /// 坐标系（crd）的<b>矢量</b>速度曲线：maxVel 是合成速度，不是单轴速度。
    /// 一个坐标系 = 一个插补组，这就是本项目 IMotionCard/MotionGroup 的对应物。
    /// </summary>
    short SetVectorProfileUnit(ushort card, ushort crd, double minVel, double maxVel,
                               double tAcc, double tDec, double stopVel);

    /// <summary>
    /// dmc_line_unit(card, crd, axisNum, axes[], dist[], posiMode)——坐标系直线插补（绝对终点，unit）。
    /// 卡内缓冲的妙处：你只管给终点，起点由卡按缓冲区末尾自己算 ——
    /// 这和"用当前位置当起点"那个经典坑正好相反（详见 README §4 坑一）。
    /// </summary>
    short LineUnit(ushort card, ushort crd, ushort axisNum, ushort[] axes, double[] dist, ushort posiMode);

    /// <summary>dmc_conti_close_list(card, crd)——结束/清空坐标系上的连续插补列表。</summary>
    short ContiCloseList(ushort card, ushort crd);

    /// <summary>
    /// 坐标系缓冲还能再塞几段（0 = 卡忙）。
    /// 真实卡上由"连续插补缓冲剩余空间"类函数提供，不同型号函数名不同，所以要自己包一层。
    /// </summary>
    int GetLineSpace(ushort card, ushort crd);

    /// <summary>坐标系缓冲里还有几段没执行完。界面上的"缓冲占用"就读它。</summary>
    int GetLineCount(ushort card, ushort crd);

    /// <summary>清轴报警/错误状态。真机上通常还要先复位驱动器报警，两步都得做。</summary>
    short ClrAlarm(ushort card, ushort axis);
}