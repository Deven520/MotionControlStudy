using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MotionControlDemo.ViewModels;

/// <summary>
/// MVVM 的极简基类：只做一件事 —— 属性值变了通知界面。
/// 真实项目可以换成 CommunityToolkit.Mvvm 的 ObservableObject，
/// 这里手写一遍是为了看清"通知"本身没有魔法。
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <summary>属性变化事件。WPF 绑定的引擎就是靠它知道该刷新哪个控件。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 触发属性变化通知。<paramref name="name"/> 由编译器自动填成调用方的属性名。
    /// </summary>
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>
    /// 给字段赋值的标准写法：值相同就不通知（避免界面无意义重绘），值不同才通知。
    /// 返回 true 表示确实改了。
    ///
    /// 为什么要判相等？这个 demo 有 20 ms 一帧的采样，如果不判，
    /// 每帧都会触发几十个控件重绘，CPU 白烧。
    /// </summary>
    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
