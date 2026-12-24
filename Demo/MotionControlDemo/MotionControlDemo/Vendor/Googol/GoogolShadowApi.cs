using System.Globalization;
using MotionControlDemo.Abstractions;
using MotionControlDemo.Simulator;

namespace MotionControlDemo.Vendor.Googol;

/// <summary>
/// 固高 GTS 系列 API 的**影子实现**：签名、单位（脉冲 / 脉冲·ms⁻¹ / 脉冲·ms⁻²）、返回码照搬，
/// 背后挂本项目的 <see cref="SimulatedCard"/> 当物理引擎。
///
/// 它和雷赛影子层（<see cref="Leadshine.LeadshineShadowApi"/>）最大的不同，不是代码多复杂，而是<b>单位</b>：
///   · 雷赛：卡认"用户单位"，脉冲当量用 dmc_set_equiv 一次性告诉卡，之后收发全是 unit（mm）；
///   · 固高：卡只认脉冲。所以这个影子层必须在边界把脉冲换算回物理引擎的 mm，
///     换算比例由适配器通过 <see cref="BindUnit"/> 送进来（真机不需要这一步，真机只认脉冲）。
///
/// 还有三处"固高特色"在代码里刻意保留，就是为了让你踩一遍：
///   ① <see cref="Update"/> 是单独的方法，适配器忘了调，点位运动就永远不动；
///   ② <see cref="GetSts"/> 返回一个 32 位整数，语义要自己按位解（见 <see cref="GtsStatusBits"/>）；
///   ③ <see cref="CrdSpace"/> 只报"剩余"，不报"已用"。
///
/// 影子层只仿"API 语义"，不仿时间抖动、脉冲频率上限、接线干扰 —— 那部分只能上真机。
/// </summary>
public sealed class GoogolShadowApi : IGoogolApi
{
    /// <summary>坐标系号。本项目只用 0 号（= 一个插补组）。</summary>
    public const short Crd = 0;

    /// <summary>物理引擎。所有"卡真的在动"的部分都交给它。</summary>
    private readonly SimulatedCard _physics = new();

    /// <summary>
    /// 脉冲/毫米。固高本身没这个概念（它只认脉冲），影子层需要一个比例把脉冲还原成物理引擎的 mm。
    /// 由适配器在构造时用 <see cref="BindUnit"/> 送进来。
    /// </summary>
    private double _pulsesPerMm = 13107.2;

    /// <summary>GT_Open 是否已调用。没开卡就发指令，真卡会返回错误码，这里照样返回。</summary>
    private bool _opened;

    /// <summary>坐标系里映射的两个轴（GT_SetCrdPrm 建立）。</summary>
    private readonly short[] _crdAxes = { 0, 1 };

    /// <summary>坐标系的合成速度/加速度（GT_SetCrdPrm 设进来的，单位 脉冲/ms、脉冲/ms²）。</summary>
    private (double SynVel, double SynAcc) _crdProfile = (1000, 10);

    /// <summary>建一张影子卡：内部立刻有一张仿真卡，但引擎还没启动（等 GT_Open）。</summary>
    public GoogolShadowApi()
    {
    }

    // ================================================================
    // 影子层专有（不在 IGoogolApi 里）
    // ================================================================

    /// <summary>
    /// 绑定"脉冲/毫米"。真机不需要，影子层需要 —— 因为仿真物理引擎活在 mm 世界里。
    /// 适配器构造时调一次即可。
    /// </summary>
    public void BindUnit(double pulsesPerMm)
    {
        if (pulsesPerMm > 0) _pulsesPerMm = pulsesPerMm;
    }

    /// <summary>影子层背后的物理引擎，仅供自检/调试查看。</summary>
    public IMotionCard Backend => _physics;

    /// <summary>
    /// 调整"卡内插补缓存区深度"。真机上这个深度由型号/配置决定，
    /// 所以只有影子层才有这个方法，适配器用 <c>is</c> 判断后才会调。
    /// </summary>
    public void SetBackendFifoCapacity(int segments) => _physics.SetFifoCapacity(segments);

