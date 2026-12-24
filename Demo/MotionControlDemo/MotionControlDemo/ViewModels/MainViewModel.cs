using MotionControlDemo.Abstractions;
using MotionControlDemo.Cards;
using MotionControlDemo.Controls;
using MotionControlDemo.Runtime;
using MotionControlDemo.Vendor;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace MotionControlDemo.ViewModels;

/// <summary>
/// 主界面 ViewModel：把仿真卡的状态搬给界面，把按钮点击搬给工艺层。
///
/// 采样用 20 ms 的 DispatcherTimer，比控制周期（1 ms）慢 20 倍 —— 这是刻意的。
/// 界面只负责"把运动画得看得过去"，绝不能反过来影响控制时序；
/// 真实项目里界面线程卡一下不能让轴停一下，这个比例关系就是那条界线。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    // ================================================================
    // 基础设施
    // ================================================================

    /// <summary>
    /// 当前使用的控制卡。类型是接口，所以"仿真卡 / 雷赛影子层 / 将来的真卡"可以随时换，
    /// 换卡只需重新 <see cref="AttachCard"/>，业务代码一行不改 —— 这就是分层要验收的那件事。
    /// </summary>
    private IMotionCard _card;

    /// <summary>工艺层（上层）。ViewModel 只跟它打交道，不直接拼指令段 —— 这是分层的界线。</summary>
    private MotionService _service;

    /// <summary>X 轴句柄。通过 IAxis 接口访问，所以换真实卡时这段代码不用改。</summary>
    private IAxis _x;

    /// <summary>Y 轴句柄。</summary>
    private IAxis _y;

    /// <summary>上次刷新日志时的版本号。用它判断"要不要重建日志文本"，避免每 20 ms 拼一次大字符串。</summary>
    private long _logVersion = -1;

    /// <summary>
    /// 界面刷新定时器（20 ms）。它只负责"从卡里取快照 → 更新属性"，
    /// 不参与任何运动计算，所以它慢一点、抖一点都不会影响控制。
    /// </summary>
    private readonly DispatcherTimer _uiTimer;

    /// <summary>本次运行的取消源。点「停止」时 Cancel，指令下发路径会立刻感知并退出。</summary>
    private CancellationTokenSource? _cts;

    /// <summary>本次运行的秒表，用于显示"实际耗时"。每次开始重新 Restart。</summary>
    private readonly Stopwatch _runWatch = new();

    // ================================================================
    // 采样缓冲
    // ================================================================

    /// <summary>轨迹点缓冲容量。4000 点 × 20 ms ≈ 80 s，足够装下最慢的一次 FIFO=1 运行。</summary>
    private const int TrailCapacity = 4000;

    /// <summary>示波器采样容量。1000 点 × 20 ms = 20 s，正好是横轴窗口长度。</summary>
    private const int ScopeCapacity = 1000;

    /// <summary>界面采样周期（秒）。必须和刷新定时器的 20 ms 一致，否则时间轴会算错。</summary>
    private const double SampleSeconds = 0.02;

    /// <summary>实际轨迹点（X 实际位置, Y 实际位置）。界面重绘时整块交给 XYPlot。</summary>
    private readonly List<Point> _trail = new(TrailCapacity);

    /// <summary>X 轴跟随误差采样环（mm）。老的从头部删，保持定长。</summary>
    private readonly List<double> _errX = new(ScopeCapacity);

    /// <summary>Y 轴跟随误差采样环（mm）。</summary>
    private readonly List<double> _errY = new(ScopeCapacity);

    /// <summary>上一帧的极角（弧度）。算圈数要用它和本帧比，第一帧设为 NaN 表示"还没基准"。</summary>
    private double _prevAng = double.NaN;

    /// <summary>累计转角（弧度）。Math.Abs 累加后除以 2π 就是圈数 —— 比"看 Y 是否过零"可靠得多。</summary>
    private double _accAngle;

    // ================================================================
    // 参数（与界面滑块双向绑定）
    // ================================================================

    /// <summary>目标圆半径（mm）。</summary>
    private double _radius = 40;

    /// <summary>进给速度（mm/s），即插补的合成速度。</summary>
    private double _feed = 100;

    /// <summary>加减速度（mm/s²），加速和减速用同一个值。</summary>
    private double _acc = 500;

    /// <summary>指令缓冲深度（段）。1 会让每段都停，8/64 才能连续跑。</summary>
    private int _fifoCapacity = 8;

    // ================================================================
    // 显示状态（全部通过 SetField 通知界面）
    // ================================================================

    /// <summary>是否正在运行。它反向控制大部分按钮的可用性，防止运行中重复启动。</summary>
    private bool _isBusy;

    /// <summary>状态栏文字："未初始化 / 已使能 / 运行中 / 已停止 …"。</summary>
    private string _statusText = "未初始化";

    /// <summary>模式栏文字："连续插补 / 逐条下发"。</summary>
    private string _modeText = "—";

    /// <summary>理论耗时（按运动学算出的理论值），运行一开始就显示，用于中途停止后也能对比。</summary>
    private string _theoreticalText = "—";

    /// <summary>实际耗时（秒表测出的真实值）。</summary>
    private string _actualText = "—";

    /// <summary>实际 / 理论 比值。接近 1.0 说明指令流跟得上，明显大于 1 就是缓冲下溢。</summary>
    private string _ratioText = "";

    /// <summary>已运行时间。</summary>
    private string _elapsedText = "0.00 s";

    /// <summary>已完成圈数（按累计转角算）。</summary>
    private string _cycleText = "0";

    /// <summary>轴状态文字（Disabled / Standstill / Moving …）。</summary>
    private string _axisStateText = "Disabled";

    /// <summary>缓冲占用文字，形如 "3 / 8"。</summary>
    private string _fifoText = "0 / 8";

    /// <summary>当前合成速度（mm/s）。</summary>
    private string _velText = "0.0";

    /// <summary>X/Y 两轴的指令位置、实际位置、跟随误差（mm）。界面每帧刷新这一组。</summary>
    private double _xCmd, _xAct, _xErr, _yCmd, _yAct, _yErr;

    /// <summary>轨迹的只读快照。不直接绑 List，是因为运行中 List 还在被改，绑定会抛异常。</summary>
    private IReadOnlyList<Point> _trailView = Array.Empty<Point>();

    /// <summary>指令位置点（界面上画成小方框，走在目标圆上）。</summary>
    private Point _commandPoint;

    /// <summary>实际位置点（界面上画成实心点，滞后于指令点，滞后量就是跟随误差）。</summary>
    private Point _actualPoint;

    /// <summary>示波器数据快照（误差环 + 窗口长度）。同样用不可变对象，避免跨线程访问冲突。</summary>
    private ScopeSnapshot? _snapshot;

    /// <summary>
    /// 构造：建卡、建工艺层、绑五个命令、启动 20 ms 界面刷新定时器。
    /// 注意这里不启动引擎也不使能 —— 那是「① 初始化」按钮的事，让用户能看清每一步。
    /// </summary>
    public MainViewModel()
    {
        // 默认用内置仿真卡；下拉框切到"雷赛 DMC（影子层）"就会换卡并重新初始化
        _card = MotionCardFactory.Create(CardKind.Simulated);
        _service = new MotionService(_card);
        _x = _card.GetAxis(0);
        _y = _card.GetAxis(1);
        _card.SetFifoCapacity(_fifoCapacity);

        ContinuousCommand = new RelayCommand(() => _ = RunAsync(continuous: true), () => !IsBusy);
        SequentialCommand = new RelayCommand(() => _ = RunAsync(continuous: false), () => !IsBusy);
        StopCommand = new RelayCommand(Stop, () => IsBusy);
        ClearCommand = new RelayCommand(() =>
        {
            _card.ClearGroupFifo(new[] { 0, 1 });
            StatusText = "缓冲区已清空";
        });
        ResetCommand = new RelayCommand(ResetAll);
        ClearLogCommand = new RelayCommand(() => VendorApiLog.Clear());

        _uiTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(20)
        };
        _uiTimer.Tick += (_, _) => RefreshFrame();
        _uiTimer.Start();
    }

    // ---------------- 绑定属性 ----------------

    /// <summary>圆半径（mm），限制 5~150。改它只影响下一次运行。</summary>
    public double Radius
    {
        get => _radius;
        set { if (SetField(ref _radius, Math.Clamp(value, 5, 150))) OnPropertyChanged(nameof(UnitsText)); }
    }

    /// <summary>进给速度（mm/s），限制 5~500。这是沿弧长的速度，不是单轴速度。</summary>
    public double Feed
    {
        get => _feed;
        set { if (SetField(ref _feed, Math.Clamp(value, 5, 500))) OnPropertyChanged(nameof(UnitsText)); }
    }

    /// <summary>加速度（mm/s²），限制 50~5000。减速度取同值。</summary>
    public double Acc
    {
        get => _acc;
        set => SetField(ref _acc, Math.Clamp(value, 50, 5000));
    }

    /// <summary>
    /// 指令缓冲区深度（段），限制 1~512。整个 demo 最重要的一个开关：
    /// 设 1 复现"每段都停"，设 64 才能连续。
    /// </summary>
    public int FifoCapacity
    {
        get => _fifoCapacity;
        set => SetField(ref _fifoCapacity, Math.Clamp(value, 1, 512));
    }

    /// <summary>是否正在运行。它一变，连续/逐条按钮变灰、停止按钮点亮。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            ContinuousCommand.RaiseCanExecuteChanged();
            SequentialCommand.RaiseCanExecuteChanged();
            StopCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>状态栏文字：未初始化 / 运行中 / 已停止 / 完成 N 段。</summary>
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }

    /// <summary>本次运行用的下发方式：连续（边执行边补）或逐条（每段等规划结束）。</summary>
    public string ModeText { get => _modeText; private set => SetField(ref _modeText, value); }

    /// <summary>理论耗时（s）。连续模式按整条路径一次规划算，逐条模式按每段都停算。</summary>
    public string TheoreticalText { get => _theoreticalText; private set => SetField(ref _theoreticalText, value); }

    /// <summary>实际耗时（s）。</summary>
    public string ActualText { get => _actualText; private set => SetField(ref _actualText, value); }

    /// <summary>实际 ÷ 理论。接近 1 说明没有停顿，5 以上说明每段都在停。</summary>
    public string RatioText { get => _ratioText; private set => SetField(ref _ratioText, value); }

    /// <summary>本次已跑时间（s），运行中实时刷新。</summary>
    public string ElapsedText { get => _elapsedText; private set => SetField(ref _elapsedText, value); }

    /// <summary>已跑圈数。用累计转角算，比"看 Y 是否过零"稳。</summary>
    public string CycleText { get => _cycleText; private set => SetField(ref _cycleText, value); }

    /// <summary>轴状态文字（Disabled / Ready / Moving / Error），这里显示 X 轴。</summary>
    public string AxisStateText { get => _axisStateText; private set => SetField(ref _axisStateText, value); }

    /// <summary>缓冲占用文字，"已用 / 容量"。它掉到 0 就意味着下溢，下一刻必停车。</summary>
    public string FifoText { get => _fifoText; private set => SetField(ref _fifoText, value); }

    /// <summary>沿路径的当前速度（mm/s）。</summary>
    public string VelText { get => _velText; private set => SetField(ref _velText, value); }

    /// <summary>X 轴指令位置（mm）。</summary>
    public double XCmd { get => _xCmd; private set => SetField(ref _xCmd, value); }

    /// <summary>X 轴实际位置（mm）。</summary>
    public double XAct { get => _xAct; private set => SetField(ref _xAct, value); }

    /// <summary>X 轴跟随误差（mm）。</summary>
    public double XErr { get => _xErr; private set => SetField(ref _xErr, value); }

    /// <summary>Y 轴指令位置（mm）。</summary>
    public double YCmd { get => _yCmd; private set => SetField(ref _yCmd, value); }

    /// <summary>Y 轴实际位置（mm）。</summary>
    public double YAct { get => _yAct; private set => SetField(ref _yAct, value); }

    /// <summary>Y 轴跟随误差（mm）。</summary>
    public double YErr { get => _yErr; private set => SetField(ref _yErr, value); }

    /// <summary>实际轨迹点序列（mm），交给 XYPlot 画蓝线。只保留最近 4000 点。</summary>
    public IReadOnlyList<Point> Trail { get => _trailView; private set => SetField(ref _trailView, value); }

    /// <summary>指令位置点（mm），图上画成空心圈。</summary>
    public Point CommandPoint { get => _commandPoint; private set => SetField(ref _commandPoint, value); }

    /// <summary>实际位置点（mm），图上画成实心红点。它和空心圈之间的距离就是跟随误差。</summary>
    public Point ActualPoint { get => _actualPoint; private set => SetField(ref _actualPoint, value); }

    /// <summary>示波器的一帧数据（X/Y 跟随误差最近 20 s）。每 20 ms 换一帧。</summary>
    public ScopeSnapshot? Snapshot { get => _snapshot; private set => SetField(ref _snapshot, value); }

    /// <summary>脉冲当量说明文字，例如"13,107.2 pulse/mm（17 位编码器，导程 10 mm）"。</summary>
    public string UnitsText => _x.Units.ToString();

    /// <summary>
    /// 当前进给速度下的脉冲频率（MHz）。
    /// 这是选型时的硬指标：卡的脉冲输出上限通常 1~4 MHz，超了就丢脉冲、位置漂移。
    /// </summary>
    public string PulseFreqText
    {
        get
        {
            double hz = _x.Units.PulseFrequencyHz(Feed);
            return $"{hz / 1e6:F2} MHz（需校核控制卡脉冲输出上限）";
        }
    }

    /// <summary>「连续画圆」命令：边执行边补，保持缓冲有货。</summary>
    public RelayCommand ContinuousCommand { get; }

    /// <summary>「逐条画圆」命令：每段都等规划结束，故意复现错误写法。</summary>
    public RelayCommand SequentialCommand { get; }

    /// <summary>「停止」命令：取消下发 + 急停 + 清缓冲。只在运行中可用。</summary>
    public RelayCommand StopCommand { get; }

    /// <summary>「清缓冲」命令：只清 FIFO，不停当前段。</summary>
    public RelayCommand ClearCommand { get; }

    /// <summary>「复位」命令：取消、急停、清缓冲、清报警、重新使能、归位到圆周起点。</summary>
    public RelayCommand ResetCommand { get; }

    /// <summary>「清空厂商日志」命令：只是清界面上的记录，不影响卡。</summary>
    public RelayCommand ClearLogCommand { get; }

    // ---------------- 控制卡切换 ----------------

    /// <summary>下拉框的全部选项。空壳卡也列出来，选它会被明确告知"未实现"，而不是悄悄没反应。</summary>
    public IReadOnlyList<CardOption> CardOptions { get; } = new[]
    {
        new CardOption(CardKind.Simulated),
        new CardOption(CardKind.LeadshineDmc),
        new CardOption(CardKind.GoogolGts),
        new CardOption(CardKind.Zmotion)
    };

    private CardKind _selectedCard = CardKind.Simulated;

    /// <summary>
    /// 当前选中的卡。换卡时会重建卡对象并重新初始化 —— 这是"同一套业务代码跑不同卡"的演示入口。
    /// 运行中不允许换（否则运行线程还攥着旧卡的引用，行为不可预期）。
    /// </summary>
    public CardKind SelectedCard
    {
        get => _selectedCard;
        set
        {
            if (value == _selectedCard) return;

            if (IsBusy)
            {
                StatusText = "运行中不能切换控制卡，请先停止";
                OnPropertyChanged();        // 让下拉框弹回原值
                return;
            }

            _selectedCard = value;
            OnPropertyChanged();
            SwitchCard(value);
        }
    }

    /// <summary>顶部显示的一行卡信息，例如"雷赛 DMC（影子层）· dmc_ 系列 · unit = mm"。</summary>
    public string CardDisplayText => _card.DisplayName;

    /// <summary>
    /// 厂商 API 调用日志。这是无硬件学习真卡的核心看点：
    /// 换个卡再跑一次同样的圆，这里就会变成另一套函数名和参数。
    /// </summary>
    private string _vendorLogText = "（暂无厂商 API 调用）";

    /// <summary>日志文本快照，只读。</summary>
    public string VendorLogText { get => _vendorLogText; private set => SetField(ref _vendorLogText, value); }

    // ---------------- 初始化 ----------------

    /// <summary>启动仿真引擎 + 伺服使能 + 归位到圆周起点。</summary>
    public void Initialize()
    {
        if (!_card.IsEngineRunning) _card.StartEngine();

        foreach (var a in _card.Axes)
        {
            try { a.ServoEnable(true); }
            catch (MotionException) { /* 报警未复位，忽略 */ }
        }

        HomeToCircleStart();
        StatusText = $"{_card.DisplayName} 已启动";
        AxisStateText = _x.State.ToString();
    }

    /// <summary>
    /// 换卡：停旧卡 → 释放 → 建新卡 → 重新初始化。
    ///
    /// 这里最值得看的是"释放顺序"：先 StopAll（让轴停住）→ ClearGroupFifo（清掉残留指令）→ Dispose（关卡）。
    /// 顺序反了就会"关完卡还在动"，真机上等于失控。
    /// 如果新卡是空壳（固高/正运动），会回滚到上一张卡并明确提示，而不是让界面变成一堆异常。
    /// </summary>
    private void SwitchCard(CardKind kind)
    {
        var previous = _card.Kind;

        _cts?.Cancel();
        try { _card.StopAll(true); } catch (MotionException) { }
        try { _card.ClearGroupFifo(new[] { 0, 1 }); } catch (MotionException) { }
        try { _card.Dispose(); } catch (MotionException) { }

        try
        {
            AttachCard(MotionCardFactory.Create(kind));
        }
        catch (MotionException ex)
        {
            // 空壳卡还没实现：退回上一张，把原因写在状态栏
            _selectedCard = previous;
            OnPropertyChanged(nameof(SelectedCard));
            AttachCard(MotionCardFactory.Create(previous));
            Initialize();
            StatusText = $"卡未实现：{ex.Message}";
            return;
        }

        VendorApiLog.Clear();
        Initialize();
    }

    /// <summary>把一张卡及其轴句柄装进 ViewModel。业务层的引用全部换新，旧卡不再被触碰。</summary>
    private void AttachCard(IMotionCard card)
    {
        _card = card;
        _service = new MotionService(card);
        _x = card.GetAxis(0);
        _y = card.GetAxis(1);
        card.SetFifoCapacity(FifoCapacity);

        OnPropertyChanged(nameof(CardDisplayText));
        OnPropertyChanged(nameof(UnitsText));
        OnPropertyChanged(nameof(PulseFreqText));
    }

    /// <summary>
    /// 把两轴直接摆到圆周起点 (R, 0)，并清掉轨迹与误差缓冲。
    /// 用的是 SetPosition（改指令位置，不动轨迹）而不是走一段 —— 真实设备上等价于"回零后改坐标"，
    /// 只在起步/复位时做，运动中绝不能调，否则会瞬间拉出巨大的跟随误差。
    /// </summary>
    private void HomeToCircleStart()
    {
        _card.ClearGroupFifo(new[] { 0, 1 });
        _x.SetPosition(Radius);
        _y.SetPosition(0);

        _trail.Clear();
        _errX.Clear();
        _errY.Clear();
        _prevAng = double.NaN;
        _accAngle = 0;

        _trailView = Array.Empty<Point>();
        OnPropertyChanged(nameof(Trail));
        CycleText = "0";
    }

    /// <summary>
    /// 「复位」的实现：取消下发 → 急停 → 清缓冲 → 清报警 → 重新使能 → 回圆周起点 → 清空所有显示量。
    /// 顺序不能乱：必须先停住再清缓冲，否则清完缓冲引擎还会接着跑下一段。
    /// </summary>
    private void ResetAll()
    {
        _cts?.Cancel();
        _card.StopAll(true);
        _card.ClearGroupFifo(new[] { 0, 1 });
        _card.ResetAlarms();

        foreach (var a in _card.Axes)
        {
            try { a.ServoEnable(true); }
            catch (MotionException) { }
        }

        HomeToCircleStart();
        ModeText = "—";
        TheoreticalText = "—";
        ActualText = "—";
        RatioText = "";
        ElapsedText = "0.00 s";
        StatusText = "已复位";
    }

    // ---------------- 运行 ----------------

    /// <summary>
    /// 运行一次画圆。<paramref name="continuous"/> 为 true 走"边执行边补"，false 走"每段等规划结束"。
    ///
    /// 关键点：await 之后必须回到 UI 线程（WPF 的 SynchronizationContext 保证了这一点），
    /// 所以这里的 IsBusy / 状态文字可以安全地直接改绑定属性。
    /// </summary>
    private async Task RunAsync(bool continuous)
    {
        if (IsBusy) return;

        IsBusy = true;
        ModeText = continuous ? "连续（边执行边补）" : "逐条（每段等规划结束）";
        StatusText = "运行中…";

        try
        {
            _card.SetFifoCapacity(FifoCapacity);
            HomeToCircleStart();

            var job = new CircleJob
            {
                Radius = Radius,
                Feed = Feed,
                Acc = Acc,
                Dec = Acc
            };

            double theoretical = continuous
                ? MotionService.EstimateContinuousTime(job)
                : MotionService.EstimateSequentialTime(job);

            // 先显示理论值：中途点停止也有个基准可对照
            TheoreticalText = $"{theoretical:F2} s";

            _cts = new CancellationTokenSource();
            _runWatch.Restart();

            // 返回 false = 用户点了停止（正常流程，不是异常）
            bool finished = continuous
                ? await _service.RunContinuousAsync(job, _cts.Token)
                : await _service.RunSequentialAsync(job, _cts.Token);

            if (!finished)
            {
                StatusText = "已停止";
                return;                 // finally 里会把 IsBusy 复位
            }

            _runWatch.Stop();
            double actual = _runWatch.Elapsed.TotalSeconds;

            ActualText = $"{actual:F2} s";
            RatioText = theoretical > 0.01 ? $"实际 / 理论 = {actual / theoretical:F2}×" : "";

            StatusText = $"完成：{MotionService.BuildCirclePoints(job).Count} 段，{CycleText} 圈";
        }
        catch (OperationCanceledException)
        {
            // 现在用返回值表达取消，走不到这里；留着是给 Task.Run 调度层面的取消兜底
            StatusText = "已停止";
        }
        catch (MotionException ex)
        {
            StatusText = $"运动异常：{ex.Message}（code {ex.Code}）";
        }
        catch (Exception ex)
        {
            StatusText = $"异常：{ex.Message}";
        }
        finally
        {
            _runWatch.Stop();
            IsBusy = false;
        }
    }

    /// <summary>
    /// 「停止」的实现：先 Cancel 让下发循环自己退出，再急停、再清缓冲。
    /// 只用 Stop 而不 Cancel 的话，生产任务会继续往已清空的 FIFO 里塞段。
    /// </summary>
    private void Stop()
    {
        _cts?.Cancel();
        _card.StopAll(true);
        _card.ClearGroupFifo(new[] { 0, 1 });
        StatusText = "已停止（急停 + 清缓冲）";
    }

    // ---------------- 每帧刷新 ----------------

    /// <summary>
    /// 界面每 20 ms 走一次的采样函数：把卡的实时状态抄进绑定属性，再顺手采一个轨迹点/误差点。
    /// 全程只读卡、不写卡 —— 界面永远是"观察者"，一旦它开始下指令，控制时序就被界面线程绑架了。
    /// </summary>
    private void RefreshFrame()
    {
        XCmd = _x.CommandPos;
        XAct = _x.ActualPos;
        XErr = _x.FollowingError;
        YCmd = _y.CommandPos;
        YAct = _y.ActualPos;
        YErr = _y.FollowingError;

        CommandPoint = new Point(XCmd, YCmd);
        ActualPoint = new Point(XAct, YAct);

        AxisStateText = _x.State.ToString();
        FifoText = $"{_card.GroupFifoCount(new[] { 0, 1 })} / {FifoCapacity}";
        VelText = $"{_x.CommandVel:F1}";
        ElapsedText = $"{_runWatch.Elapsed.TotalSeconds:F2} s";

        // 轨迹采样
        if (IsBusy)
        {
            _trail.Add(new Point(XAct, YAct));
            if (_trail.Count > TrailCapacity) _trail.RemoveAt(0);
            Trail = _trail.ToArray();
        }

        // 跟随误差采样（匀速时稳定，停机瞬间掉到 0）
        _errX.Add(XErr);
        _errY.Add(YErr);
        if (_errX.Count > ScopeCapacity) { _errX.RemoveAt(0); _errY.RemoveAt(0); }

        Snapshot = new ScopeSnapshot
        {
            Series = new[]
            {
                new ScopeSeries { Name = "X 跟随误差", Color = Color.FromRgb(0x2C, 0x6F, 0xB5), Values = _errX.ToArray() },
                new ScopeSeries { Name = "Y 跟随误差", Color = Color.FromRgb(0xC0, 0x39, 0x2B), Values = _errY.ToArray() }
            },
            WindowSeconds = ScopeCapacity * SampleSeconds
        };

        // 圈数：累计转角（跨 ±π 归一），比"看 Y 过零"稳 —— 采样点稀疏时过零那一拍可能刚好丢掉
        double ang = Math.Atan2(YAct, XAct);          // 圆心在原点
        if (!double.IsNaN(_prevAng))
        {
            double d = ang - _prevAng;
            if (d > Math.PI) d -= 2 * Math.PI;
            else if (d < -Math.PI) d += 2 * Math.PI;
            _accAngle += d;
            CycleText = Math.Round(Math.Abs(_accAngle) / (2 * Math.PI)).ToString();
        }
        _prevAng = ang;

        // 厂商日志：只在版本号变化时重建字符串，避免每 20 ms 拼接一次
        if (VendorApiLog.Version != _logVersion)
        {
            _logVersion = VendorApiLog.Version;
            var lines = VendorApiLog.Snapshot();
            VendorLogText = lines.Length == 0
                ? "（暂无厂商 API 调用）"
                : string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>关窗口时调用：取消运行、停掉界面定时器、停止引擎线程。顺序不能反 —— 先停定时器再停引擎，避免读到半边状态。</summary>
    public void Shutdown()
    {
        _cts?.Cancel();
        _uiTimer.Stop();
        _card.Dispose();
    }
}

/// <summary>
/// 控制卡下拉框的一项。只承载"枚举 + 显示文字"，
/// 界面用 DisplayMemberPath="Text" + SelectedValuePath="Kind" 直接绑定，不用写转换器。
/// </summary>
public sealed class CardOption
{
    /// <summary>用卡类型构造。</summary>
    public CardOption(CardKind kind) => Kind = kind;

    /// <summary>卡类型（下拉框的值）。</summary>
    public CardKind Kind { get; }

    /// <summary>显示文字，例如"雷赛 DMC（影子层，无需硬件）"。</summary>
    public string Text => MotionCardFactory.Describe(Kind);
}
