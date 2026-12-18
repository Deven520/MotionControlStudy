namespace MotionControlDemo.Abstractions;

/// <summary>
/// 运动控制异常。
/// 原生 DLL 返回的 short 错误码必须在适配器边界就转成这个异常，
/// 不允许 short 渗透到业务层（否则每个调用点都要写 if (code != 0)，一定有人漏）。
/// </summary>
public sealed class MotionException : Exception
{
    /// <summary>
    /// 错误码。约定：1xxx = 缓冲区/指令类，2xxx = 轴状态类，3xxx = 轴/组归属类，4xxx = 插补参数类。
    /// 排查时先看码再看 message，比字符串匹配可靠。
    /// </summary>
    public int Code { get; }

    /// <summary>用一条中文消息和错误码构造异常。</summary>
    public MotionException(string message, int code = -1) : base(message) => Code = code;
}