    // ================================================================
    // 开卡 / 关卡
    // ================================================================

    /// <inheritdoc />
    public short Open()
    {
        _physics.StartEngine();
        _opened = true;
        Log($"GT_Open() → 0（卡就绪，{_physics.Axes.Count} 轴，控制周期 {_physics.CommandPeriodMs} ms）");
        return 0;
    }

    /// <inheritdoc />
    public short LoadConfig(string cfgFile)
    {
        if (!_opened) return Fail(4, "GT_LoadConfig", "卡未打开");
        // 真机上这里读 .cfg 文件，把轴参数、限位电平、报警电平一次性装进卡
        Log($"GT_LoadConfig(\"{cfgFile}\") → 0（轴参数来自配置文件，程序里看不到）");
        return 0;
    }

    /// <inheritdoc />
    public short Close()
    {
        _physics.StopEngine();
        _opened = false;
        Log("GT_Close() → 0");
        return 0;
    }

    // ================================================================
    // 状态 / 使能 / 限位
    // ================================================================

    /// <inheritdoc />
    public short ClrSts(short axis, short count)
    {
        _physics.ResetAlarms();
        Log($"GT_ClrSts({axis},{count}) → 0（清报警位）");
        return 0;
    }

    /// <inheritdoc />
    public short AxisOn(short axis)
    {
        try
        {
            _physics.GetAxis(axis).ServoEnable(true);
            Log($"GT_AxisOn({axis}) → 0（伺服使能 —— 固高有独立使能 API）");
            return 0;
        }
        catch (MotionException ex)
        {
            return Fail(1, $"GT_AxisOn({axis})", ex.Message);
        }
    }

