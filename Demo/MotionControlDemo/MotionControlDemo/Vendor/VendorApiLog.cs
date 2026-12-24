using System.Collections.Concurrent;

namespace MotionControlDemo.Vendor;

/// <summary>
/// 厂商 API 调用日志。这是"无硬件学真卡"的核心设施：
/// 影子层每执行一次 dmc_xxx / GT_xxx，就往这里写一行，
/// 你在界面上看到的，就是真机上会发给 DLL 的那串调用。
///
/// 设计上刻意做得极简（静态环形缓冲 + 版本号），因为它不该成为业务依赖：
/// 谁都可以读，只有影子层会写。
/// </summary>
public static class VendorApiLog
{
    /// <summary>最多保留多少行。100 段圆弧 + 参数设置 ≈ 200 行，400 行够看两圈。</summary>
    public const int Capacity = 400;

    /// <summary>
    /// 是否记录"查询类"调用（dmc_get_* / dmc_check_done）。
    /// 默认关：轮询一秒能刷上千行，会把指令类调用淹没。
    /// 想看的时候打开，就能看到"查询有多频繁"这件事本身。
    /// </summary>
    public static bool ShowQueries { get; set; }

    private static readonly Queue<string> _lines = new(Capacity);
    private static readonly object _sync = new();

    /// <summary>版本号。界面靠它判断"日志变了没有"，避免每帧都重建字符串。</summary>
    private static long _version;

    /// <summary>日志版本。变了就说明有新行。</summary>
    public static long Version => Interlocked.Read(ref _version);

    /// <summary>记一条"指令类"调用（会真正改变卡的状态，比如 dmc_pmove）。</summary>
    public static void Command(string call) => Add(call);

    /// <summary>记一条"查询类"调用。默认不记，见 <see cref="ShowQueries"/>。</summary>
    public static void Query(string call)
    {
        if (ShowQueries) Add(call);
    }

    private static void Add(string line)
    {
        lock (_sync)
        {
            _lines.Enqueue(line);
            while (_lines.Count > Capacity) _lines.Dequeue();
            Interlocked.Increment(ref _version);
        }
    }

    /// <summary>取当前全部日志的快照。返回副本，界面拿走后随便遍历。</summary>
    public static string[] Snapshot()
    {
        lock (_sync) return _lines.ToArray();
    }

    /// <summary>清空日志。</summary>
    public static void Clear()
    {
        lock (_sync)
        {
            _lines.Clear();
            Interlocked.Increment(ref _version);
        }
    }
}