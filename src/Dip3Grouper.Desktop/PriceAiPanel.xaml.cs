using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Dip3Grouper;

namespace Dip3GrouperApp.Desktop;

/// <summary>
/// 「物价解读 AI」面板：咨询对话 + 本轮引用 + 本机模型配置。
///
/// <para>回答链路固定为「本地检索 → 带编号证据 → 模型」，模型只拿到用户当轮问题与本机条文，
/// 拿不到整库，也拿不到任何病历数据。回答里的 [G]/[J]/[P] 编号可在「查看引用」逐条核对原文。</para>
///
/// <para>配置（含 API Key）全在 Core 的 <see cref="PriceAiSettingsStore"/>，本文件只负责界面；
/// 会话历史只存在内存里，关掉面板即消失，不落盘。</para>
/// </summary>
public partial class PriceAiPanel : UserControl
{
    /// <summary>✕：收起整个工具栏抽屉（由 ToolPanel 转发给 MainWindow）</summary>
    public event EventHandler CloseRequested;

    /// <summary>‹：回工具栏首页</summary>
    public event EventHandler BackRequested;

    private static readonly string[] Regions =
    {
        "山东省德州市", "山东省", "北京市", "上海市", "广东省", "江苏省",
        "浙江省", "河南省", "河北省", "四川省",
    };

    private Window _ownerWin;

    private AppState _st;
    private bool _ready;
    private bool _filling;              // 填充 ComboBox / 表单时挡住 SelectionChanged 回写
    private bool _busy;
    private PriceAiSettings _cfg;
    private readonly List<PriceAiTurn> _history = new();   // 只保存已完成的成对轮次
    private List<PriceAiEvidence> _evidences = new();
    private PriceAiAsk _lastAsk;
    private string _lastAnswer = "";
    private CancellationTokenSource _cts;
    /// <summary>多项目对比篮：解读过的德州物价项目自动入篮，满 2 条可一键对比能否同时收费。</summary>
    private readonly List<DezhouPriceItem> _basket = new();

    internal int BasketCount => _basket.Count;

    public PriceAiPanel() : this(null) { }

    public PriceAiPanel(AppState st)
    {
        InitializeComponent();
        _st = st;
        Loaded += (_, _) => Init();
    }

