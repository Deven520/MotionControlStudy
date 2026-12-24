using MotionControlDemo.Abstractions;

namespace MotionControlDemo.Cards;

/// <summary>
/// 厂商错误码 → 异常的边界。
///
/// 规则只有一条（文档 §10.2 规则二）：<b>short 错误码在适配器边界就转成异常</b>。
/// 否则每个调用点都要写 if (code != 0)，最后一定有人漏 —— 漏的那一处就是现场"轴不动也不报错"。
/// </summary>
internal static class LeadshineCheck
{
    /// <summary>非 0 就抛。errorCode 原样带进异常，排查时先看码再看 message。</summary>
    internal static void Ok(short code, string op)
    {
        if (code != 0) throw new MotionException($"{op} 失败，错误码 {code}（{Describe(code)}）", code);
    }

    /// <summary>
    /// 错误码解释。⚠ 各家错误码表完全不同，这里只列影子层会返回的几个和自己约定的码，
    /// 接真卡时按你手上那版手册补全 —— 别猜，猜出来的码会让你在现场查错方向。
    /// </summary>
    internal static string Describe(short code) => code switch
    {
        0 => "成功",
        1 => "指令参数错误",
        7 => "运动参数非法（速度/加减速时间为 0 或负）",
        13 => "缓冲区满 / 设备忙",
        2001 => "轴报警未复位",
        2002 => "伺服未使能",
        2003 => "超出软限位",
        2101 => "报警状态下不能使能",
        _ => "详见厂商手册错误码表"
    };
}