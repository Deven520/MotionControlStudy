using System.Globalization;
using MotionControlDemo.Abstractions;
using MotionControlDemo.Simulator;

namespace MotionControlDemo.Vendor.Zmotion;

/// <summary>
/// 正运动 ZMC API 的**影子实现**。它比雷赛/固高多干一件事：<b>把"这条 ZAux 调用会拼出什么 BASIC 字符串"也打出来</b>。
///
/// 为什么这件事值得单独做？
///   因为正运动的 API 本质就是字符串拼装（官方文档：ZAux 库是直接利用 BASIC 命令通过
///   ZAux_Execute / ZAux_DirectCommand 发送到控制器上）。你在日志里看到
///   <c>ZAux_Direct_Single_MoveAbs(h,0,100) ⟨MOVEABS(0)=100⟩</c>，
///   就同时知道"函数怎么调"和"控制器到底收到什么"，以后遇到没封装的功能就知道怎么自己拼。
///
/// 第二个要点是<b>单位</b>：<see cref="SetUnits"/> 把"1 unit = 多少脉冲"告诉控制器，
/// 之后 DPOS / SPEED / ACCEL 全是 unit。所以这个影子层<b>不需要任何换算</b> ——
/// 换算在控制器那一侧。这是它和固高（换算全在上位机）最鲜明的对照。
/// </summary>
public sealed class ZmotionShadowApi : IZmotionApi
{
    /// <summary>物理引擎。</summary>
    private readonly SimulatedCard _physics = new();

    /// <summary>是否已连上控制器（ZAux_OpenEth 成功）。</summary>
    private bool _opened;

    /// <summary>每个轴的脉冲当量（SetUnits 设进来）。影子层只记录 + 打印，因为换算在"控制器"里。</summary>
    private readonly double[] _units = new double[8];

    /// <summary>每个轴的速度/加减速度（SPEED / ACCEL / DECEL），单位 unit/s、unit/s²。</summary>
    private readonly (double Speed, double Accel, double Decel)[] _profile = new (double, double, double)[8];

    /// <summary>建一张影子卡。内部有一张仿真卡，引擎等 ZAux_OpenEth 再启动。</summary>
    public ZmotionShadowApi()
    {
        for (int i = 0; i < _profile.Length; i++) _profile[i] = (100, 500, 500);
        for (int i = 0; i < _units.Length; i++) _units[i] = 13107.2;
    }

    // ================================================================
    // 影子层专有
    // ================================================================

    /// <summary>影子层背后的物理引擎，仅供自检/调试查看。</summary>
    public IMotionCard Backend => _physics;

    /// <summary>调整"控制器缓冲深度"。真机上由控制器固件决定，只有影子层能改。</summary>
    public void SetBackendFifoCapacity(int segments) => _physics.SetFifoCapacity(segments);

    // ================================================================
    // 连接
    // ================================================================

    /// <inheritdoc />
    public int OpenEth(string ip, out IntPtr handle)
    {
        _physics.StartEngine();
        _opened = true;
        handle = new IntPtr(0x5A4D);      // 影子层的假句柄；真机是 DLL 分配的
        Log($"ZAux_OpenEth(\"{ip}\") → 0", "以太网连接，默认 IP 192.168.0.11");
        return 0;
    }

    /// <inheritdoc />
    public int Close(IntPtr handle)
    {
        _physics.StopEngine();
        _opened = false;
        Log("ZAux_Close(h) → 0", "");
        return 0;
    }

    /// <inheritdoc />
    public int Execute(IntPtr handle, string basicCommand)
    {
        if (!_opened) return Fail(-2, $"ZAux_Execute(h,\"{basicCommand}\")");
        Log($"ZAux_Execute(h,\"{basicCommand}\") → 0", "缓冲方式：支持表达式，但比直接方式慢");
        return 0;
    }

    // ================================================================
    // 轴参数
    // ================================================================