    /// <summary>独立窗口宿主（单条物价解读弹窗）：抽屉模式下为 null。
    /// 独立窗口自带标题栏，隐藏面板自带头部，避免出现两条标题。</summary>
    public void SetOwnerWindow(Window win)
    {
        _ownerWin = win;
        if (win != null && HeadBar != null) HeadBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>抽屉里打开时显示「‹ 工具栏」返回键</summary>
    public bool CanGoBack
    {
        get => BtnBack.Visibility == Visibility.Visible;
        set => BtnBack.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================= 初始化 =================

    private void Init()
    {
        if (_ready) return;
        _st ??= App.State;
        _cfg = PriceAiSettingsStore.Current;

        FillProviderCombo();
        FillRegionCombo();
        LoadSettingsToUi();
        RefreshHeader();
        RefreshEvidence();
        Welcome();
        _ready = true;
    }

    private void FillProviderCombo()
    {
        _filling = true;
        CbProvider.ItemsSource = PriceAiSettingsStore.Providers;
        CbProvider.SelectedItem = PriceAiSettingsStore.FindProvider(_cfg.Provider);
        _filling = false;
        SyncProviderHint();
    }

    private void FillRegionCombo()
    {
        _filling = true;
        CbRegion.Items.Clear();
        foreach (var r in Regions) CbRegion.Items.Add(r);
        CbRegion.Items.Add("自定义…");
        CbRegion.SelectedItem = Regions.Contains(_cfg.Region) ? _cfg.Region : "自定义…";
        _filling = false;
    }

    private void SyncProviderHint()
    {
        var p = CbProvider.SelectedItem as PriceAiProvider;
        TxtProviderHint.Text = p == null
            ? ""
            : p.Hint + " 预设只填常用值，最终以服务商文档为准；选完仍可手动改地址和模型名。";
    }

    private void LoadSettingsToUi()
    {
        EdtBaseUrl.Text = _cfg.BaseUrl;
        PwbKey.Password = _cfg.ApiKey;
        EdtModel.Text = _cfg.Model;
        EdtRegion.Text = _cfg.Region;
        EdtTopK.Text = _cfg.TopK.ToString();
        EdtJieduK.Text = _cfg.JieduK.ToString();
        EdtPriceK.Text = _cfg.PriceK.ToString();
        EdtTemp.Text = _cfg.Temperature.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        EdtTimeout.Text = _cfg.TimeoutSec.ToString();
        EdtMaxTokens.Text = _cfg.MaxTokens.ToString();
        CbStream.IsChecked = _cfg.Stream;
        TxtSettingsStatus.Text = "";
        SyncProviderHint();
    }

    private void RefreshHeader()
    {
        var ready = PriceAiSettingsStore.IsReady(_cfg);
        TxtSub.Text = ready
            ? $"{_cfg.Region} · 本机立项指南 {_st.Lixiang.State.Sections.Count} 类 · 解读辅导 {_st.Lixiang.State.Jiedu?.List?.Count ?? 0} 条"
            : $"{_cfg.Region} · 尚未配置模型 API";
        TxtModel.Text = ready
            ? $"{_cfg.Model} · 密钥 {PriceAiSettingsStore.MaskKey(_cfg.ApiKey)}"
            : "未配置模型 API（点 ⚙ 填写接口地址 / 密钥 / 模型名）";
        TxtHint.Text = ready
            ? "回答只依据本机检索出的政策条文，结论后可回引 [G]/[J]/[P] 编号；证据不足时模型会明确说明未检索到。Enter 发送，Shift+Enter 换行。"
            : "先在 ⚙ 设置里填好接口地址、密钥与模型名；本机资料库检索不依赖模型，配置前也能点「查看引用」核对条文。Enter 发送，Shift+Enter 换行。";
    }

    // ================= 消息区 =================

    private static void Bind(FrameworkElement obj, DependencyProperty prop, string key)
        => obj.SetResourceReference(prop, key);

    /// <summary>欢迎卡片：只讲清链路与边界，不伪造任何回答。</summary>
    private void Welcome()
    {
        MsgList.Children.Clear();
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(1),
        };
        Bind(card, Border.BackgroundProperty, "B.SoftBg");
        Bind(card, Border.BorderBrushProperty, "B.Border");

        var sp = new StackPanel();
        var title = new TextBlock
        {
            Text = "按立项指南解读物价规则", FontSize = 13, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        };
        Bind(title, TextBlock.ForegroundProperty, "B.Text");
        sp.Children.Add(title);

        var body = new TextBlock
        {
            FontSize = 11.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            Text = "① 先从本机立项指南 / 解读辅导 / 地区落地价里检索条文；\n"
                 + "② 只把这些条文连同你的问题发给「你自己配置的模型」；\n"
                 + "③ 回答里的 [G1] [J1] [P1] 是证据编号，点编号或下方「查看引用」可核对原文；\n"
                 + "④ 本地区未收录落地价时，只解读计价规则，不报具体金额。",
        };
        Bind(body, TextBlock.ForegroundProperty, "B.Muted");
        sp.Children.Add(body);
        card.Child = sp;
        MsgList.Children.Add(card);

        if (!PriceAiSettingsStore.IsReady(_cfg))
            AddStatus("当前未配置模型 API。点右上角 ⚙ 填写接口地址、密钥与模型名后即可开始咨询。");
        else
            AddStatus("已就绪。直接输入项目名称或计价疑问，例如「换药项目的基本物耗能不能另收？」");
    }

    /// <summary>当前流式回答气泡的正文容器 / caption TextBlock 与已累积文本，供打字机逐段追加。</summary>
    private StackPanel _streamBody;
    private TextBlock _streamCaption;
    private readonly StringBuilder _streamBuffer = new();

    private void AddBubble(string role, string content, string caption) => AddBubble(role, content, caption, out _, out _);

    private void AddBubble(string role, string content, string caption, out TextBlock textOut)
        => AddBubble(role, content, caption, out textOut, out _);

    private void AddBubble(string role, string content, string caption, out TextBlock textOut, out TextBlock captionOut)
    {
        var user = role == "user";
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 9),
            Margin = new Thickness(user ? 76 : 0, 0, user ? 0 : 76, 10),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 650,
            BorderThickness = new Thickness(user ? 0 : 1),
        };
        Bind(border, Border.BackgroundProperty, user ? "B.Accent" : "B.Card");
        if (!user) Bind(border, Border.BorderBrushProperty, "B.Border");

