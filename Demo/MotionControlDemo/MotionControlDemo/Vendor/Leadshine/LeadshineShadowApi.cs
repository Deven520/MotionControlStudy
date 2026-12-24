using System.Globalization;
using MotionControlDemo.Abstractions;
using MotionControlDemo.Simulator;

namespace MotionControlDemo.Vendor.Leadshine;

/// <summary>
/// 雷赛 DMC 系列 API 的**影子实现**：函数签名、参数单位、返回码全套照搬，
/// 但它背后不是真卡，而是本项目现成的 <see cref="SimulatedCard"/>（1 ms 引擎 + 梯形规划 + 一阶滞后伺服）。
///
/// 这样做的三个好处（也是这个项目"能学真卡"的全部秘密）：
///   ① 同一份适配器代码，接影子能跑、接真卡也能跑 —— 适配器不需要为"没有硬件"写第二套逻辑；
///   ② 每一次调用都进 <see cref="VendorApiLog"/>，界面上的"厂商调用"面板就是真机会发给 DLL 的序列；
///   ③ 你能亲手验证"unit = mm 时，dmc_line_unit 的 dist 到底是绝对还是相对"这类手册里说不清的事
///      （答案：posiMode = 1 是绝对终点，和仿真卡的语义一致）。
///
/// 注意：影子层只是"API 语义仿真"，不仿真真实卡的时间抖动、脉冲频率上限、接线干扰。
/// 那部分只能上真机 —— 别拿它当性能依据。
/// </summary>
public sealed class LeadshineShadowApi : ILeadshineApi
{
    /// <summary>坐标系号。DMC3000 支持两个坐标系，本项目只用 0 号。</summary>
    private const ushort Crd = 0;

    /// <summary>物理引擎：所有"卡真的在动"的部分都交给它。</summary>
    private readonly SimulatedCard _physics = new();

    /// <summary>每个轴自己记住的脉冲当量（SetEquiv 设进来）。影子层只做记录 + 打印，不做换算。</summary>
    private readonly double[] _pulsesPerUnit;

    /// <summary>每个轴的点位速度曲线（SetProfileUnit 设进来），PmoveUnit 时要用。</summary>
    private readonly (double MinVel, double MaxVel, double TAcc, double TDec, double StopVel)[] _profile;

    /// <summary>坐标系的矢量速度曲线（SetVectorProfileUnit 设进来），LineUnit 时要用。</summary>
    private (double MinVel, double MaxVel, double TAcc, double TDec, double StopVel) _vec =
        (0, 100, 0.2, 0.2, 0);

    /// <summary>0 号坐标系映射的两个轴。真卡上这一步由 dmc_set_crd... 系列配置。</summary>
    private readonly ushort[] _crdAxes = { 0, 1 };

    /// <summary>建一张影子卡：内部立刻有一张仿真卡，但引擎还没启动（等 dmc_board_init）。</summary>
    public LeadshineShadowApi()
    {
        int n = _physics.Axes.Count;
        _pulsesPerUnit = new double[n];
        _profile = new (double, double, double, double, double)[n];

        // 默认给一个保守的速度曲线，避免"没设参数就发指令"时报错不像真卡那么自然
        for (int i = 0; i < n; i++) _profile[i] = (0, 100, 0.2, 0.2, 0);
    }

    // ================================================================
    // 影子层专有（不在 ILeadshineApi 里）
    // ================================================================

    /// <summary>
    /// 调整"卡内缓冲深度"。真实雷赛卡的连续插补缓冲深度由型号决定、改不了，
    /// 所以这个方法只存在于影子层，适配器用 <c>is</c> 判断后才会调 —— 这本身就是一条知识点。
    /// </summary>
    public void SetBackendFifoCapacity(int segments) => _physics.SetFifoCapacity(segments);

    /// <summary>影子层背后的物理引擎，仅供自检/调试查看。</summary>
    public IMotionCard Backend => _physics;

    // ================================================================
    // 卡级
    // ================================================================

    /// <inheritdoc />
    public short BoardInit()
    {
        _physics.StartEngine();
        Log($"dmc_board_init() → 0（卡就绪，{_physics.Axes.Count} 轴，控制周期 {_physics.CommandPeriodMs} ms）");
        return 0;
    }

    /// <inheritdoc />
    public short BoardClose()
    {
        _physics.StopEngine();
        Log("dmc_board_close() → 0");
        return 0;
    }

