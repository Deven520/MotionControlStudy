using System.Windows;
using MotionControlDemo.Runtime;

namespace MotionControlDemo;

/// <summary>
/// 应用入口。刻意不用 StartupUri，改成手动开窗：
/// 因为要在"开窗"之前先判断是不是 --selftest 模式（无界面跑自检）。
/// </summary>
public partial class App : Application
{
    /// <summary>
    /// 启动逻辑。带 --selftest 参数时跑自检并直接退出（退出码 = 失败项数上限），
    /// 否则正常打开主窗口。
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 无界面自检：dotnet run -- --selftest
        // 用来在不开窗口的情况下验证 FIFO / 规划器 / 伺服模型是否按预期工作。
        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            int code = SelfTest.Run();
            Shutdown(code);
            return;
        }

        new MainWindow().Show();
    }
}
