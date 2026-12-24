using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Cards;

/// <summary>
/// 固高返回码的"边界翻译器"：DLL 的 short 错误码只允许在这个文件附近出现，
/// 一旦越过适配器就不能再是 short 了（否则每个调用点都要写 if (code != 0)，一定有人漏）。
///
/// 固高的返回码风格和雷赛不同：
///   · 雷赛是"函数名 + 错误码"两段式，错误码表按函数族分；
///   · 固高是<b>统一的 0/非 0</b>，非 0 的含义相当笼统（"指令执行错误"、"参数错误"），
///     真正的原因往往要靠 GT_GetSts 的状态字去猜（是没使能？没建坐标系？还是缓冲区满？）。
/// 这一条本身就是"为什么上位机日志要记全"的理由。
/// </summary>
internal static class GoogolCheck
{
    /// <summary>返回码为 0 就过，非 0 直接抛异常，把"哪个调用失败"和"错误码含义"一起写进消息。</summary>
    public static void Ok(short code, string op)
    {
        if (code == 0) return;
        throw new MotionException($"{op} 失败：返回 {code}（{Describe(code)}）", 5000 + code);
    }

    /// <summary>把固高的通用返回码翻成中文。未收录的码老实说"查手册"，不猜。</summary>
    public static string Describe(short code) => code switch
    {
        0 => "成功",
        1 => "指令执行错误（当前状态不允许该指令：多半是没使能 / 没建坐标系 / 轴还在报警）",
        2 => "参数错误（超出范围，或圆弧的几何条件不成立）",
        3 => "内存分配失败",
        4 => "设备未打开或资源被占用（忘了 GT_Open？或上一次没 GT_Close）",
        7 => "参数非法（速度/加速度 ≤ 0 之类）",
        8 => "缓冲区满（插补缓存区没空位，上位机要退避重试）",
        13 => "指令被取消",
        _ => "错误码未收录，请对照固高手册的返回码表"
    };
}