    /// <inheritdoc />
    public short SetEquiv(ushort card, ushort axis, double pulsesPerUnit)
    {
        if (axis >= _pulsesPerUnit.Length || pulsesPerUnit <= 0)
            return Fail(1, $"dmc_set_equiv({card},{axis},{N(pulsesPerUnit)})");

        _pulsesPerUnit[axis] = pulsesPerUnit;
        Log($"dmc_set_equiv({card},{axis},{N(pulsesPerUnit)}) → 0（1 {UnitName} = {N(pulsesPerUnit)} pulse）");
        return 0;
    }

    // ================================================================
    // 单轴
    // ================================================================

    /// <inheritdoc />
    public short SetProfileUnit(ushort card, ushort axis, double minVel, double maxVel,
                                double tAcc, double tDec, double stopVel)
    {
        if (axis >= _profile.Length) return Fail(1, $"dmc_set_profile_unit({card},{axis},...)");
        if (maxVel <= 0 || tAcc <= 0 || tDec <= 0)
            return Fail(7, $"dmc_set_profile_unit({card},{axis},…) 参数非法（maxVel≤0 或 tAcc/tDec≤0）");

        _profile[axis] = (minVel, maxVel, tAcc, tDec, stopVel);
        Log($"dmc_set_profile_unit({card},{axis},{N(minVel)},{N(maxVel)},{N(tAcc)},{N(tDec)},{N(stopVel)}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short PmoveUnit(ushort card, ushort axis, double dist, ushort posiMode)
    {
        var p = _profile[axis];
        double acc = AccFrom(p.MaxVel, p.TAcc);
        double dec = AccFrom(p.MaxVel, p.TDec);

        try
        {
            // posiMode = 1 绝对，0 相对。相对要先取当前指令位置加上去 —— 和真卡的语义保持一致。
            double target = posiMode == 1 ? dist : _physics.GetAxis(axis).CommandPos + dist;
            _physics.GetAxis(axis).MoveAbsolute(target, p.MaxVel, acc, dec);
            Log($"dmc_pmove_unit({card},{axis},{N(dist)},{(int)posiMode}) → 0（绝对目标 {N(target)} {UnitName}）");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail((short)ex.Code, $"dmc_pmove_unit({card},{axis},{N(dist)},{(int)posiMode})", ex.Message);
        }
    }

    /// <inheritdoc />
    public short VmoveUnit(ushort card, ushort axis, double vel, ushort dir)
    {
        var p = _profile[axis];
        try
        {
            double v = dir >= 1 ? Math.Abs(vel) : -Math.Abs(vel);
            _physics.GetAxis(axis).MoveVelocity(v, AccFrom(p.MaxVel, p.TAcc), AccFrom(p.MaxVel, p.TDec));
            Log($"dmc_vmove_unit({card},{axis},{N(vel)},{dir}) → 0");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail((short)ex.Code, $"dmc_vmove_unit({card},{axis},{N(vel)},{dir})", ex.Message);
        }
    }

    /// <inheritdoc />
    public short GetPositionUnit(ushort card, ushort axis, out double pos)
    {
        pos = _physics.GetAxis(axis).CommandPos;
        VendorApiLog.Query($"dmc_get_position_unit({card},{axis}) → {N(pos)}");
        return 0;
    }

    /// <inheritdoc />
    public short GetEncoderPositionUnit(ushort card, ushort axis, out double pos)
    {
        pos = _physics.GetAxis(axis).ActualPos;
        VendorApiLog.Query($"dmc_get_encoder_position_unit({card},{axis}) → {N(pos)}");
        return 0;
    }

    /// <inheritdoc />
    public short CheckDone(ushort card, ushort axis)
    {
        short r = (short)(_physics.GetAxis(axis).PlanDone ? 1 : 0);
        VendorApiLog.Query($"dmc_check_done({card},{axis}) → {r}");
        return r;
    }

    /// <inheritdoc />
    public short Stop(ushort card, ushort axis, ushort mode)
    {
        _physics.GetAxis(axis).Stop(emergency: mode == 1);
        Log($"dmc_stop({card},{axis},{mode}) → 0（{(mode == 1 ? "立即停" : "减速停")}）");
        return 0;
    }

    /// <inheritdoc />
    public short SetPositionUnit(ushort card, ushort axis, double pos)
    {
        _physics.GetAxis(axis).SetPosition(pos);
        Log($"dmc_set_position_unit({card},{axis},{N(pos)}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short WriteOutbit(ushort card, ushort node, ushort on)
    {
        // 影子层约定：node 0/1 就是 X/Y 轴的 SON 信号
        try
        {
            _physics.GetAxis(node).ServoEnable(on != 0);
            Log($"dmc_write_outbit({card},{node},{(on != 0 ? 1 : 0)}) → 0（伺服 {(on != 0 ? "使能" : "断开")}）");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail((short)ex.Code, $"dmc_write_outbit({card},{node},{on})", ex.Message);
        }
    }

    // ================================================================
    // 坐标系（插补组）
    // ================================================================

    /// <inheritdoc />
    public short SetVectorProfileUnit(ushort card, ushort crd, double minVel, double maxVel,
                                      double tAcc, double tDec, double stopVel)
    {
        if (maxVel <= 0 || tAcc <= 0 || tDec <= 0)
            return Fail(7, $"dmc_set_vector_profile_unit({card},{crd},…) 参数非法");

        _vec = (minVel, maxVel, tAcc, tDec, stopVel);
        Log($"dmc_set_vector_profile_unit({card},{crd},{N(minVel)},{N(maxVel)},{N(tAcc)},{N(tDec)},{N(stopVel)}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short LineUnit(ushort card, ushort crd, ushort axisNum, ushort[] axes, double[] dist, ushort posiMode)
    {
        if (axisNum < 2 || axes.Length < 2 || dist.Length < 2)
            return Fail(1, $"dmc_line_unit({card},{crd},…) 轴数不足");

        double acc = AccFrom(_vec.MaxVel, _vec.TAcc);
        double dec = AccFrom(_vec.MaxVel, _vec.TDec);

        // 相对模式（posiMode=0）：真卡会按"缓冲区末尾的规划位置"累加，这里照样处理
        double x = dist[0], y = dist[1];
        if (posiMode == 0)
        {
            var start = _physics.Group.GetPlanningStart();
            x = start[0] + dist[0];
            y = start[1] + dist[1];
        }

        // 交给物理引擎：起点由它自己按"规划末端"推算（卡内缓冲的语义就是这样）
        if (!_physics.Line2D(new[] { (int)axes[0], (int)axes[1] }, x, y, _vec.MaxVel, acc, dec))
            return Fail(13, $"dmc_line_unit({card},{crd},…) 被取消");

        Log($"dmc_line_unit({card},{crd},{axisNum},[{axes[0]},{axes[1]}],[{N(dist[0])},{N(dist[1])}],{(int)posiMode}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short ContiCloseList(ushort card, ushort crd)
    {
        _physics.ClearGroupFifo(_crdAxes.Select(a => (int)a).ToArray());
        Log($"dmc_conti_close_list({card},{crd}) → 0（清空插补列表）");
        return 0;
    }

    /// <inheritdoc />
    public int GetLineSpace(ushort card, ushort crd)
    {
        int free = _physics.GroupFifoFree(_crdAxes.Select(a => (int)a).ToArray());
        VendorApiLog.Query($"‹缓冲余量› {free} 段");
        return free;
    }

    /// <inheritdoc />
    public int GetLineCount(ushort card, ushort crd)
    {
        int n = _physics.GroupFifoCount(_crdAxes.Select(a => (int)a).ToArray());
        VendorApiLog.Query($"‹缓冲占用› {n} 段");
        return n;
    }

    /// <inheritdoc />
    public short ClrAlarm(ushort card, ushort axis)
    {
        _physics.ResetAlarms();
        Log($"dmc_clr_alarm({card},{axis}) → 0");
        return 0;
    }

    // ================================================================
    // 小工具
    // ================================================================

    /// <summary>用户单位的名字。这里固定 mm，真机上可以是 deg / inch。</summary>
    private const string UnitName = "mm";

    /// <summary>把"加减速时间"换算回加速度：a = Δv / t。这是雷赛 profile 与业务层加速度之间的桥。</summary>
    private static double AccFrom(double maxVel, double t) => t > 1e-6 ? maxVel / t : 1e6;

    /// <summary>打印数字统一用不变文化，避免某些区域设置把小数点打成逗号。</summary>
    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>记一条指令类调用。</summary>
    private static void Log(string s) => VendorApiLog.Command(s);

    /// <summary>记一条失败，并把错误码原样返回给调用方（模拟真 DLL）。</summary>
    private short Fail(short code, string call, string? detail = null)
    {
        VendorApiLog.Command($"{call} → {code}{(detail == null ? "" : $"（{detail}）")}");
        return code;
    }
}