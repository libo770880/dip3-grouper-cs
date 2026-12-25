using System.Windows;
using System.Windows.Input;
using Dip3Grouper;

namespace Dip3GrouperApp.Desktop;

/// <summary>
/// 「单条物价 AI 解读」弹窗：独立窗口内复用 <see cref="PriceAiPanel"/>（检索 / 流式 / 引用 / 设置），
/// 打开时自动带上该条物价项目（[P1] 自身 + 相关 [G]/[J] 佐证）并立即发起解读。
/// 不依赖主窗工具栏抽屉，因此在主流转视图中随时可用。
/// </summary>
public partial class PriceAiWindow : Window
{
    private readonly PriceAiPanel _panel;

    public PriceAiWindow()
        : this(null) { }

    public PriceAiWindow(AppState st)
    {
        InitializeComponent();
        _panel = new PriceAiPanel(st);
        _panel.SetOwnerWindow(this);
        _panel.CloseRequested += (_, _) => Close();
        PanelHost.Children.Add(_panel);
        PreviewKeyDown += OnKey;
    }

    /// <summary>打开某条物价的 AI 解读（模型未配置时会先弹出设置引导）。</summary>
    public static void Open(Window owner, DezhouPriceItem item)
    {
        if (item == null) return;
        var w = new PriceAiWindow(App.State);
        if (owner is { IsLoaded: true }) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.Show();
        w._panel.ExplainPrice(item);
    }

    /// <summary>打开收费合规自查的 AI 整改说明（问题行作为 [C#] 证据）。</summary>
    public static void OpenCompliance(Window owner, ComplianceReport rep)
    {
        if (rep == null) return;
        var w = new PriceAiWindow(App.State);
        if (owner is { IsLoaded: true }) w.Owner = owner;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.Show();
        w._panel.ExplainCompliance(rep);
    }

    /// <summary>由面板回调：改写独立窗口标题区（用于合规整改说明）。</summary>
    public void SetTitle(string title, string sub)
    {
        TxtTitle.Text = title;
        TxtSub.Text = sub ?? "";
    }

    /// <summary>诊断用：只入对比篮、不发起模型请求。</summary>
    internal void DiagAddToBasket(DezhouPriceItem item) => _panel.DiagAddToBasket(item);
    internal (int Count, string Question) DiagBasket() => _panel.DiagBasket();

    /// <summary>诊断用：按某条物价渲染 [P1] 证据与提示，不发起模型请求。</summary>
    internal void ShowProjectForTest(DezhouPriceItem item)
    {
        SetProjectTitle(item.Code, item.Name);
        _panel.DiagExplainPrice(item);
    }

    /// <summary>由面板在发起解读时回调：把当前物价项目写进窗口标题区。</summary>
    public void SetProjectTitle(string code, string name)
    {
        TxtTitle.Text = "物价 AI 解读 · " + (code ?? "");
        TxtSub.Text = name ?? "";
    }

    private void OnHeadDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