    /// <inheritdoc />
    public int SetUnits(IntPtr handle, int axis, double pulsesPerUnit)
    {
        if (axis < 0 || axis >= _units.Length) return Fail(-4, $"ZAux_Direct_SetUnits(h,{axis},…)");
        if (pulsesPerUnit <= 0) return Fail(-1, $"ZAux_Direct_SetUnits(h,{axis},{N(pulsesPerUnit)})");

        _units[axis] = pulsesPerUnit;
        Log($"ZAux_Direct_SetUnits(h,{axis},{N(pulsesPerUnit)}) → 0",
            $"UNITS({axis})={N(pulsesPerUnit)}（1 unit = {N(pulsesPerUnit)} pulse，之后全是 unit）");
        return 0;
    }

    /// <inheritdoc />
    public int SetSpeed(IntPtr handle, int axis, double unitsPerS)
    {
        if (axis < 0 || axis >= _profile.Length) return Fail(-4, $"ZAux_Direct_SetSpeed(h,{axis},…)");
        if (unitsPerS <= 0) return Fail(-1, $"ZAux_Direct_SetSpeed(h,{axis},{N(unitsPerS)})");

        _profile[axis].Speed = unitsPerS;
        Log($"ZAux_Direct_SetSpeed(h,{axis},{N(unitsPerS)}) → 0", $"SPEED({axis})={N(unitsPerS)}");
        return 0;
    }

    /// <inheritdoc />
    public int SetAccel(IntPtr handle, int axis, double unitsPerS2)
    {
        if (axis < 0 || axis >= _profile.Length) return Fail(-4, $"ZAux_Direct_SetAccel(h,{axis},…)");
        if (unitsPerS2 <= 0) return Fail(-1, $"ZAux_Direct_SetAccel(h,{axis},{N(unitsPerS2)})");

        _profile[axis].Accel = unitsPerS2;
        Log($"ZAux_Direct_SetAccel(h,{axis},{N(unitsPerS2)}) → 0", $"ACCEL({axis})={N(unitsPerS2)}");
        return 0;
    }

    /// <inheritdoc />
    public int SetDecel(IntPtr handle, int axis, double unitsPerS2)
    {
        if (axis < 0 || axis >= _profile.Length) return Fail(-4, $"ZAux_Direct_SetDecel(h,{axis},…)");
        if (unitsPerS2 <= 0) return Fail(-1, $"ZAux_Direct_SetDecel(h,{axis},{N(unitsPerS2)})");

        _profile[axis].Decel = unitsPerS2;
        Log($"ZAux_Direct_SetDecel(h,{axis},{N(unitsPerS2)}) → 0", $"DECEL({axis})={N(unitsPerS2)}");
        return 0;
    }

    /// <inheritdoc />
    public int SetAxisEnable(IntPtr handle, int axis, int enable)
    {
        try
        {
            _physics.GetAxis(axis).ServoEnable(enable != 0);
            Log($"ZAux_Direct_SetAxisEnable(h,{axis},{(enable != 0 ? 1 : 0)}) → 0", $"AXIS_ENABLE({axis})={enable}");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail(-1, $"ZAux_Direct_SetAxisEnable(h,{axis},{enable})", ex.Message);
        }
    }

    /// <inheritdoc />
    public int GetAxisEnable(IntPtr handle, int axis, out int enable)
    {
        enable = _physics.GetAxis(axis).ServoOn ? 1 : 0;
        VendorApiLog.Query($"ZAux_Direct_GetAxisEnable(h,{axis}) → {enable}");
        return 0;
    }

    /// <inheritdoc />
    public int SetFsLimit(IntPtr handle, int axis, double positiveUnits)
    {
        Log($"ZAux_Direct_SetFsLimit(h,{axis},{N(positiveUnits)}) → 0", $"FS_LIMIT({axis})={N(positiveUnits)}");
        return 0;
    }

    /// <inheritdoc />
    public int SetRsLimit(IntPtr handle, int axis, double negativeUnits)
    {
        Log($"ZAux_Direct_SetRsLimit(h,{axis},{N(negativeUnits)}) → 0", $"RS_LIMIT({axis})={N(negativeUnits)}");
        return 0;
    }

