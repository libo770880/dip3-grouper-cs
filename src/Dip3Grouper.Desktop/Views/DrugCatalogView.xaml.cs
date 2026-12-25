using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dip3Grouper;

namespace Dip3GrouperApp.Desktop.Views;

/// <summary>医保药品目录表格的一行（品种 / 饮片 / 商保创新药 / 过渡期药共用）。</summary>
public class DrugRowVm
{
    public string Kind { get; set; } = "variety";
    /// <summary>徽章文字：甲类 / 乙类 / 饮片 / □ 单味不付 / 商保不付 / 过渡期</summary>
    public string PayClassText { get; set; } = "";
    public string Seq { get; set; } = "";
    public string Name { get; set; } = "";
    public string Dosage { get; set; } = "—";
    public string StdText { get; set; } = "—";
    public string Staff { get; set; } = "—";
    public string Resident { get; set; } = "—";
    public string DualText { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>选中后展开的详情卡正文（多行）</summary>
    public string Detail { get; set; } = "";
}

/// <summary>
/// 「医保药品目录」页：德医保发〔2026〕33号（2027-01-01 执行）。
/// <para>五个页签：目录品种（3331 个）/ 中药饮片（885 个）/ 商保创新药（28 个）/
/// 过渡期药品（4 个）/ 政策要点（33 号通知要点与凡例口径）。数据来自
/// data/drug-catalog.json 与 data/drug-policy.json，含德州本地职工 / 居民先自付比例。</para>
/// </summary>
public partial class DrugCatalogView : UserControl
{
    private const int PageSize = 50;

    private bool _loaded;
    /// <summary>数据是否已首载（主窗口决定是否显示载入进度条）。</summary>
    internal bool DataReady => _loaded;
    private bool _building;
    private string _tab = "var";
    private string _kw = "";
    private string _sec = "";
    private string _cls = "";
    private int _page = 1;
    private int _total;
    private int _pages = 1;

    /// <summary>当前页签 / 命中条数（自检与诊断用）</summary>
    internal string CurrentTab => _tab;
    internal int TotalRows => _total;

    private readonly Debounce _debounce;

    public DrugCatalogView()
    {
        InitializeComponent();
        _debounce = new Debounce(280, () => Load(1));
    }

    // ==================================================================
    // 数据加载
    // ==================================================================

    public void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        BuildFilters(_tab);
        ApplyColumns(_tab);
        ShowPolicy();
        UpdateStat();
        Load(1);
    }

    public void Prewarm(double w, double h)
    {
        EnsureLoaded();
        if (w <= 0) w = 1200;
        if (h <= 0) h = 700;
        Measure(new Size(w, h));
        Arrange(new Rect(0, 0, w, h));
        UpdateLayout();
    }

