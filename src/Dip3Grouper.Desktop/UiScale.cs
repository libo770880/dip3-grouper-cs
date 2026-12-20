using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Dip3Grouper;

namespace Dip3GrouperApp.Desktop;

/// <summary>
/// 界面字号缩放（紧凑 90% / 标准 100% / 放大 110% / 特大 120%）。
///
/// <para>不做 DPI 缩放、也不全局改 FontSize：整个主窗口内容套一层 <c>LayoutTransform</c>
/// <see cref="ScaleTransform"/>，布局按缩放后的真实尺寸重新排 —— 文字、表格行高、栏宽一起等比变，
/// 不会出现「字号变了但按钮还是 32 高把字挤掉」。标题栏也一起缩放（它是同一个视觉树），
/// 所以最小化/关闭按钮与拖拽热区（WindowChrome）仍正常。</para>
///
/// <para>阈值 <see cref="InstantMax"/> 以上要用矢量放大 + 对齐像素：WPF 的
/// <c>TextFormattingMode="Display"</c> 是为 96 DPI 优化的位图对齐，缩放到非整数倍会发虚；
/// 切到 <c>Ideal</c> 并按物理像素对齐后，1.1 / 1.2 倍仍清晰。回到 ≤1.0 时切回 Display。</para>
///
/// <para>选择落 <c>data/settings.json</c> 的 <c>uiScale</c>（本机私有键，不参与数据分发）。
/// 标题栏「更多 → 界面字号」下拉与自检共用本类。</para>
/// </summary>
public static class UiScale
{
    /// <summary>可选档位（倍数, 名称）</summary>
    public static readonly (double Scale, string Label)[] Presets =
    {
        (0.9, "紧凑"),
        (1.0, "标准"),
        (1.1, "放大"),
        (1.2, "特大"),
    };

    /// <summary>默认倍数</summary>
    public const double Default = 1.0;

    /// <summary>高于此倍数时切到 Ideal 文本渲染 + 像素对齐，避免矢量放大发虚</summary>
    public const double InstantMax = 1.0;

    /// <summary>当前倍数（来自设置，已夹到 0.8~1.4）</summary>
    public static double Current => SettingsStore.UiScale;

    /// <summary>缩放倍数变化后触发（主窗标题栏 / 后台设置共用）</summary>
    public static event Action Changed;

    /// <summary>保存并广播缩放变化（后台设置页、测试用）：写盘 → 广播 → 返回夹取后的倍数</summary>
    public static double SetAndNotify(double scale)
    {
        SettingsStore.SetUiScale(scale);
        Changed?.Invoke();
        return Current;
    }

    /// <summary>当前档位的名称（不在档位表里时显示百分比）</summary>
    public static string Label => LabelOf(Current);

    /// <summary>倍数 → 档位名称</summary>
    public static string LabelOf(double scale)
    {
        foreach (var (s, l) in Presets)
            if (Math.Abs(s - scale) < 0.001) return l;
        return $"{scale * 100:0}%";
    }

    /// <summary>下一个档位（循环：紧凑 → 标准 → 放大 → 特大 → 紧凑）</summary>
    public static double Next(double scale)
    {
        var idx = 0;
        for (var i = 0; i < Presets.Length; i++)
            if (Math.Abs(Presets[i].Scale - scale) < 0.001) { idx = i; break; }
        return Presets[(idx + 1) % Presets.Length].Scale;
    }

    /// <summary>把缩放应用到主窗口：给窗口内容根套 LayoutTransform，并按档位切文本渲染模式</summary>
    public static void Apply(MainWindow win, double scale)
    {
        if (win == null) return;
        var s = SettingsStore.ClampScale(scale);
        var root = win.ScaleSurface;
        if (root == null) return;

        root.LayoutTransform = Math.Abs(s - 1.0) < 0.0001
            ? Transform.Identity
            : new ScaleTransform(s, s);

        // 矢量放大时用 Ideal（清晰字形），1.0 及以下用 Display（像素对齐，小字更锐）
        var tfm = s > InstantMax + 0.0001
            ? TextFormattingMode.Ideal
            : TextFormattingMode.Display;
        TextOptions.SetTextFormattingMode(win, tfm);
        if (root is FrameworkElement fe)
        {
            TextOptions.SetTextFormattingMode(fe, tfm);
            fe.UseLayoutRounding = true;   // 放大时按物理像素对齐，避免 1.1 / 1.2 倍下笔画落在半像素上发灰
        }
        RenderOptions.SetEdgeMode(win, EdgeMode.Unspecified);
    }

    /// <summary>应用当前设置（App 启动时与设置变化时调用；主窗未创建时无操作）</summary>
    public static void ApplyCurrent()
    {
        if (Application.Current?.MainWindow is MainWindow mw) Apply(mw, Current);
    }

    /// <summary>
    /// 给后续创建的弹窗（更新确认、关闭确认、关联详情…）套缩放：
    /// 倍数 ≤ 1 时不动（以免缩小弹窗后内容反而显得拥挤）；> 1 时给弹窗根套 LayoutTransform。
    /// </summary>
    public static void ApplyToWindow(Window win)
    {
        if (win == null || win is MainWindow) return;
        // 启动页（SplashWindow）自己按固定尺寸绘制，不受缩放影响
        if (win is Dip3GrouperApp.Desktop.SplashWindow) return;
        var s = Current;
        if (s <= 1.0 + 0.0001) return;
        if (win.Content is FrameworkElement root)
            root.LayoutTransform = new ScaleTransform(s, s);
    }
}