    // ================================================================
    // 单轴运动
    // ================================================================

    /// <inheritdoc />
    public int SingleMoveAbs(IntPtr handle, int axis, double posUnits)
    {
        var p = _profile[axis];
        try
        {
            _physics.GetAxis(axis).MoveAbsolute(posUnits, p.Speed, p.Accel, p.Decel);
            Log($"ZAux_Direct_Single_MoveAbs(h,{axis},{N(posUnits)}) → 0", $"MOVEABS({axis})={N(posUnits)}");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail(-1, $"ZAux_Direct_Single_MoveAbs(h,{axis},{N(posUnits)})", ex.Message);
        }
    }

    /// <inheritdoc />
    public int SingleMove(IntPtr handle, int axis, double distUnits)
    {
        var p = _profile[axis];
        try
        {
            double target = _physics.GetAxis(axis).CommandPos + distUnits;
            _physics.GetAxis(axis).MoveAbsolute(target, p.Speed, p.Accel, p.Decel);
            Log($"ZAux_Direct_Single_Move(h,{axis},{N(distUnits)}) → 0", $"MOVE({axis})={N(distUnits)}（相对）");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail(-1, $"ZAux_Direct_Single_Move(h,{axis},{N(distUnits)})", ex.Message);
        }
    }

    /// <inheritdoc />
    public int SingleVmove(IntPtr handle, int axis, int dir)
    {
        var p = _profile[axis];
        try
        {
            double v = dir >= 0 ? Math.Abs(p.Speed) : -Math.Abs(p.Speed);
            _physics.GetAxis(axis).MoveVelocity(v, p.Accel, p.Decel);
            Log($"ZAux_Direct_Single_Vmove(h,{axis},{dir}) → 0", $"VMOVE({axis})，DIR={dir}");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail(-1, $"ZAux_Direct_Single_Vmove(h,{axis},{dir})", ex.Message);
        }
    }

    /// <inheritdoc />
    public int SingleCancel(IntPtr handle, int axis, int imode)
    {
        bool emergency = imode == 1 || imode == 3;
        _physics.GetAxis(axis).Stop(emergency);
        if (imode >= 2) _physics.ClearGroupFifo(new[] { 0, 1 });

        string meaning = imode switch
        {
            0 => "减速停",
            1 => "立即停",
            2 => "减速停并清缓冲",
            3 => "立即停并清缓冲",
            _ => "未知 imode"
        };
        Log($"ZAux_Direct_Single_Cancel(h,{axis},{imode}) → 0", $"CANCEL({axis}), MODE={imode}（{meaning}）");
        return 0;
    }

    /// <inheritdoc />
    public int Rapidstop(IntPtr handle)
    {
        _physics.StopAll(true);
        Log("ZAux_Direct_Rapidstop(h) → 0", "所有轴立即停（含插补）");
        return 0;
    }

    // ================================================================
    // 反馈
    // ================================================================

    /// <inheritdoc />
    public int GetDpos(IntPtr handle, int axis, out double posUnits)
    {
        posUnits = _physics.GetAxis(axis).CommandPos;
        VendorApiLog.Query($"ZAux_Direct_GetDpos(h,{axis}) → {N(posUnits)}");
        return 0;
    }

    /// <inheritdoc />
    public int GetMpos(IntPtr handle, int axis, out double posUnits)
    {
        posUnits = _physics.GetAxis(axis).ActualPos;
        VendorApiLog.Query($"ZAux_Direct_GetMpos(h,{axis}) → {N(posUnits)}");
        return 0;
    }

    /// <inheritdoc />
    public int SetDpos(IntPtr handle, int axis, double posUnits)
    {
        _physics.GetAxis(axis).SetPosition(posUnits);
        Log($"ZAux_Direct_SetDpos(h,{axis},{N(posUnits)}) → 0", $"DPOS({axis})={N(posUnits)}");
        return 0;
    }