    /// <summary>筛选下拉按栏目个性化：品种看「栏目类别 + 支付类别」，饮片看「饮片口径」，
    /// 商保创新药 / 过渡期药品没有可筛维度，两个下拉直接收起。</summary>
    private void BuildFilters(string tab)
    {
        var s = App.State.Drug?.Stat();
        _building = true;
        _sec = "";
        _cls = "";
        SecSel.Items.Clear();
        ClsSel.Items.Clear();

        if (tab == "var")
        {
            SecSel.Items.Add(Item($"全部类别（{s?.Total ?? 0}）", ""));
            SecSel.Items.Add(Item($"西药（{s?.West ?? 0}）", "west"));
            SecSel.Items.Add(Item($"中成药（{s?.Tcm ?? 0}）", "tcm"));
            SecSel.Items.Add(Item($"谈判药品（{s?.Negotiated ?? 0}）", "negotiated"));
            SecSel.Items.Add(Item($"竞价药品（{s?.Bidding ?? 0}）", "bidding"));
            SecSel.Items.Add(Item($"中药饮片（{s?.Decoctions ?? 0}）▸ 切栏目", "goto:dec"));
            SecSel.Items.Add(Item($"商保创新药（{s?.Commercial ?? 0}）▸ 切栏目", "goto:com"));
            SecSel.Items.Add(Item($"过渡期药品（{s?.Transition ?? 0}）▸ 切栏目", "goto:tr"));
            SecSel.SelectedIndex = 0;
            SecSel.Width = 196;
            SecSel.ToolTip = "按药品目录栏目筛选（西药 / 中成药 / 谈判药品 / 竞价药品）；最后三项点击后切到对应栏目";

            ClsSel.Items.Add(Item("全部支付类别", ""));
            ClsSel.Items.Add(Item($"甲类（{s?.Jia ?? 0}）", "jia"));
            ClsSel.Items.Add(Item($"乙类（{s?.Yi ?? 0}）", "yi"));
            ClsSel.Items.Add(Item($"双通道（{s?.DualChannel ?? 0}）", "dual"));
            ClsSel.Items.Add(Item($"限定支付范围（{s?.Restricted ?? 0}）", "restricted"));
            ClsSel.SelectedIndex = 0;
            ClsSel.ToolTip = "按医保支付口径筛选：甲类 / 乙类 / 双通道 / 限定支付范围";

            SecSel.Visibility = Visibility.Visible;
            ClsSel.Visibility = Visibility.Visible;
        }
        else if (tab == "dec")
        {
            var list = App.State.Drug?.Decoctions ?? new List<DrugDecoction>();
            var bare = list.Count(d => d.SingleNoPay);
            SecSel.Items.Add(Item($"全部饮片（{list.Count}）", ""));
            SecSel.Items.Add(Item($"基金予以支付（{list.Count - bare}）", "plain"));
            SecSel.Items.Add(Item($"□ 单味不付（{bare}）", "mark"));
            SecSel.SelectedIndex = 0;
            SecSel.Width = 162;
            SecSel.ToolTip = "按饮片口径筛选：□ = 单独使用统筹基金不予支付，且全部由这类饮片组成的处方也不予支付";
            SecSel.Visibility = Visibility.Visible;
            ClsSel.Visibility = Visibility.Collapsed;
        }
        else
        {
            SecSel.Visibility = Visibility.Collapsed;
            ClsSel.Visibility = Visibility.Collapsed;
        }
        _building = false;
    }

    private static ComboBoxItem Item(string text, string tag) => new() { Content = text, Tag = tag };

    /// <summary>列也按栏目取舍：饮片/商保没有剂型与自付比例，只留 类别/序号/名称/备注；
    /// 过渡期药品保留支付标准与先自付、去掉剂型与双通道。</summary>
    private void ApplyColumns(string tab)
    {
        var isVar = tab == "var";
        ColDosage.Visibility = isVar ? Visibility.Visible : Visibility.Collapsed;
        var pay = isVar || tab == "tr";
        ColStd.Visibility = pay ? Visibility.Visible : Visibility.Collapsed;
        ColStaff.Visibility = pay ? Visibility.Visible : Visibility.Collapsed;
        ColRes.Visibility = pay ? Visibility.Visible : Visibility.Collapsed;
        ColDual.Visibility = isVar ? Visibility.Visible : Visibility.Collapsed;
        ColName.Header = tab == "com" ? "药品名称（商品名）" : "药品名称";
        ColNote.Header = tab switch
        {
            "dec" => "备注",
            "com" => "适应症 / 备注",
            "tr" => "限定支付范围",
            _ => "限定支付范围 / 备注",
        };
    }

    private void UpdateStat()
    {
        var drug = App.State.Drug;
        var s = drug?.Stat();
        if (s == null || s.Total == 0)
        {
            StatText.Text = "未载入 data/drug-catalog.json（医保药品目录）";
            return;
        }
        StatText.Text = $"药品目录 {s.Total:N0} 个品种（西药 {s.West:N0} · 中成药 {s.Tcm:N0} · 谈判 {s.Negotiated:N0} · 竞价 {s.Bidding:N0}）"
                        + $" · 甲类 {s.Jia:N0} / 乙类 {s.Yi:N0} · 剂型变体 {s.Variants:N0} · 双通道 {s.DualChannel:N0} · 限定支付 {s.Restricted:N0}"
                        + $" · 中药饮片 {s.Decoctions:N0}（□ 单味不付见明细）· 商保创新药 {s.Commercial:N0} · 过渡期药 {s.Transition:N0}";
    }

