using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Cards;

/// <summary>
/// 正运动返回码的边界翻译器。
///
/// 正运动的 <c>ZAux_</c> 函数返回 <c>int</c>（不是 short），0 = 成功、非 0 = 失败。
/// 官方库里带了一份 <c>ERR_xxx</c> 常量表（ERR_SUCCESS / ERR_AUX_PARAERR / ERR_CONNECT…），
/// 各版本数值不完全一致，所以这里<b>不硬编码真机的数值</b>，只用一套自己的负数约定，
/// 并且把"真机请对照 zauxdll 的返回值定义"写在文案里 —— 老实比"看起来专业"重要。
/// </summary>
internal static class ZmotionCheck
{
    /// <summary>本项目沿用的错误码：0 成功；负数是我们自己约定的语义（见 <see cref="Describe"/>）。</summary>
    public static void Ok(int code, string op)
    {
        if (code == 0) return;
        throw new MotionException($"{op} 失败：返回 {code}（{Describe(code)}）", 5000 + Math.Abs(code));
    }

    /// <summary>把返回码翻成中文。</summary>
    public static string Describe(int code) => code switch
    {
        0 => "成功",
        -1 => "参数错误或指令被拒绝（速度 ≤ 0、目标超软限位、轴在报警…）",
        -2 => "未连接控制器（忘了 ZAux_OpenEth，或网线/IP 不对）",
        -3 => "缓冲区满 / 控制器忙（上位机要退避重试）",
        -4 => "轴号越界（正运动的轴号是全局的，超过控制器轴数就报这个）",
        _ => "真机返回码请对照 zauxdll 的 ERR_xxx 定义"
    };
}