    /// <inheritdoc />
    public short AxisOff(short axis)
    {
        _physics.GetAxis(axis).ServoEnable(false);
        Log($"GT_AxisOff({axis}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short SetSoftLimit(short axis, int positiveLimitPulse, int negativeLimitPulse)
    {
        if (positiveLimitPulse <= negativeLimitPulse)
            return Fail(7, $"GT_SetSoftLimit({axis},{positiveLimitPulse},{negativeLimitPulse})", "上限必须大于下限");

        Log($"GT_SetSoftLimit({axis},{positiveLimitPulse},{negativeLimitPulse}) → 0" +
            $"（软限位 {PulseToMm(negativeLimitPulse):F1} ~ {PulseToMm(positiveLimitPulse):F1} mm）");
        return 0;
    }

    /// <inheritdoc />
    public short GetSts(short axis, out int status)
    {
        var a = _physics.GetAxis(axis);
        status = 0;

        // —— 按位组装，这就是真卡做的事：把一堆传感器/规划器状态塞进一个 int ——
        if (a.State == AxisState.Error) status |= (int)GtsStatusBits.DriveAlarm;
        if (Math.Abs(a.FollowingError) > a.FollowingErrorLimit * 0.5) status |= (int)GtsStatusBits.FollowingErrorOut;
        if (a.ServoOn) status |= (int)GtsStatusBits.ServoOn;
        if (!a.PlanDone) status |= (int)GtsStatusBits.PlanningMoving;
        if (a.InPosition) status |= (int)GtsStatusBits.InPosition;

        VendorApiLog.Query($"GT_GetSts({axis}) → 0x{status:X4}（{GtsStatus.Describe(status)}）");
        return 0;
    }

    // ================================================================
    // 点位运动（Trap）—— 必须 Update
    // ================================================================

    /// <inheritdoc />
    public short PrfTrap(short axis)
    {
        // 切模式不产生运动，只改"这个轴接下来按什么规划"
        _pending[axis].IsJog = false;
        _pending[axis].Ready = false;
        Log($"GT_PrfTrap({axis}) → 0（切点位模式）");
        return 0;
    }

    /// <inheritdoc />
    public short SetTrapPrm(short axis, double accPulsePerMs2, double decPulsePerMs2, double velStartPulsePerMs)
    {
        if (accPulsePerMs2 <= 0 || decPulsePerMs2 <= 0)
            return Fail(7, $"GT_SetTrapPrm({axis},…) 参数非法（acc/dec ≤ 0）");

        // 只是写寄存器：交给 Update 才生效
        _pending[axis].Acc = accPulsePerMs2;
        _pending[axis].Dec = decPulsePerMs2;

        Log($"GT_SetTrapPrm({axis},{{{accPulsePerMs2:0.###} 脉冲/ms²,{decPulsePerMs2:0.###},{velStartPulsePerMs:0.###}}}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short SetPos(short axis, int targetPulse)
    {
        // 只是写寄存器：目标位置进 _pending，等 Update 才真正下发
        _pending[axis].TargetMm = PulseToMm(targetPulse);
        _pending[axis].HasTarget = true;
        _pending[axis].Ready = true;

        Log($"GT_SetPos({axis},{targetPulse}) → 0（目标 {PulseToMm(targetPulse):F3} mm，仅写寄存器）");
        return 0;
    }

    /// <inheritdoc />
    public short SetVel(short axis, double velPulsePerMs)
    {
        // 允许负值：Jog 的方向就是靠速度符号给的（点位模式则要求正值）
        if (Math.Abs(velPulsePerMs) < 1e-9) return Fail(7, $"GT_SetVel({axis},{velPulsePerMs:0.###})", "速度不能为 0");

        _pending[axis].VelMmS = velPulsePerMs * 1000.0 / _pulsesPerMm;
        if (_pending[axis].IsJog) _pending[axis].Ready = true;   // Jog 模式下 SetVel 就是最后一步

        Log($"GT_SetVel({axis},{velPulsePerMs:0.###} 脉冲/ms = {_pending[axis].VelMmS:F3} mm/s) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short SetPrfPos(short axis, double posPulse)
    {
        _physics.GetAxis(axis).SetPosition(PulseToMm(posPulse));
        Log($"GT_SetPrfPos({axis},{posPulse:0.###}) → 0（规划位置改写为 {PulseToMm(posPulse):F3} mm）");
        return 0;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 影子层里 Update 真的会启动物理运动 —— 因为"必须 Update 才动"这条语义只能在这里体现，
    /// 放到适配器里就变成"适配器自己替卡做了一件事"，学不到东西。
    /// </remarks>
    public short Update(short axisMask)
    {
        if (!_opened) return Fail(4, "GT_Update", "卡未打开");

        // 遍历掩码里的每个轴：bit(n) 对应轴 n
        for (int i = 0; i < 16; i++)
        {
            if ((axisMask & (1 << i)) == 0) continue;
            if (i >= _physics.Axes.Count) continue;

            // 影子层用"寄存器 → 规划器"的语义驱动：适配器已通过 SetTrapPrm/SetPos/SetVel 把参数写进来，
            // 真机是芯片里的规划器去读这些寄存器，这里用 _pending 记着同样的东西。
            ref var p = ref _pending[i];
            if (!p.Ready) continue;

            double acc = PulsePerMs2ToMm(p.Acc), dec = PulsePerMs2ToMm(p.Dec);
            try
            {
                if (p.IsJog) _physics.GetAxis(i).MoveVelocity(p.VelMmS, acc, dec);
                else _physics.GetAxis(i).MoveAbsolute(p.TargetMm, p.VelMmS, acc, dec);

                p.Ready = false;
            }
            catch (MotionException ex)
            {
                return Fail(1, $"GT_Update(0x{axisMask:X})", ex.Message);
            }
        }

        Log($"GT_Update(0x{axisMask:X}) → 0（★ 提交规划：没有这一句，点位运动永远不启动）");
        return 0;
    }

    /// <summary>
    /// 每个轴"已写入寄存器、等待 Update 提交"的参数。
    /// 真机上这些值在卡的寄存器里；影子层用这个结构代替寄存器。
    /// 这正是固高与雷赛最大的行为差别：雷赛的 dmc_pmove 一调用车就走了，固高要等 Update。
    /// </summary>
    private readonly PendingMove[] _pending =
    {
        new(), new(), new(), new(), new(), new(), new(), new()
    };

    /// <summary>一根轴待提交的运动参数（对应卡里 SetPos / SetVel / SetTrapPrm 那几组寄存器）。</summary>
    private struct PendingMove
    {
        /// <summary>是否已经 SetPos（没设过目标，Update 不该让它动）。</summary>
        public bool HasTarget;

        /// <summary>参数是否已齐、可以提交（Update 只看它）。</summary>
        public bool Ready;

        /// <summary>true = Jog（速度模式），false = Trap（点位模式）。Update 靠它决定调哪个。</summary>
        public bool IsJog;

        /// <summary>目标位置（mm，影子层内部用；真机是脉冲）。</summary>
        public double TargetMm;

        /// <summary>目标速度（mm/s）。</summary>
        public double VelMmS;

        /// <summary>加速度（脉冲/ms²，保持原样，Update 时再换算）。</summary>
        public double Acc;

        /// <summary>减速度（脉冲/ms²）。</summary>
        public double Dec;
    }

    // ================================================================
    // Jog 运动
    // ================================================================

    /// <inheritdoc />
    public short PrfJog(short axis)
    {
        _pending[axis].IsJog = true;
        _pending[axis].Ready = false;
        Log($"GT_PrfJog({axis}) → 0（切 Jog 速度模式）");
        return 0;
    }

    /// <inheritdoc />
    public short SetJogPrm(short axis, double accPulsePerMs2, double decPulsePerMs2)
    {
        if (accPulsePerMs2 <= 0 || decPulsePerMs2 <= 0)
            return Fail(7, $"GT_SetJogPrm({axis},…) 参数非法");

        _pending[axis].Acc = accPulsePerMs2;
        _pending[axis].Dec = decPulsePerMs2;
        Log($"GT_SetJogPrm({axis},{{{accPulsePerMs2:0.###},{decPulsePerMs2:0.###}}}) → 0");
        return 0;
    }

    // ================================================================
    // 反馈
    // ================================================================

    /// <inheritdoc />
    public short GetPrfPos(short axis, out double posPulse)
    {
        posPulse = MmToPulse(_physics.GetAxis(axis).CommandPos);
        VendorApiLog.Query($"GT_GetPrfPos({axis}) → {posPulse:0.###} 脉冲");
        return 0;
    }

    /// <inheritdoc />
    public short GetEncPos(short axis, out double posPulse)
    {
        posPulse = MmToPulse(_physics.GetAxis(axis).ActualPos);
        VendorApiLog.Query($"GT_GetEncPos({axis}) → {posPulse:0.###} 脉冲");
        return 0;
    }

    /// <inheritdoc />
    public short GetVel(short axis, out double velPulsePerMs)
    {
        velPulsePerMs = _physics.GetAxis(axis).CommandVel * _pulsesPerMm / 1000.0;
        VendorApiLog.Query($"GT_GetVel({axis}) → {velPulsePerMs:0.###} 脉冲/ms");
        return 0;
    }

    /// <inheritdoc />
    public short GetAxisError(short axis, out double errPulse)
    {
        errPulse = MmToPulse(_physics.GetAxis(axis).FollowingError);
        VendorApiLog.Query($"GT_GetAxisError({axis}) → {errPulse:0.###} 脉冲");
        return 0;
    }

    // ================================================================
    // 停止 / 插补
    // ================================================================

    /// <inheritdoc />
    public short Stop(short axisMask, short option)
    {
        for (int i = 0; i < 16; i++)
        {
            if ((axisMask & (1 << i)) == 0) continue;
            if (i >= _physics.Axes.Count) continue;
            _pending[i].HasTarget = false;
            _pending[i].Ready = false;
            _physics.GetAxis(i).Stop(emergency: option == 1);
        }

        Log($"GT_Stop(0x{axisMask:X},{(option == 1 ? "急停" : "平滑停")}) → 0");
        return 0;
    }

    /// <inheritdoc />
    public short SetCrdPrm(short crd, short dimension, short axisX, short axisY,
                           double synVelMaxPulsePerMs, double synAccMaxPulsePerMs2)
    {
        if (dimension < 2) return Fail(7, "GT_SetCrdPrm", "本项目只演示二维");
        if (synVelMaxPulsePerMs <= 0 || synAccMaxPulsePerMs2 <= 0)
            return Fail(7, "GT_SetCrdPrm", "合成速度/加速度必须 > 0");

        _crdAxes[0] = axisX;
        _crdAxes[1] = axisY;
        _crdProfile = (synVelMaxPulsePerMs, synAccMaxPulsePerMs2);

        Log($"GT_SetCrdPrm({crd},{dimension},轴{axisX},轴{axisY},{{{synVelMaxPulsePerMs:0.###} 脉冲/ms,{synAccMaxPulsePerMs2:0.###} 脉冲/ms²}}) → 0" +
            $"（建立坐标系：{synVelMaxPulsePerMs * 1000 / _pulsesPerMm:F1} mm/s, {synAccMaxPulsePerMs2 * 1e6 / _pulsesPerMm:F0} mm/s²）");
        return 0;
    }

    /// <inheritdoc />
    public short LnXY(short crd, double xPulse, double yPulse,
                      double synVelPulsePerMs, double synAccPulsePerMs2, double velEndPulsePerMs, short option)
    {
        if (!_opened) return Fail(4, "GT_LnXY", "卡未打开");

        // 脉冲 → mm。注意固高的插补只有一个 synAcc：加减速对称，
        // 这和雷赛能分别给 tAcc/tDec 不一样（业务层的 dec 在固高这边用不上）。
        double vel = synVelPulsePerMs * 1000.0 / _pulsesPerMm;
        double acc = PulsePerMs2ToMm(synAccPulsePerMs2);

        if (!_physics.Line2D(new[] { (int)_crdAxes[0], (int)_crdAxes[1] },
                             PulseToMm(xPulse), PulseToMm(yPulse), vel, acc, acc))
            return Fail(13, "GT_LnXY", "被取消");

        Log($"GT_LnXY({crd},{xPulse:0.###},{yPulse:0.###},{synVelPulsePerMs:0.###},{synAccPulsePerMs2:0.###},{velEndPulsePerMs:0.###},{option}) → 0" +
            $"（终点 {PulseToMm(xPulse):F2},{PulseToMm(yPulse):F2} mm，{vel:F1} mm/s，无需 Update）");
        return 0;
    }

    /// <inheritdoc />
    public short ArcXYC(short crd, double xPulse, double yPulse, double rPulse, short dir)
    {
        if (!_opened) return Fail(4, "GT_ArcXYC", "卡未打开");

        // 起点 = 坐标系缓冲区末尾的规划位置（和真卡一致：圆弧要"从哪出发"）
        var start = _physics.Group.GetPlanningStart();
        double sx = start[(int)_crdAxes[0]];
        double sy = start[(int)_crdAxes[1]];
        double ex = PulseToMm(xPulse);
        double ey = PulseToMm(yPulse);
        double r = PulseToMm(rPulse);

        // 半径给法 → 圆心：弦中点 ± 垂距。两个候选圆心 = 劣弧/优弧，
        // 半径给法只能表达 <180° 的弧，这就是"优先用圆心给法"的原因。
        double dx = ex - sx, dy = ey - sy;
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1e-9) return Fail(2, "GT_ArcXYC", "起点与终点重合");
        if (d > 2 * r + 1e-9) return Fail(2, "GT_ArcXYC", $"半径太小：弦长 {d:F3} mm > 2r = {2 * r:F3} mm");

        double mx = (sx + ex) / 2, my = (sy + ey) / 2;
        double h = Math.Sqrt(Math.Max(0, r * r - d * d / 4));
        double nx = -dy / d, ny = dx / d;                 // 弦的左法向

        // 两个候选圆心，取"在该方向上扫角 ≤180°"的那个（劣弧）
        var c1 = (X: mx + h * nx, Y: my + h * ny);
        var c2 = (X: mx - h * nx, Y: my - h * ny);
        var center = Sweep(c1.X, c1.Y) is double s1 && InDir(s1, dir) ? c1 : c2;

        var direction = dir == 0 ? ArcDirection.Cw : ArcDirection.Ccw;

        try
        {
            _physics.Arc2D(new[] { (int)_crdAxes[0], (int)_crdAxes[1] },
                           center.X, center.Y, ex, ey, direction,
                           _crdProfile.SynVel * 1000.0 / _pulsesPerMm,
                           PulsePerMs2ToMm(_crdProfile.SynAcc),
                           PulsePerMs2ToMm(_crdProfile.SynAcc));
        }
        catch (MotionException ex2)
        {
            return Fail(2, "GT_ArcXYC", ex2.Message);
        }

        Log($"GT_ArcXYC({crd},{xPulse:0.###},{yPulse:0.###},{rPulse:0.###},{(int)dir}) → 0" +
            $"（终点 {ex:F2},{ey:F2} mm，r={r:F2}，圆心反推为 {center.X:F2},{center.Y:F2}，{(dir == 0 ? "顺时针" : "逆时针")}）");

        return 0;

        // 相对某个候选圆心的扫角（弧度，带符号）
        double? Sweep(double cx, double cy)
        {
            double a0 = Math.Atan2(sy - cy, sx - cx);
            double a1 = Math.Atan2(ey - cy, ex - cx);
            double sw = a1 - a0;
            if (dir == 1) { while (sw <= 0) sw += 2 * Math.PI; }
            else { while (sw >= 0) sw -= 2 * Math.PI; }
            return sw;
        }

        // 扫角方向对不对 + 是不是劣弧
        static bool InDir(double sweep, short d) => d == 1 ? sweep > 0 && sweep <= Math.PI : sweep < 0 && sweep >= -Math.PI;
    }

    /// <inheritdoc />
    public short BufClear(short crd)
    {
        _physics.ClearGroupFifo(new[] { (int)_crdAxes[0], (int)_crdAxes[1] });
        Log($"GT_BufClear({crd}) → 0（清空插补缓存区）");
        return 0;
    }

    /// <inheritdoc />
    public short CrdSpace(short crd, out int space)
    {
        space = _physics.GroupFifoFree(new[] { (int)_crdAxes[0], (int)_crdAxes[1] });
        VendorApiLog.Query($"GT_CrdSpace({crd}) → {space} 段（只报剩余，不报已用）");
        return 0;
    }

    /// <inheritdoc />
    public short GetCrdPos(short crd, short dimension, double[] posPulse)
    {
        if (posPulse.Length < dimension) return Fail(7, "GT_GetCrdPos", "数组长度不足");
        for (int i = 0; i < dimension; i++)
            posPulse[i] = MmToPulse(_physics.GetAxis(_crdAxes[i]).CommandPos);

        VendorApiLog.Query($"GT_GetCrdPos({crd},{dimension},…) → [{string.Join(",", posPulse.Take(dimension).Select(p => p.ToString("0.###", CultureInfo.InvariantCulture)))}] 脉冲");
        return 0;
    }

    // ================================================================
    // 小工具：单位换算（影子层里唯一需要"翻译"的地方）
    // ================================================================

    /// <summary>mm → 脉冲。</summary>
    private double MmToPulse(double mm) => mm * _pulsesPerMm;

    /// <summary>脉冲 → mm。</summary>
    private double PulseToMm(double pulse) => pulse / _pulsesPerMm;

    /// <summary>脉冲/ms² → mm/s²。乘 1e6 是因为 ms² 与 s² 差 6 个数量级。</summary>
    private double PulsePerMs2ToMm(double pulsePerMs2) => pulsePerMs2 * 1e6 / _pulsesPerMm;

    /// <summary>记一条指令类调用。</summary>
    private static void Log(string s) => VendorApiLog.Command(s);

    /// <summary>记一条失败，并把错误码原样返回（模拟真 DLL 的返回码风格：0 成功、非 0 失败）。</summary>
    private short Fail(short code, string call, string? detail = null)
    {
        VendorApiLog.Command($"{call} → {code}{(detail == null ? "" : $"（{detail}）")}");
        return code;
    }
}