    // ==================================================================
    // 页签切换
    // ==================================================================

    private string TabOf(object sender) =>
        sender == TabDec ? "dec" : sender == TabCom ? "com" : sender == TabTr ? "tr"
        : sender == TabPol ? "pol" : "var";

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _building) return;
        ApplyTab(TabOf(sender));
    }

    private void ApplyTab(string tab)
    {
        _tab = tab;
        _building = true;
        TabVar.IsChecked = tab == "var";
        TabDec.IsChecked = tab == "dec";
        TabCom.IsChecked = tab == "com";
        TabTr.IsChecked = tab == "tr";
        TabPol.IsChecked = tab == "pol";
        _building = false;

        var pol = tab == "pol";
        DrugGrid.Visibility = pol ? Visibility.Collapsed : Visibility.Visible;
        PolicyPanel.Visibility = pol ? Visibility.Visible : Visibility.Collapsed;
        FilterBar.Visibility = pol ? Visibility.Collapsed : Visibility.Visible;
        Pager.Visibility = pol ? Visibility.Collapsed : Visibility.Visible;
        if (pol)
        {
            ShowPolicy();
            return;
        }
        BuildFilters(tab);
        ApplyColumns(tab);
        Load(1);
    }

    private void ShowPolicy()
    {
        var p = App.State.Drug?.Policy;
        if (p == null || p.Rules.Count == 0)
        {
            PolicyHead.Text = "未载入 data/drug-policy.json（政策要点）";
            PolicySub.Text = "";
            PolicyList.ItemsSource = null;
            return;
        }
        PolicyHead.Text = $"{p.Meta.Doc}　{p.Meta.Exec} 起执行";
        var sb = new StringBuilder();
        sb.Append("执行范围：").Append(string.IsNullOrEmpty(p.Meta.Province) ? "" : $"省级依据 {p.Meta.Province}；")
          .Append("全市基本医疗保险、工伤保险和生育保险统一执行新版药品目录。");
        if (p.Meta.Repeals != null && p.Meta.Repeals.Count > 0)
            sb.Append("同时废止：").Append(string.Join("、", p.Meta.Repeals)).Append("。");
        sb.Append("\n发布来源：").Append(p.Meta.Source);
        var s = App.State.Drug?.Stat();
        if (s != null && s.Total > 0)
            sb.Append($"\n品种口径：西药 {s.West} · 中成药 {s.Tcm} · 谈判药品 {s.Negotiated} · 竞价药品 {s.Bidding} = {s.Total} 个品种；")
              .Append($"中药饮片 {s.Decoctions} 个；商保创新药 {s.Commercial} 个；过渡期药品 {s.Transition} 个。")
              .Append("\n德州本地口径：职工 / 居民先自付比例已逐条写入「目录品种」各行的两列；带 * 的医保支付标准按政策不得公开。");
        PolicySub.Text = sb.ToString();
        PolicyList.ItemsSource = p.Rules;
    }

    // ==================================================================
    // 检索
    // ==================================================================

    private static bool Hit(string blob, string kw)
        => !string.IsNullOrEmpty(blob)
           && (blob.Contains(kw, StringComparison.OrdinalIgnoreCase) || PinyinHelper.PyMatch(blob, kw));

    private void OnQueryText(object sender, TextChangedEventArgs e)
    {
        if (_building || !_loaded) return;
        _debounce.Poke();
    }

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _debounce.Cancel();
        Load(1);
    }

    private void OnSearch(object sender, RoutedEventArgs e)
    {
        _debounce.Cancel();
        Load(1);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _debounce.Cancel();
        _building = true;
        DrugQuery.Text = "";
        if (SecSel.Items.Count > 0) SecSel.SelectedIndex = 0;
        if (ClsSel.Items.Count > 0) ClsSel.SelectedIndex = 0;
        _building = false;
        _kw = ""; _sec = ""; _cls = "";
        Load(1);
        DrugQuery.Focus();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_building || !_loaded) return;
        var sec = (SecSel.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        // 品种页的「中药饮片 / 商保创新药 / 过渡期药品」是切栏目项，不当作筛选值
        if (sec.StartsWith("goto:"))
        {
            _building = true;
            if (SecSel.Items.Count > 0) SecSel.SelectedIndex = 0;
            _building = false;
            ApplyTab(sec.Substring(5));
            return;
        }
        _sec = sec;
        _cls = (ClsSel.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        Load(1);
    }

    private void OnPrev(object sender, RoutedEventArgs e) => PageTo(_page - 1);
    private void OnNext(object sender, RoutedEventArgs e) => PageTo(_page + 1);

    private void PageTo(int page)
    {
        if (page < 1 || page > _pages) return;
        Load(page);
    }

    private void Load(int page)
    {
        var drug = App.State.Drug;
        _kw = (DrugQuery.Text ?? "").Trim();
        _page = Math.Max(1, page);

        List<DrugRowVm> all;
        string label;
        switch (_tab)
        {
            case "dec": all = DecoctionRows(drug, _kw, _sec); label = "中药饮片"; break;
            case "com": all = CommercialRows(drug, _kw); label = "商保创新药"; break;
            case "tr": all = TransitionRows(drug, _kw); label = "过渡期药品"; break;
            default: all = VarietyRows(drug, _kw, _sec, _cls, out label); break;
        }

        _total = all.Count;
        _pages = Math.Max(1, (int)Math.Ceiling(_total / (double)PageSize));
        if (_page > _pages) _page = _pages;
        var rows = all.Skip((_page - 1) * PageSize).Take(PageSize).ToList();
        DrugGrid.ItemsSource = rows;

        var title = label + (_kw.Length > 0 ? $" · 关键词「{_kw}」" : "");
        DrugPageInfo.Text = $"{title} · 第 {_page}/{_pages} 页 · 共 {_total:N0} 条";
        DrugPrev.IsEnabled = _page > 1;
        DrugNext.IsEnabled = _page < _pages;

        if (!(drug?.HasData ?? false))
            DrugStatus.Text = "未载入 data/drug-catalog.json";
        else if (_total == 0)
            DrugStatus.Text = _kw.Length > 0 ? "无匹配记录（换个写法或只输名称前两个字）" : "无记录";
        else
            DrugStatus.Text = "";
    }

    // ---------- 目录品种 ----------

    private static bool ClassOk(DrugItem it, string cls) => cls switch
    {
        "jia" => it.PayClass == "甲",
        "yi" => it.PayClass == "乙",
        "dual" => it.DualChannel,
        "restricted" => it.Restricted,
        _ => true,
    };

    private static List<DrugRowVm> VarietyRows(DrugCatalogStore drug, string kw, string sec, string cls, out string label)
    {
        label = "目录品种";
        var rows = new List<DrugRowVm>();
        if (drug?.Items == null) return rows;
        foreach (var it in drug.Items)
        {
            if (!string.IsNullOrEmpty(sec) && it.Section != sec) continue;
            if (!ClassOk(it, cls)) continue;
            if (kw.Length > 0 && !Hit($"{it.Name} {it.Dosage} {it.Note} {it.Valid} {it.Seq}", kw)) continue;
            rows.Add(ToVm(it));
        }
        var secName = sec switch { "west" => "西药", "tcm" => "中成药", "negotiated" => "谈判药品", "bidding" => "竞价药品", _ => "" };
        if (secName.Length > 0) label += " · " + secName;
        label += cls switch { "jia" => " · 甲类", "yi" => " · 乙类", "dual" => " · 双通道", "restricted" => " · 限定支付范围", _ => "" };
        return rows;
    }

    private static DrugRowVm ToVm(DrugItem it)
    {
        var sb = new StringBuilder();
        sb.Append("目录归属：").Append(it.SectionLabel).Append(" 第 ").Append(it.Seq).Append(" 号 · ").Append(it.PayClassText);
        sb.Append("\n医保支付标准：").Append(it.StdText);
        sb.Append("\n个人先自付：职工 ").Append(it.Staff).Append("% · 居民 ").Append(it.Resident).Append("%（德州本地口径）");
        sb.Append("\n双通道：").Append(it.DualChannel ? "是（可在定点零售药店购买并按同等待遇支付）" : "否");
        if (!string.IsNullOrWhiteSpace(it.Note)) sb.Append("\n限定支付范围：").Append(it.Note);
        if (!string.IsNullOrWhiteSpace(it.Valid)) sb.Append("\n协议 / 支付标准有效期：").Append(it.Valid);
        if (it.Variants != null && it.Variants.Count > 0)
        {
            sb.Append($"\n剂型变体（{it.Variants.Count} 个，自付比例随主品种）：")
              .Append(string.Join("；", it.Variants.Select(v => $"{v.Name}〔{v.PayClass}类·第{v.RefSeq}号〕")));
        }
        return new DrugRowVm
        {
            Kind = "variety",
            PayClassText = it.PayClassText,
            Seq = it.Seq,
            Name = it.Name,
            Dosage = string.IsNullOrWhiteSpace(it.Dosage) ? "—" : it.Dosage,
            StdText = it.StdText,
            Staff = it.Staff + "%",
            Resident = it.Resident + "%",
            DualText = it.DualChannel ? "是" : "",
            Note = it.Note ?? "",
            Detail = sb.ToString(),
        };
    }

    // ---------- 中药饮片 ----------

    private static List<DrugRowVm> DecoctionRows(DrugCatalogStore drug, string kw, string sec)
    {
        var rows = new List<DrugRowVm>();
        if (drug?.Decoctions == null) return rows;
        var ex = drug.ExcludedDecoctions ?? new List<string>();
        var exTip = ex.Count > 0 ? "（" + string.Join("、", ex.Take(4)) + $" 等 {ex.Count} 种）" : "";
        foreach (var d in drug.Decoctions)
        {
            if (sec == "mark" && !d.SingleNoPay) continue;
            if (sec == "plain" && d.SingleNoPay) continue;
            if (kw.Length > 0 && !Hit(d.Name, kw)) continue;
            rows.Add(new DrugRowVm
            {
                Kind = "decoction",
                PayClassText = d.SingleNoPay ? "□ 单味不付" : "饮片",
                Seq = d.Seq.ToString(),
                Name = d.Name,
                Note = d.SingleNoPay ? "标注 □：单独使用统筹基金不予支付，全由这类饮片组成的处方也不予支付" : "基金予以支付",
                Detail = "目录归属：基金予以支付的中药饮片 第 " + d.Seq + " 号\n"
                         + (d.SingleNoPay
                             ? "标注 □：单独使用统筹基金不予支付，且全部由这些饮片组成的处方也不予支付。\n"
                             : "基金予以支付（单独或组方使用均可按规定支付）。\n")
                         + "政策依据：33 号通知「中药饮片」口径——基金予以支付的饮片按目录执行；\n"
                         + "不得纳入基金支付范围的饮片" + exTip + "单独列示，不在本目录内。",
            });
        }
        return rows;
    }

    // ---------- 商保创新药 ----------

    private static List<DrugRowVm> CommercialRows(DrugCatalogStore drug, string kw)
    {
        var rows = new List<DrugRowVm>();
        if (drug?.Commercial == null) return rows;
        foreach (var c in drug.Commercial)
        {
            var name = c.Name + (c.Brand.Length > 0 && c.Brand != "无" ? $"（{c.Brand}）" : "");
            if (kw.Length > 0 && !Hit($"{c.Name} {c.Brand} {c.Indication} {c.Note}", kw)) continue;
            var sb = new StringBuilder();
            sb.Append("目录归属：商业健康保险创新药品目录（2026年）第 ").Append(c.Seq).Append(" 号");
            if (c.Brand.Length > 0 && c.Brand != "无") sb.Append(" · 商品名 ").Append(c.Brand);
            sb.Append("\n医保支付：基本医疗保险、生育保险、工伤保险基金不予支付；由患者自费或商业健康保险支付，收费前须告知并签字确认。");
            sb.Append("\n双通道：纳入双通道管理，可不纳入按病种付费范围。");
            if (!string.IsNullOrWhiteSpace(c.Indication)) sb.Append("\n适应症：").Append(c.Indication);
            if (!string.IsNullOrWhiteSpace(c.Valid)) sb.Append("\n有效期：").Append(c.Valid);
            rows.Add(new DrugRowVm
            {
                Kind = "commercial",
                PayClassText = "商保不付",
                Seq = c.Seq.ToString(),
                Name = name,
                Note = string.IsNullOrWhiteSpace(c.Indication) ? c.Note : c.Indication,
                Detail = sb.ToString(),
            });
        }
        return rows;
    }

    // ---------- 过渡期药品 ----------

    private static List<DrugRowVm> TransitionRows(DrugCatalogStore drug, string kw)
    {
        var rows = new List<DrugRowVm>();
        if (drug?.Transition == null) return rows;
        foreach (var t in drug.Transition)
        {
            if (kw.Length > 0 && !Hit($"{t.Name} {t.Note}", kw)) continue;
            var sb = new StringBuilder();
            sb.Append("目录归属：过渡期药品（第 ").Append(t.Seq).Append(" 个）");
            sb.Append("\n过渡期至：").Append(t.Until).Append("（此前医保基金可按原支付标准继续支付）");
            sb.Append("\n支付标准：").Append(t.StdText);
            sb.Append("\n个人先自付：职工 ").Append(t.Staff).Append("% · 居民 ").Append(t.Resident).Append("%");
            if (!string.IsNullOrWhiteSpace(t.Note)) sb.Append("\n限定支付范围：").Append(t.Note);
            rows.Add(new DrugRowVm
            {
                Kind = "transition",
                PayClassText = "过渡期",
                Seq = t.Seq.ToString(),
                Name = t.Name,
                StdText = t.StdText,
                Staff = t.Staff + "%",
                Resident = t.Resident + "%",
                Note = t.Note ?? "",
                Detail = sb.ToString(),
            });
        }
        return rows;
    }

    // ==================================================================
    // 外部定位（Ctrl+K 速查 / 自检 / 截图探针）
    // ==================================================================

    /// <summary>按关键词定位：先搜目录品种，无命中再依次退到饮片 / 商保创新药 / 过渡期药品。</summary>
    public bool Locate(string query)
    {
        EnsureLoaded();
        _building = true;
        DrugQuery.Text = query ?? "";
        _building = false;
        foreach (var tab in new[] { "var", "dec", "com", "tr" })
        {
            ApplyTab(tab);
            if (_total > 0) return true;
        }
        return _total > 0;
    }

    /// <summary>自检 / 截图探针：切到指定页签（var / dec / com / tr / pol）。</summary>
    internal void DiagTab(string tab) => ApplyTab(tab ?? "var");

    /// <summary>自检 / 截图探针：填关键词并检索。</summary>
    internal void DiagQuery(string q)
    {
        EnsureLoaded();
        _building = true;
        DrugQuery.Text = q ?? "";
        _building = false;
        Load(1);
    }

    /// <summary>自检用：当前页可见行。</summary>
    internal List<DrugRowVm> DiagRows => DrugGrid.ItemsSource as List<DrugRowVm> ?? new List<DrugRowVm>();

    // ---------- 自检用：筛选器个性化状态 ----------
    internal int SecCount => SecSel.Items.Count;
    internal string SecText => (SecSel.SelectedItem as ComboBoxItem)?.Content as string ?? "";
    internal bool SecShown => SecSel.Visibility == Visibility.Visible;
    internal bool ClsShown => ClsSel.Visibility == Visibility.Visible;
    internal bool ColDualShown => ColDual.Visibility == Visibility.Visible;
    internal bool ColStdShown => ColStd.Visibility == Visibility.Visible;
    internal string NoteHeader => ColNote.Header as string ?? "";
    internal void DiagPickSec(int idx)
    {
        if (idx >= 0 && idx < SecSel.Items.Count) SecSel.SelectedIndex = idx;
    }
}
