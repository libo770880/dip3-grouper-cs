using System.Windows;

namespace Dip3GrouperApp.Desktop;

/// <summary>
/// 窗口工作区适配（2026-10-21 首版 / 2026-12-16 强化）。
///
/// 低配机常是 1024×768 甚至更低，个别还开着 125% 缩放。窗口默认尺寸
/// （主窗 1300×870 / 后台 1220×820）比屏幕大时，CenterScreen 居中会把
/// 顶部自绘标题栏整条推出屏幕外——用户看到的是「头部菜单导航不见了」。
///
/// 首版只在主窗 / 后台窗的 SourceInitialized 显式调一次，且把尺寸钳到
/// 工作区 100%（低分辨率下窗口顶满整屏，显臃肿）；本次补齐三类缺口：
///   1. 全局覆盖：RegisterClassHandler 捕获所有 Window 的 SourceInitialized，
///      主窗、后台窗、以及之后 new 出来的各类弹窗（更新进度、Wuhao 详情等）自动适配，
///      无需在每个弹窗里手写调用。
///   2. 高度适中：首次尺寸取「声明尺寸 ∩ 工作区 × FillRatio」，四周留白，
///      低分辨率下不再顶满任务栏；下限同时放低，避免把赋值顶回去。
///   3. 动态重算：分辨率 / DPI 变化（SystemEvents.DisplaySettingsChanged、
///      Window.DpiChanged）后对存活窗口重钳，只收越界、不强行改回理想尺寸，
///      尊重用户已摆好的布局。
///
/// 钳制按「首次声明尺寸」计算并缓存（幂等）：主窗 / 后台窗原有的显式调用与
/// 全局 handler 叠加时结果一致，不会把窗口越缩越小。
///
/// 离屏诊断窗（截图 / 自检用：Left/Top ≤ -1000 或 Opacity &lt; 0.5）自动豁免，
/// 保持原有离屏渲染尺寸，不受本适配影响。
/// </summary>
public static class WinFit
{
    /// <summary>窗口尺寸最多占工作区的比例，四周留白，避免低分辨率下顶满整屏。</summary>
    private const double FillRatio = 0.92;

    /// <summary>
    /// 全局窗口适配结束后的回调（由 App 注册，把当前缩放倍数透写给后续创建的 WPF 弹窗）。
    /// 只在 WinFit 里持有 <c>Action&lt;Window&gt;</c>，不引用具体窗口类型，避免基础层反向依赖。
    /// </summary>
    public static Action<Window> WindowReady;

    /// <summary>缓存窗口首次声明尺寸，保证重复钳制幂等。</summary>
    private static readonly DependencyProperty DeclaredSizeProperty =
        DependencyProperty.RegisterAttached("DeclaredSize", typeof(Size), typeof(WinFit),
            new PropertyMetadata(default(Size)));

    private static bool _installed;