    /// <inheritdoc />
    public int GetVpSpeed(IntPtr handle, int axis, out double unitsPerS)
    {
        unitsPerS = _physics.GetAxis(axis).CommandVel;
        VendorApiLog.Query($"ZAux_Direct_GetVpSpeed(h,{axis}) → {N(unitsPerS)}");
        return 0;
    }

    /// <inheritdoc />
    public int GetAxisStatus(IntPtr handle, int axis, out int status)
    {
        var a = _physics.GetAxis(axis);
        status = 0;

        if (a.State == AxisState.Error) status |= (int)ZmcStatusBits.DriveAlarm;
        if (Math.Abs(a.FollowingError) > a.FollowingErrorLimit * 0.5) status |= (int)ZmcStatusBits.FollowingErrorOut;

        VendorApiLog.Query($"ZAux_Direct_GetAxisStatus(h,{axis}) → 0x{status:X4}（{ZmcStatus.Describe(status)}）");
        return 0;
    }

    /// <inheritdoc />
    public int GetIfIdle(IntPtr handle, int axis, out int idle)
    {
        idle = _physics.GetAxis(axis).PlanDone ? 1 : 0;
        VendorApiLog.Query($"ZAux_Direct_GetIfIdle(h,{axis}) → {idle}");
        return 0;
    }

    // ================================================================
    // 插补
    // ================================================================

    /// <inheritdoc />
    /// <remarks>
    /// 正运动的"合成速度"取的是 BASE 之后第一个轴的 SPEED（真机就是这个规则），
    /// 所以这里用 axes[0] 的 SPEED/ACCEL/DECEL 驱动插补。
    /// </remarks>
    public int MoveAbs(IntPtr handle, int axisCount, int[] axes, double[] distUnits)
    {
        if (!_opened) return Fail(-2, "ZAux_Direct_MoveAbs(h,…)");
        if (axisCount < 2 || axes.Length < 2 || distUnits.Length < 2)
            return Fail(-1, "ZAux_Direct_MoveAbs(h,…)", "轴数不足");

        if (_physics.GroupFifoFree(new[] { 0, 1 }) <= 0)
            return Fail(-3, "ZAux_Direct_MoveAbs(h,…)", "缓冲区满");

        var p = _profile[axes[0]];
        try
        {
            _physics.Line2D(new[] { axes[0], axes[1] }, distUnits[0], distUnits[1], p.Speed, p.Accel, p.Decel);
        }
        catch (MotionException ex)
        {
            return Fail(-1, "ZAux_Direct_MoveAbs(h,…)", ex.Message);
        }

        Log($"ZAux_Direct_MoveAbs(h,{axisCount},[{string.Join(",", axes.Take(axisCount))}],[{string.Join(",", distUnits.Take(axisCount).Select(d => N(d)))}]) → 0",
            $"BASE({string.Join(",", axes.Take(axisCount))})：MOVEABS({string.Join(",", distUnits.Take(axisCount).Select(d => N(d)))})");

        return 0;
    }

    /// <inheritdoc />
    public int GetRemainLineBuffer(IntPtr handle, int axis, out int remain)
    {
        remain = _physics.GroupFifoFree(new[] { 0, 1 });
        VendorApiLog.Query($"ZAux_Direct_GetRemain_LineBuffer(h,{axis}) → {remain} 段");
        return 0;
    }

    // ================================================================
    // 小工具
    // ================================================================

    /// <summary>统一数字格式：不动文化会跟着系统区域设置变成逗号小数点。</summary>
    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// 记一条调用。<paramref name="basic"/> 非空时，顺便把"这条调用会拼出的 BASIC 命令"也打出来 ——
    /// 这是学正运动最值钱的部分。
    /// </summary>
    private static void Log(string zauxCall, string basic)
        => VendorApiLog.Command(basic.Length == 0 ? zauxCall : $"{zauxCall}  ⟨{basic}⟩");

    /// <summary>记一条失败。正运动的返回值是 int，本项目统一用负数错误码（0 = 成功）。</summary>
    private int Fail(int code, string call, string? detail = null)
    {
        VendorApiLog.Command($"{call} → {code}{(detail == null ? "" : $"（{detail}）")}");
        return code;
    }
}