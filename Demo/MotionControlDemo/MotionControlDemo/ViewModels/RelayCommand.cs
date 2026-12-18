using System.Windows.Input;

namespace MotionControlDemo.ViewModels;

/// <summary>
/// ICommand 的最小实现：把"一个无参方法"包装成按钮能绑定的命令。
/// WPF 里按钮的 Command="{Binding XxxCommand}" 靠的就是这个接口。
/// </summary>
public sealed class RelayCommand : ICommand
{
    /// <summary>按钮点击真正要执行的动作，构造时注入，之后不再变。</summary>
    private readonly Action _execute;

    /// <summary>可用性判断函数。为 null 表示"永远可点"（例如停止按钮要一直亮着）。</summary>
    private readonly Func<bool>? _canExecute;

    /// <summary>
    /// 构造命令。<paramref name="canExecute"/> 返回 false 时按钮自动变灰（不用手写 IsEnabled）。
    /// </summary>
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    /// <summary>命令可用性变化事件。WPF 会订阅它来刷新按钮的灰色状态。</summary>
    public event EventHandler? CanExecuteChanged;

    /// <summary>当前是否可执行。没提供判断函数时默认永远可执行。</summary>
    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    /// <summary>执行命令（按钮被点一下就走这里）。</summary>
    public void Execute(object? parameter) => _execute();

    /// <summary>
    /// 手动通知界面"我的可用性变了"。
    /// 只在状态确实变化时调用 —— 每帧都调会让按钮不停重绘。
    /// </summary>
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