    /// <summary>
    /// 全局安装：进程内调用一次即可。注册「所有 Window 创建时钳制」+ 分辨率/DPI 变化时重钳。
    /// 由 App.OnStartup 在第一个窗口出现前调用；重复调用安全。
    /// </summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        // 所有 Window（含子类与后续弹窗）加载后统一适配。用公开的 LoadedEvent 路由事件
        // 做全局 class handler —— SourceInitializedEvent 非公开，无法这样注册。
        // 大窗（主窗 / 后台窗）在自身 OnSourceInitialized 已先钳过一次，这里幂等 no-op；
        // 弹窗在这里首次钳制；诊断离屏窗按 Left=-32000 豁免。
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is Window w) { Clamp(w, true); WindowReady?.Invoke(w); }
            }));

        // DPI 随显示器 / 缩放变化：同样对所有已存在窗口重钳（只收越界）。
        EventManager.RegisterClassHandler(typeof(Window), Window.DpiChangedEvent,
            new DpiChangedEventHandler((_, _) => ReClampAll()));

        // 分辨率 / 显示器插拔：系统级事件，统一重钳存活窗口。
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => ReClampAll();
    }

    /// <summary>兼容旧调用：首次钳制（供未走全局安装的窗口显式调用）。</summary>
    public static void ClampToWorkArea(Window w) => Clamp(w, true);

    /// <summary>分辨率 / DPI 变化后对所有存活窗口重钳（只收越界，不改用户已摆好的尺寸）。</summary>
    private static void ReClampAll()
    {
        var app = Application.Current;
        if (app == null) return;
        foreach (Window w in app.Windows)
            Clamp(w, false);
    }

    /// <summary>
    /// 把窗口尺寸 / 位置钳进主屏工作区。
    /// <paramref name="first"/> 为真时按缓存的「声明尺寸」重新计算适中值（幂等）；
    /// 为假时只收越界，尊重用户已手动调整过的布局。
    /// </summary>
    private static void Clamp(Window w, bool first)
    {
        if (w == null || IsOffscreen(w)) return;
        var wa = SystemParameters.WorkArea;
        if (wa.IsEmpty || wa.Width <= 0 || wa.Height <= 0) return;

        if (first)
        {
            // 首次进入：记录声明尺寸（此时可能已被上一次钳制改过，取声明值与当前较大者）。
            var declared = (Size)w.GetValue(DeclaredSizeProperty);
            if (declared.IsEmpty || declared.Width <= 0 || declared.Height <= 0)
            {
                declared = new Size(w.Width, w.Height);
                w.SetValue(DeclaredSizeProperty, declared);
            }

            // 目标 = 声明尺寸 ∩ 工作区×FillRatio（四周留白，低分辨率不顶满任务栏）。
            var fit = FitSize(declared, new Size(wa.Width, wa.Height));
            // 下限同步降到目标尺寸，否则 XAML 里的 MinWidth/MinHeight 会把赋值顶回去。
            if (w.MinWidth > fit.Width) w.MinWidth = fit.Width;
            if (w.MinHeight > fit.Height) w.MinHeight = fit.Height;
            w.Width = fit.Width;
            w.Height = fit.Height;
        }
        else
        {
            // 重算只收越界：高分屏拉大过的窗口，切小屏时被拉回，切回大屏不强放大。
            if (w.MinWidth > wa.Width) w.MinWidth = wa.Width;
            if (w.MinHeight > wa.Height) w.MinHeight = wa.Height;
            if (w.Width > wa.Width) w.Width = wa.Width;
            if (w.Height > wa.Height) w.Height = wa.Height;
        }

        // 位置：仅在越出可视范围时重居中；多屏正常摆放不打扰。
        if (w.Left < wa.Left || w.Top < wa.Top ||
            w.Left + w.Width > wa.Right || w.Top + w.Height > wa.Bottom)
        {
            w.Left = wa.Left + System.Math.Max(0, (wa.Width - w.Width) / 2);
            w.Top = wa.Top + System.Math.Max(0, (wa.Height - w.Height) / 2);
        }
    }

    /// <summary>离屏诊断窗豁免：截图 / 自检窗先移出可视区再 Show，钳制不能把它们拽回来。</summary>
    private static bool IsOffscreen(Window w) =>
        w.Left <= -1000 || w.Top <= -1000 || w.Opacity < 0.5;

    /// <summary>
    /// 纯函数版尺寸适配（自检用，不依赖真实 Hwnd）：给定声明尺寸与工作区，
    /// 返回适配后的宽高。与 <see cref="Clamp"/> 的 first 分支同一套规则，便于断言
    /// 「低分辨率下高度适中、不超工作区」。
    /// </summary>
    public static Size FitSize(Size declared, Size workArea)
    {
        if (declared.IsEmpty || declared.Width <= 0 || declared.Height <= 0 ||
            workArea.IsEmpty || workArea.Width <= 0 || workArea.Height <= 0)
            return declared;
        // 四周留白：窗口最多占工作区 92%，低于此则保持声明尺寸（如小弹窗）。
        var fitW = System.Math.Min(declared.Width, workArea.Width * FillRatio);
        var fitH = System.Math.Min(declared.Height, workArea.Height * FillRatio);
        // 绝对下限：保证内容可用（窄 640 / 矮 480），但不超过声明尺寸自身与工作区。
        // 用 declared 封顶，避免小弹窗（如 380×240）被错误撑大。
        var floorW = System.Math.Min(640, System.Math.Min(declared.Width, workArea.Width));
        var floorH = System.Math.Min(480, System.Math.Min(declared.Height, workArea.Height));
        return new Size(
            System.Math.Min(System.Math.Max(fitW, floorW), workArea.Width),
            System.Math.Min(System.Math.Max(fitH, floorH), workArea.Height));
    }
}
