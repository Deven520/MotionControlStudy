using System.Windows;
using MotionControlDemo.ViewModels;

namespace MotionControlDemo;

/// <summary>
/// 主窗口。只做三件事：创建 ViewModel、设为 DataContext、把几个按钮的点击转给它。
/// 业务逻辑一行都不写在这里 —— 这是 WPF 项目能做单元测试的前提。
/// </summary>
public partial class MainWindow : Window
{
    /// <summary>整个界面的唯一数据源。XAML 里所有 {Binding} 都指向它。</summary>
    private readonly MainViewModel _vm = new();

    /// <summary>构造窗口：绑数据、挂上"首次加载初始化"和"关闭时释放"两个钩子。</summary>
    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        Loaded += (_, _) => _vm.Initialize();
        Closed += (_, _) => _vm.Shutdown();
    }

    /// <summary>「① 初始化」按钮：启动引擎 + 伺服使能 + 归位。</summary>
    private void OnInitialize(object sender, RoutedEventArgs e) => _vm.Initialize();

    /// <summary>FIFO 深度预设 1：复现"每段都停"的接刀痕。</summary>
    private void OnPresetFifo1(object sender, RoutedEventArgs e) => _vm.FifoCapacity = 1;

    /// <summary>FIFO 深度预设 8：能看到周期性塌陷。</summary>
    private void OnPresetFifo8(object sender, RoutedEventArgs e) => _vm.FifoCapacity = 8;

    /// <summary>FIFO 深度预设 64：足够深，运动才真正连续。</summary>
    private void OnPresetFifo64(object sender, RoutedEventArgs e) => _vm.FifoCapacity = 64;
}