        var sp = new StackPanel();
        TextBlock cap = null;
        if (!string.IsNullOrEmpty(caption))
        {
            cap = new TextBlock
            {
                Text = caption, FontSize = 10.5, Margin = new Thickness(0, 0, 0, 5),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 600,
            };
            Bind(cap, TextBlock.ForegroundProperty, "B.Faint");
            sp.Children.Add(cap);
        }
        var tb = new TextBlock
        {
            Text = content, FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            // StackPanel 在测量阶段给子元素无限宽度，Border 的 MaxWidth 截不到 TextBlock 内部，
            // 不显式限宽就会出现「长问题挤成一行、末尾被裁」。650 - 左右 padding ≈ 600。
            MaxWidth = 600,
        };
        Bind(tb, TextBlock.ForegroundProperty, user ? "B.White" : "B.Text");
        sp.Children.Add(tb);
        border.Child = sp;
        MsgList.Children.Add(border);
        textOut = tb;
        captionOut = cap;
        MsgScroll.ScrollToEnd();
    }

    /// <summary>
    /// 助手回答气泡：正文用 StackPanel 逐块渲染「结论 / 要点 / 正文」，
    /// 与提问气泡的纯文本样式分开，避免长回答糊成一片。
    /// </summary>
    private void AddAnswerBubble(string content, string caption, out StackPanel body, out TextBlock captionOut)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 9),
            Margin = new Thickness(0, 0, 76, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 650,
            BorderThickness = new Thickness(1),
        };
        Bind(border, Border.BackgroundProperty, "B.Card");
        Bind(border, Border.BorderBrushProperty, "B.Border");

        var sp = new StackPanel();
        TextBlock cap = null;
        if (!string.IsNullOrEmpty(caption))
        {
            cap = new TextBlock
            {
                Text = caption, FontSize = 10.5, Margin = new Thickness(0, 0, 0, 5),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 600,
            };
            Bind(cap, TextBlock.ForegroundProperty, "B.Faint");
            sp.Children.Add(cap);
        }
        body = new StackPanel { MaxWidth = 600 };
        sp.Children.Add(body);
        border.Child = sp;
        MsgList.Children.Add(border);
        captionOut = cap;
        RenderAnswer(body, content);
        MsgScroll.ScrollToEnd();
    }

    /// <summary>把清洗后的回答渲染成可扫读的块；[G]/[J]/[P] 编号做成可点击引用。</summary>
    private void RenderAnswer(StackPanel host, string raw)
    {
        if (host == null) return;
        host.Children.Clear();
        var text = PriceAiAnswer.Clean(raw);
        if (text.Length == 0) return;

        var i = 0;
        foreach (var block in PriceAiAnswer.ParseBlocks(text))
        {
            i++;
            var isHeading = block.Kind == "heading";
            var isBullet = block.Kind == "bullet";
            var row = new Grid { Margin = new Thickness(0, isHeading && i > 1 ? 7 : 0, 0, 2) };
            if (isBullet) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (isBullet)
            {
                var dot = new TextBlock { Text = "•", FontSize = 12.5, FontWeight = FontWeights.Bold,
                                          HorizontalAlignment = HorizontalAlignment.Center };
                Bind(dot, TextBlock.ForegroundProperty, "B.Accent");
                Grid.SetColumn(dot, 0);
                row.Children.Add(dot);
            }

            var label = new TextBlock
            {
                Text = isHeading ? block.Text : "",
                FontSize = isHeading ? 12.5 : 12.5,
                FontWeight = isHeading ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
            };
            Bind(label, TextBlock.ForegroundProperty, isHeading ? "B.Accent" : "B.Text");
            Grid.SetColumn(label, isBullet ? 1 : 0);
            if (isHeading) Grid.SetColumnSpan(label, 2);
            row.Children.Add(label);

            if (!isHeading)
            {
                var body = new TextBlock
                {
                    FontSize = 12.5, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(isBullet ? 0 : 10, 0, 0, 0),
                };
                Bind(body, TextBlock.ForegroundProperty, "B.Text");
                AddRichInlines(body, block.Text);
                Grid.SetColumn(body, isBullet ? 2 : 1);
                row.Children.Add(body);
            }
            host.Children.Add(row);
        }
    }

    /// <summary>引用编号单独着色并可点击，点了直接展开「查看引用」并选中对应条文。</summary>
    private void AddRichInlines(TextBlock tb, string text)
    {
        foreach (var part in Regex.Split(text, @"(\[[GJP]\d+\])"))
        {
            if (part.Length == 0) continue;
            if (Regex.IsMatch(part, @"^\[[GJP]\d+\]$"))
            {
                var link = new Hyperlink();
                link.SetResourceReference(Hyperlink.ForegroundProperty, "B.Accent");
                link.TextDecorations = null;
                link.Inlines.Add(new Run(part));
                link.Click += (_, _) => FocusEvidenceTag(part.Trim('[', ']'));
                tb.Inlines.Add(link);
            }
            else
            {
                tb.Inlines.Add(new Run(part));
            }
        }
    }

    /// <summary>点回答里的 [G1]/[P1]：打开引用区并定位到该条证据。</summary>
    private void FocusEvidenceTag(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return;
        for (var i = 0; i < _evidences.Count; i++)
        {
            if (!string.Equals(_evidences[i].Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
            ShowEvidence(true);
            EvidenceList.SelectedIndex = i;
            EvidenceList.ScrollIntoView(EvidenceList.SelectedItem);
            return;
        }
        AddStatus($"本轮引用里没有 {tag}，可能是上一轮回答留下的编号。");
    }

    /// <summary>移除消息区最后一个气泡（流式回退时撤掉空气泡用）。</summary>
    private void RemoveLastBubble()
    {
        if (MsgList.Children.Count > 0) MsgList.Children.RemoveAt(MsgList.Children.Count - 1);
        _streamBody = null;
        _streamCaption = null;
    }

    /// <summary>改写最后一个助手气泡的 caption（生成完成后补上耗时/依据）。</summary>
    private void UpdateLastCaption(string caption)
    {
        if (_streamCaption != null) _streamCaption.Text = caption;
    }

    private void AddStatus(string text, bool error = false)
    {
        var tb = new TextBlock
        {
            Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 10), LineHeight = 17,
        };
        Bind(tb, TextBlock.ForegroundProperty, error ? "B.Danger" : "B.Faint");
        MsgList.Children.Add(tb);
        MsgScroll.ScrollToEnd();
    }

    // ================= 发送 / 取消 =================

    private void OnQuestionKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            _ = SendAsync();
        }
    }

    private void OnSend(object sender, RoutedEventArgs e) => _ = SendAsync();

    private void OnQuick(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string q)
        {
            EdtQuestion.Text = q;
            EdtQuestion.Focus();
            EdtQuestion.CaretIndex = EdtQuestion.Text.Length;
        }
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        try { _cts?.Cancel(); } catch { /* 已结束 */ }
    }

    private void SetBusy(bool busy, string hint = null)
    {
        _busy = busy;
        BtnSend.IsEnabled = !busy;
        BtnStop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        EdtQuestion.IsEnabled = !busy;
        if (hint != null) TxtHint.Text = hint;
        if (!busy) TxtHint.Text = PriceAiSettingsStore.IsReady(_cfg)
            ? "回答只依据本机检索出的政策条文，结论后可回引 [G]/[J]/[P] 编号。Enter 发送，Shift+Enter 换行。"
            : "先在 ⚙ 设置里填好接口地址、密钥与模型名。Enter 发送，Shift+Enter 换行。";
    }

    private async Task SendAsync()
    {
        if (!_ready) Init();
        if (_busy) return;
        var q = EdtQuestion.Text.Trim();
        if (q.Length == 0) return;

        var askBuild = (Func<PriceAiAsk>)(() => PriceAiKnowledge.Build(_st, q, _cfg, _history));
        await RunAskAsync(q, askBuild, null);
    }

    /// <summary>
    /// 单条物价的 AI 解读：把该条记录装入 [P1] 证据（并检索 [G]/[J]/[P] 佐证），立即发起解读。
    /// 模型未配置时会先打开设置页并保留这条待解读请求，保存配置后自动续跑。
    /// </summary>
    public void ExplainPrice(DezhouPriceItem item)
    {
        if (item == null) return;
        if (!_ready) Init();
        AddToBasket(item);
        var title = $"{item.Code} {item.Name}";
        if (_ownerWin is PriceAiWindow pw)
            pw.SetProjectTitle(item.Code, item.Name);
        _pending = () =>
        {
            _pending = null;
            _ = RunAskAsync($"解读物价项目：{title}",
                () => PriceAiKnowledge.BuildForPrice(_st, item, _cfg), summary: null);
        };
        if (!PriceAiSettingsStore.IsReady(_cfg))
        {
            ShowSettings(true);
            TxtSettingsStatus.Text = "先在 ⚙ 里填好接口地址 / 密钥 / 模型名并保存，保存后会自动解读这条项目。";
            return;
        }
        _pending();
    }

    // ================= 多项目对比 + 合规整改说明 =================

    private void AddToBasket(DezhouPriceItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Name)) return;
        var key = string.IsNullOrWhiteSpace(item.Code) ? item.Name.Trim() : item.Code.Trim();
        if (_basket.Any(x => (string.IsNullOrWhiteSpace(x.Code) ? x.Name.Trim() : x.Code.Trim()) == key)) return;
        if (_basket.Count >= PriceAiCompare.MaxBasket) _basket.RemoveAt(0);
        _basket.Add(item);
        SyncBasketBar();
    }

    private void SyncBasketBar()
    {
        if (BasketBar == null) return;
        BasketBar.Visibility = _basket.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtBasket.Text = $"对比篮 {_basket.Count}/{PriceAiCompare.MaxBasket}："
                       + string.Join("、", _basket.Select(x => x.Name));
        BtnCompare.IsEnabled = _basket.Count >= 2;
        BtnCompare.ToolTip = _basket.Count >= 2
            ? "一次对比篮中项目能否同时收费、计价口径与冲突点"
            : "再解读一条不同项目（满 2 条）即可一键对比";
    }

    private void OnClearBasket(object sender, RoutedEventArgs e)
    {
        _basket.Clear();
        SyncBasketBar();
    }

    private void OnCompare(object sender, RoutedEventArgs e)
    {
        if (_busy || _basket.Count < 2) return;
        var items = _basket.ToList();
        var q = "对比解读：" + string.Join("、", items.Select(x => x.Name));
        RunPending(() => _ = RunAskAsync(q, () => PriceAiCompare.BuildForCompare(_st, items, _cfg), null),
            "对比解读前请先在 ⚙ 里填好接口地址 / 密钥 / 模型名，保存后会自动发起对比。");
    }

    /// <summary>收费合规自查一键生成整改说明（问题行作为 [C#] 证据，不上传医院业务数据）。</summary>
    public void ExplainCompliance(ComplianceReport rep)
    {
        if (rep == null) return;
        if (!_ready) Init();
        if (_ownerWin is PriceAiWindow pw) pw.SetTitle("收费合规 · AI 整改说明", $"{rep.LevelName} · 共 {rep.Total} 条明细");
        RunPending(() => _ = RunAskAsync($"根据收费合规自查结果写整改说明（{rep.LevelName} · {rep.Total} 条）",
                () => PriceAiCompare.BuildForCompliance(rep, _cfg), null),
            "生成整改说明前请先在 ⚙ 里填好接口地址 / 密钥 / 模型名，保存后会自动续跑。");
    }

    private void RunPending(Action action, string settingHint)
    {
        _pending = () =>
        {
            _pending = null;
            action();
        };
        if (!PriceAiSettingsStore.IsReady(_cfg))
        {
            ShowSettings(true);
            TxtSettingsStatus.Text = settingHint;
            return;
        }
        _pending();
    }

    /// <summary>诊断入口：只把项目加入对比篮、不发起网络请求（供自检）。</summary>
    internal void DiagAddToBasket(DezhouPriceItem item) => AddToBasket(item);

    /// <summary>诊断入口：读当前对比篮条数与首个提问（供自检）。</summary>
    internal (int Count, string Question) DiagBasket()
        => (_basket.Count, _basket.Count >= 2
            ? PriceAiCompare.BuildForCompare(_st ?? App.State, _basket, _cfg ?? PriceAiSettingsStore.Current).Question
            : "");

    /// <summary>待续跑的请求（设置保存成功后触发）</summary>
    private Action _pending;

    private async Task RunAskAsync(string q, Func<PriceAiAsk> build, string summary)
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        AddBubble("user", q, null);
        SetBusy(true, "正在检索本机立项指南与地区落地价…");

        try
        {
            var ask = await Task.Run(build, ct);
            _lastAsk = ask;
            _evidences = ask.Evidences;
            RefreshEvidence();
            AddStatus(ask.Status);

            SetBusy(true, $"已取到 {ask.Evidences.Count} 条证据，正在等待 {_cfg.Model} 回答…");
            var messages = PriceAiKnowledge.Messages(ask, _history, _cfg.HistoryTurns);

            PriceAiReply reply;
            if (_cfg.Stream)
            {
                // 打字机：先放一个空助手气泡，边生成边把「正式回答」增量渲染成结构化块。
                SetBusy(true, $"已取到 {ask.Evidences.Count} 条证据 · {_cfg.Model} 正在生成（可随时点「停止」）…");
                _streamBuffer.Clear();
                AddAnswerBubble("", "正在生成…", out _streamBody, out _streamCaption);
                var thinkingHintShown = false;
                reply = await PriceAiClient.ChatStreamAsync(_cfg, messages, delta =>
                {
                    _streamBuffer.Append(delta);
                    var snapshot = _streamBuffer.ToString();
                    // 回调来自后台任务，必须切回 UI 线程更新控件。
                    Dispatcher.Invoke(() =>
                    {
                        RenderAnswer(_streamBody, snapshot);
                        MsgScroll.ScrollToEnd();
                    });
                }, ct, _ =>
                {
                    // 思考内容只在 caption 上给个提示，绝不写进正文气泡。
                    if (thinkingHintShown) return;
                    thinkingHintShown = true;
                    Dispatcher.Invoke(() => UpdateLastCaption("正在梳理本机证据（思考内容不展示）…"));
                });

                if (reply.ThinkingOnly)
                {
                    RemoveLastBubble();
                    AddStatus(reply.Message, error: true);
                    return;
                }
                if (!reply.Ok && _streamBuffer.Length == 0)
                {
                    // 一点正文都没出：可能模型/服务端不支持流式，回退一次性返回。先撤掉空气泡与提示。
                    RemoveLastBubble();
                    AddStatus("流式未返回内容，尝试一次性返回…");
                    SetBusy(true, $"{_cfg.Model} 正在生成（一次性返回）…");
                    reply = await PriceAiClient.ChatAsync(_cfg, messages, ct);
                }
            }
            else
            {
                reply = await PriceAiClient.ChatAsync(_cfg, messages, ct);
            }

            if (!reply.Ok)
            {
                AddStatus("模型调用失败：" + reply.Message, error: true);
                return;
            }

            _lastAnswer = PriceAiAnswer.Clean(reply.Content);
            var caption = $"依据 {ask.Evidences.Count} 条本机条文 · {_cfg.Model} · {reply.ElapsedMs} ms"
                      + (string.IsNullOrEmpty(summary) ? "" : " · " + summary);
            if (_cfg.Stream && _streamBody != null)
            {
                // 流式气泡已在屏幕上：补齐正文（防漏最后一字）、改 caption，不再重复加气泡。
                Dispatcher.Invoke(() =>
                {
                    RenderAnswer(_streamBody, reply.Content);
                    UpdateLastCaption(caption);
                    MsgScroll.ScrollToEnd();
                });
            }
            else
            {
                AddAnswerBubble(reply.Content, caption, out _, out _);
            }
            AddStatus($"输入 {reply.PromptTokens} / 输出 {reply.CompletionTokens} tokens。结论请以「查看引用」里的原文为准。");

            _history.Add(new PriceAiTurn { Role = "user", Content = q });
            _history.Add(new PriceAiTurn { Role = "assistant", Content = _lastAnswer });
            var keep = Math.Max(0, _cfg.HistoryTurns) * 2;
            if (_history.Count > keep) _history.RemoveRange(0, _history.Count - keep);
        }
        catch (OperationCanceledException)
        {
            // 流式可能已经吐出部分正文：保留它，只把 caption 标成「已停止」，方便用户接着用。
            if (_streamBody != null && _streamBuffer.Length > 0)
            {
                _lastAnswer = PriceAiAnswer.Clean(_streamBuffer.ToString());
                Dispatcher.Invoke(() =>
                {
                    RenderAnswer(_streamBody, _lastAnswer);
                    UpdateLastCaption($"已停止 · 已生成 {_streamBuffer.Length} 字（内容可能不完整）");
                    MsgScroll.ScrollToEnd();
                });
                AddStatus("已停止生成，上方为已返回的部分内容。");
            }
            else
            {
                AddStatus("已取消本次解读。");
            }
        }
        catch (Exception ex)
        {
            AddStatus("解读过程出错：" + ex.Message, error: true);
        }
        finally
        {
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ================= 引用 =================

    private void RefreshEvidence()
    {
        TxtEvidence.Text = _evidences.Count == 0
            ? (_lastAsk == null ? "本轮引用：尚未检索 · 点「查看引用」展开证据区"
                                : _lastAsk.Status)
            : $"{_lastAsk?.Status ?? "本轮引用"} · 共 {_evidences.Count} 条，可逐条核对原文";
        EvidenceList.ItemsSource = _evidences.Select(e => e.OneLine).ToList();
        if (_evidences.Count > 0) EvidenceList.SelectedIndex = 0;
        else EdtEvidenceDetail.Text = "";
    }

    private void ShowEvidence(bool show)
    {
        EvidencePane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BtnEvidence.Content = show ? "收起引用" : "查看引用";
    }

    private void OnEvidenceToggle(object sender, RoutedEventArgs e)
        => ShowEvidence(EvidencePane.Visibility != Visibility.Visible);

    private void OnEvidenceSel(object sender, SelectionChangedEventArgs e)
    {
        var i = EvidenceList.SelectedIndex;
        EdtEvidenceDetail.Text = i >= 0 && i < _evidences.Count
            ? $"[{_evidences[i].Tag}] {_evidences[i].Source} · {_evidences[i].Title}\n\n{_evidences[i].Text}"
            : "";
    }

    private void OnCopyLast(object sender, RoutedEventArgs e)
    {
        if (_lastAnswer.Length == 0) { AddStatus("还没有可复制的回答。"); return; }
        try { Clipboard.SetText(_lastAnswer); AddStatus("最近一条回答已复制到剪贴板。"); }
        catch (Exception ex) { AddStatus("复制失败：" + ex.Message, error: true); }
    }

    // ================= 设置 =================

    private void ShowSettings(bool show)
    {
        SettingsView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) { LoadSettingsToUi(); FillProviderCombo(); }
    }

    private void OnSettingsToggle(object sender, RoutedEventArgs e) => ShowSettings(true);

    private void OnSettingsClose(object sender, RoutedEventArgs e) => ShowSettings(false);

    private void OnProviderPick(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || !_ready) return;
        if (CbProvider.SelectedItem is not PriceAiProvider p) return;
        SyncProviderHint();

        // 只替换「还是预设值 / 还空着」的字段，不覆盖用户手改过的内容
        var prev = PriceAiSettingsStore.FindProvider(_cfg.Provider);
        if (string.IsNullOrWhiteSpace(EdtBaseUrl.Text) || EdtBaseUrl.Text.Trim() == prev.BaseUrl)
            EdtBaseUrl.Text = p.BaseUrl;
        if (string.IsNullOrWhiteSpace(EdtModel.Text) || EdtModel.Text.Trim() == prev.Model)
            EdtModel.Text = p.Model;
    }

    private void OnRegionPick(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || !_ready) return;
        var v = CbRegion.SelectedItem as string ?? "";
        if (v == "自定义…") { ShowSettings(true); EdtRegion.Focus(); return; }
        var next = _cfg.Clone();
        next.Region = v;
        PriceAiSettingsStore.Save(next);
        _cfg = PriceAiSettingsStore.Current;
        RefreshHeader();
        AddStatus($"解读地区已切换为 {v}。{(PriceAiKnowledge.LocalPriceAvailable(v) ? "本地区落地价已纳入检索。" : "本地区落地价未收录，本轮只解读计价规则、不报金额。")}");
    }

    private static int IntOf(TextBox tb, int fallback)
        => int.TryParse(tb.Text.Trim(), out var v) ? v : fallback;

    private PriceAiSettings ReadSettingsFromUi()
    {
        var next = _cfg.Clone();
        next.Provider = (CbProvider.SelectedItem as PriceAiProvider)?.Id ?? "custom";
        next.BaseUrl = EdtBaseUrl.Text.Trim();
        next.ApiKey = PwbKey.Password.Trim();
        next.Model = EdtModel.Text.Trim();
        next.Region = EdtRegion.Text.Trim();
        next.TopK = IntOf(EdtTopK, next.TopK);
        next.JieduK = IntOf(EdtJieduK, next.JieduK);
        next.PriceK = IntOf(EdtPriceK, next.PriceK);
        next.MaxTokens = IntOf(EdtMaxTokens, next.MaxTokens);
        next.TimeoutSec = IntOf(EdtTimeout, next.TimeoutSec);
        next.Stream = CbStream.IsChecked ?? true;
        if (double.TryParse(EdtTemp.Text.Trim(), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var t)) next.Temperature = t;
        return next;
    }

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        var next = ReadSettingsFromUi();
        var check = PriceAiSettingsStore.Validate(next);
        if (!check.Ok) { TxtSettingsStatus.Text = check.Message; return; }

        PriceAiSettingsStore.Save(next);
        _cfg = PriceAiSettingsStore.Current;
        FillRegionCombo();
        RefreshHeader();
        LoadSettingsToUi();
        TxtSettingsStatus.Text = $"已保存到本机 · {_cfg.Region} · {_cfg.Model} · 密钥 {PriceAiSettingsStore.MaskKey(_cfg.ApiKey)}";
        AddStatus($"配置已更新：{_cfg.Region} / {_cfg.Model}。{(PriceAiKnowledge.LocalPriceAvailable(_cfg.Region) ? "本地区落地价参与检索。" : "本地区落地价未收录，只解读计价规则。")}");
        var pending = _pending;
        if (pending != null) ShowSettings(false);
        pending?.Invoke();
    }

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        if (!_ready) Init();
        if (!PriceAiSettingsStore.IsReady(_cfg))
        {
            ShowSettings(true);
            TxtSettingsStatus.Text = "请先填写接口地址与模型名称。";
            return;
        }
        TxtHint.Text = "正在测试连接…";
        var r = await PriceAiClient.TestAsync(_cfg);
        TxtHint.Text = r.Message;
        if (!r.Ok) AddStatus("连接测试失败：" + r.Message, error: true);
        else AddStatus("连接测试通过：" + r.Message);
    }

    private async void OnTestSettings(object sender, RoutedEventArgs e)
    {
        var next = ReadSettingsFromUi();
        var check = PriceAiSettingsStore.Validate(next);
        if (!check.Ok) { TxtSettingsStatus.Text = check.Message; return; }
        TxtSettingsStatus.Text = "正在用当前填写的值测试连接…";
        var r = await PriceAiClient.TestAsync(next);
        TxtSettingsStatus.Text = r.Message;
    }

    private void OnNewChat(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        _evidences = new List<PriceAiEvidence>();
        _lastAsk = null;
        _lastAnswer = "";
        _streamBuffer.Clear();
        _streamBody = null;
        _streamCaption = null;
        RefreshEvidence();
        ShowEvidence(false);
        Welcome();
    }

    // ================= 事件 / 键盘 / 截图 =================

    private void OnBack(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    public void FocusSearch()
    {
        if (!_ready) Init();
        if (SettingsView.Visibility == Visibility.Visible) EdtBaseUrl.Focus();
        else EdtQuestion.Focus();
    }

    /// <summary>Esc 先关设置面板，再交回 ToolPanel 收起抽屉；Ctrl+F 定位输入框</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SettingsView.Visibility == Visibility.Visible)
        {
            ShowSettings(false);
            return true;
        }
        if (e.Key == Key.F && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            FocusSearch();
            return true;
        }
        return false;
    }

    /// <summary>
    /// 离屏截图入口：<c>priceai</c> 欢迎态、<c>priceai:set</c> 设置面板、
    /// <c>priceai:ask:关键词</c> 跑一次**真实的本地检索**（不调用模型），把证据与气泡一起渲染出来。
    /// </summary>
    internal void Diag(string tab, string query)
    {
        Init();
        if (tab == "set") { ShowSettings(true); return; }
        if (string.IsNullOrWhiteSpace(query)) return;

        var ask = PriceAiKnowledge.Build(_st, query, _cfg);
        _lastAsk = ask;
        _evidences = ask.Evidences;
        RefreshEvidence();
        ShowEvidence(true);
        AddBubble("user", query, null);
        AddBubble("assistant",
            $"【诊断模式】本轮从本机资料库检索到 {ask.Evidences.Count} 条证据（指南 {ask.GuideCount} / 解读 {ask.JieduCount} / 落地价 {ask.PriceCount}），"
            + "未向模型发起网络请求。可在下方「查看引用」逐条核对条文原文。",
            ask.Status);
        EdtQuestion.Text = "";
    }

    /// <summary>
    /// 诊断用：单条物价解读的离屏渲染（不调模型）。把 [P1] 自身证据与 [G]/[J] 佐证装配出来，
    /// 气泡里显示「已命中的证据 + 引用编号」，供截图核对弹窗版式。
    /// </summary>
    internal void DiagExplainPrice(DezhouPriceItem item)
    {
        Init();
        MsgList.Children.Clear();
        var ask = PriceAiKnowledge.BuildForPrice(_st, item, _cfg);
        _lastAsk = ask;
        _evidences = ask.Evidences;
        RefreshEvidence();
        ShowEvidence(false);
        AddBubble("user", $"解读物价项目：{item.Code} {item.Name}", null);
        // 诊断文本故意保留模型常见的 **加粗标题** 写法，用来核对清洗与标题识别效果。
        var lines = new List<string>
        {
            $"**总览**：诊断模式已为该条物价装配 {ask.Evidences.Count} 条证据（[P1] 自身 + 指南 {ask.GuideCount} / 解读 {ask.JieduCount} / 落地价 {ask.PriceCount}），未向模型发起网络请求。",
            "**① 命中的本机证据**",
        };
        foreach (var e in ask.Evidences.Take(8))
            lines.Add($"- [{e.Tag}] {e.Source} · {e.Title}");
        lines.Add("**② 需要注意**");
        lines.Add("点「查看引用」可逐条核对条文原文；配置模型后这里显示逐项解读，引用编号可直接点击定位。");
        AddAnswerBubble(string.Join("\n", lines), ask.Status, out _, out _);
        EdtQuestion.Text = "";
    }
}
