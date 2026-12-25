using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Dip3Grouper;
using Microsoft.Win32;

namespace Dip3GrouperApp.Desktop;

/// <summary>
/// 「收费合规自查」面板 —— 把一屏收费明细按德州物价与基本物耗口径过一遍：
/// ① 清单自查：物价标准价超收 / 基本物耗不可另收 / 特殊耗材应减收 / 需核对项 /
///    加收项缺主项 / 重复行 / 未识别；
/// ② 病理计费核对：按蜡块数（或涂片数）核对病理诊断 / 处理 / 染色阶梯价与实收金额。
/// 规则与算法在 Core（<see cref="ComplianceChecker"/>），复用 WuhaoStore / DezhouPriceStore /
/// ZhijianStore 同一份数据，不另存口径。
/// </summary>
public partial class CompliancePanel : UserControl
{
    private const string SampleText =
        "磁共振（MR）平扫\t1\t500\n" +
        "注射费（静脉输液）\t1\t12\n" +
        "一次性输液器\t2\t6\n" +
        "换药费（小）\t1\t18\n" +
        "精密输液器\t1\t20\n" +
        "留置针\t1\t15\n" +
        "纱布\t1\t5\n" +
        "门诊诊查费（普通门诊）\t1\t7";

    private AppState _st;
    private bool _ready;
    private string _mode = "list";
    private bool _listShown;
    private bool _pathShown;
    private ComplianceReport _report;
    private string _sourceName = "";

    /// <summary>收起抽屉</summary>
    public event EventHandler CloseRequested;

    /// <summary>返回工具栏首页</summary>
    public event EventHandler BackRequested;

    /// <summary>挂在工具栏里时显示「‹ 返回」，单独截图时关掉</summary>
    public bool CanGoBack
    {
        get => BtnBack.Visibility == Visibility.Visible;
        set => BtnBack.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public CompliancePanel() : this(null) { }

    public CompliancePanel(AppState st)
    {
        InitializeComponent();
        _st = st;
        ResultGrid.RowHeight = double.NaN;   // 问题列会折行，行高交给内容
        PathGrid.RowHeight = double.NaN;
        Loaded += (_, _) => Init();
    }

    // ================= 初始化 =================

    private void Init()
    {
        if (_ready) return;
        _st ??= App.State;
        var w = _st.Wuhao;
        w.EnsureLoaded();
        var z = _st.Zhijian;
        z.EnsureLoaded();
        var n = _st.Dezhou?.Items?.Count ?? 0;
        TxtSub.Text = $"{w.Items.Count} 条基本物耗 · {w.Edges.Count} 条边界判断 · {n} 条物价 · 病理阶梯价";
        _ready = true;
    }

    // ================= 模式切换 =================

    private void OnMode(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var tag = (sender as RadioButton)?.Tag as string ?? "list";
        _mode = tag;
        ViewList.Visibility = tag == "list" ? Visibility.Visible : Visibility.Collapsed;
        ViewPath.Visibility = tag == "path" ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Text = tag == "path" ? "按蜡块数核对病理阶梯价" : "粘贴收费明细 · 一键体检";
    }

    // ================= ① 清单自查 =================

    private string LevelId()
        => LevelSel.SelectedIndex == 1 ? "2" : LevelSel.SelectedIndex == 2 ? "1" : "3";

    private void OnInputText(object sender, TextChangedEventArgs e)
    {
        if (TxtHint != null)
            TxtHint.Visibility = string.IsNullOrEmpty(TxtInput.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            RunList();
        }
    }

    private void OnLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (_listShown) RunList();
    }

    private void OnRun(object sender, RoutedEventArgs e) => RunList();

    private void OnSample(object sender, RoutedEventArgs e)
    {
        TxtInput.Text = SampleText;
        TxtInput.CaretIndex = TxtInput.Text.Length;
        RunList();
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        TxtInput.Text = "";
        ResultGrid.ItemsSource = null;
        SummaryBar.Visibility = Visibility.Collapsed;
        EmptyPanel.Visibility = Visibility.Visible;
        TxtErr.Visibility = Visibility.Collapsed;
        _listShown = false;
        _report = null;
        _sourceName = "";
        BtnExport.IsEnabled = false;
        BtnAiFix.IsEnabled = false;
        BtnPatient.IsEnabled = false;
        ShowDetail(null);
        TxtInput.Focus();
    }

    /// <summary>导入 HIS / Excel 收费明细：自动识别列后填入输入框并立刻自查。</summary>
    private void OnImportExcel(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择收费明细（Excel）",
            Filter = "Excel 明细|*.xlsx;*.xls",
            DefaultExt = ".xlsx",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dlg.FileName);
            var text = ComplianceExcel.ToLinesText(bytes);
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowError("这个表里没读到明细行：请确认首个工作表含「项目名称 / 数量 / 金额」列。");
                return;
            }
            _sourceName = Path.GetFileName(dlg.FileName);
            TxtInput.Text = text;
            RunList();
            TxtStatus.Text = $"已导入 {_sourceName} · {ComplianceChecker.ParseLines(text).Count} 条明细";
        }
        catch (Exception ex)
        {
            ShowError("导入失败：" + ex.Message);
        }
    }

    /// <summary>导出整改清单：汇总 + 问题行（含依据原文与处理建议）+ 全量结果。</summary>
    private void OnExportReport(object sender, RoutedEventArgs e)
    {
        if (_report == null || _report.Total == 0) return;
        var dlg = new SaveFileDialog
        {
            Title = "导出收费合规整改清单",
            Filter = "Excel 文件|*.xlsx",
            DefaultExt = ".xlsx",
            FileName = "收费合规整改清单_" + DateTime.Now.ToString("yyyyMMdd_HHmm"),
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var bytes = ComplianceExcel.BuildReport(_report, _sourceName,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            File.WriteAllBytes(dlg.FileName, bytes);
            MessageBox.Show($"已导出 {_report.Total} 条结果（整改清单 {_report.Bad + _report.Deduct + _report.Check} 条）。",
                "导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("导出失败：" + ex.Message);
        }
    }

    /// <summary>生成患者费用解释单（A4 打印友好 HTML，保存后用默认浏览器打开即可打印/存 PDF）。</summary>
    private void OnPatientBill(object sender, RoutedEventArgs e)
    {
        if (_report == null || _report.Total == 0) return;
        var dlg = new SaveFileDialog
        {
            Title = "保存患者费用解释单",
            Filter = "网页文件|*.html",
            DefaultExt = ".html",
            FileName = "患者费用解释单_" + DateTime.Now.ToString("yyyyMMdd_HHmm"),
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var bill = PatientBillExplain.Build(_report, _st.Dezhou, "", "", "", _st.Pay);
            File.WriteAllText(dlg.FileName, PatientBillExplain.BuildHtml(bill),
                new System.Text.UTF8Encoding(false));
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName)
                { UseShellExecute = true });
            }
            catch { /* 浏览器打不开不影响文件已保存 */ }
            TxtStatus.Text = $"已生成患者解释单 {bill.Lines.Count} 项 · 需核实 {bill.WarningCount} 项";
        }
        catch (Exception ex) { ShowError("生成解释单失败：" + ex.Message); }
    }

    /// <summary>诊断入口：生成当前自查结果的患者解释单 HTML（供自检）。</summary>
    internal string DiagPatientHtml() => _report == null
        ? ""
        : PatientBillExplain.BuildHtml(PatientBillExplain.Build(_report, _st.Dezhou, "", "", "", _st.Pay));

    /// <summary>把当前自查的问题行交给已配置的模型生成整改说明（弹窗内走同一套证据与排版）。</summary>
    private void OnAiFix(object sender, RoutedEventArgs e)
    {
        if (_report == null || _report.Total == 0) return;
        var owner = Window.GetWindow(this);
        PriceAiWindow.OpenCompliance(owner, _report);
    }

    private void ShowError(string msg)
    {
        TxtErr.Text = msg;
        TxtErr.Visibility = Visibility.Visible;
    }

    /// <summary>诊断入口：导入文本并立刻自查（供自检与离屏截图）。</summary>
    public void DiagLoadText(string text)
    {
        if (!_ready) Init();
        TabList.IsChecked = true;
        TxtInput.Text = text ?? "";
        RunList();
    }

    /// <summary>诊断入口：导出当前自查报告字节（供自检核对）。</summary>
    public byte[] DiagExportBytes() => _report == null
        ? Array.Empty<byte>()
        : ComplianceExcel.BuildReport(_report, _sourceName, "2026-01-01 00:00");

    public ComplianceReport DiagReport => _report;

    private void RunList()
    {
        if (!_ready) Init();
        _st ??= App.State;
        var text = TxtInput.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            TxtErr.Text = "先粘贴或输入收费明细（每行一条）。";
            TxtErr.Visibility = Visibility.Visible;
            return;
        }
        var rep = ComplianceChecker.Check(text, LevelId(), _st.Wuhao, _st.Dezhou, _st.Pay, _st.Drug);
        if (rep.Total == 0)
        {
            TxtErr.Text = "没有解析到明细行：每行请写「项目名称或编码 数量 金额」。";
            TxtErr.Visibility = Visibility.Visible;
            return;
        }
        TxtErr.Visibility = Visibility.Collapsed;
        ShowReport(rep);
    }

    private void ShowReport(ComplianceReport rep)
    {
        _report = rep;
        _listShown = true;
        BtnExport.IsEnabled = true;
        BtnAiFix.IsEnabled = true;
        BtnPatient.IsEnabled = true;
        EmptyPanel.Visibility = Visibility.Collapsed;
        SummaryBar.Visibility = Visibility.Visible;
        ResultGrid.ItemsSource = rep.Rows;
        TxtSummary.Text =
            $"共 {rep.Total} 条 · 违规 {rep.Bad} · 应减收 {rep.Deduct} · 需核对 {rep.Check} · 提示 {rep.Info} · 通过 {rep.Ok}";
        if (rep.Overcharge > 0)
        {
            TxtOver.Text = $"涉嫌多收 ¥{ComplianceChecker.Num(rep.Overcharge)}";
            TxtOver.Foreground = Res("B.Danger");
        }
        else
        {
            TxtOver.Text = "未发现多收金额";
            TxtOver.Foreground = Res("B.Muted");
        }

        // 自动定位第一条违规，没有就选第一行
        var idx = rep.Rows.FindIndex(r => r.Tone == ComplianceChecker.ToneBad);
        if (idx < 0) idx = 0;
        ResultGrid.SelectedIndex = idx;
        ShowDetail(ResultGrid.SelectedItem as ComplianceRow);
    }

    private void OnResultSel(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        ShowDetail(ResultGrid.SelectedItem as ComplianceRow);
    }

    private void ShowDetail(ComplianceRow row)
    {
        if (row == null)
        {
            TxtDetailHead.Text = "点选一行查看依据原文与处理建议。";
            TxtDetailHead.Foreground = Res("B.Text");
            TxtDetailBasis.Text = "";
            TxtDetailNote.Text = "";
            return;
        }
        var code = string.IsNullOrEmpty(row.Code) ? "" : $"（{row.Code}）";
        TxtDetailHead.Text = $"第 {row.LineNo} 行 · {row.Verdict} · {row.Name}{code}";
        TxtDetailHead.Foreground = row.Tone == ComplianceChecker.ToneBad ? Res("B.Danger") : Res("B.Text");
        TxtDetailBasis.Text = "依据：" + (string.IsNullOrWhiteSpace(row.Basis) ? "—" : row.Basis);
        TxtDetailNote.Text = string.IsNullOrWhiteSpace(row.Note) ? "" : "建议 / 说明：" + row.Note;
    }

    // ================= ② 病理计费核对 =================

    private int WaxValue()
        => int.TryParse((TxtWax.Text ?? "").Trim(), out var n) ? Math.Max(0, Math.Min(60, n)) : 0;

    private string PathModeValue() => CbPathMode.SelectedIndex switch
    {
        1 => ZhijianStore.ModeComplex,
        2 => ZhijianStore.ModeCell,
        3 => ZhijianStore.ModeTct,
        _ => ZhijianStore.ModeNormal,
    };

    private string PathLevelId() => PathLevel.SelectedIndex == 0 ? "2" : "3";

    private void OnWaxMinus(object sender, RoutedEventArgs e) => StepWax(-1);

    private void OnWaxPlus(object sender, RoutedEventArgs e) => StepWax(1);

    private void StepWax(int delta)
    {
        if (!_ready) Init();
        var n = Math.Max(0, Math.Min(60, WaxValue() + delta));
        TxtWax.Text = n.ToString();
        TxtWax.CaretIndex = TxtWax.Text.Length;
        if (_pathShown) RunPath();
    }

    private void OnWaxText(object sender, TextChangedEventArgs e)
    {
        // 手动改数字只更新文本；点「开始核对」或按回车时再算，避免输入过程反复刷新
    }

    private void OnPathOpt(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (_pathShown) RunPath();
    }

    private void OnPathChargedKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        RunPath();
    }

    private void OnRunPath(object sender, RoutedEventArgs e) => RunPath();

    private void RunPath()
    {
        if (!_ready) Init();
        _st ??= App.State;
        _pathShown = true;
        var wax = WaxValue();
        if (wax <= 0)
        {
            PathGrid.ItemsSource = null;
            TxtPathBadge.Text = "未填蜡块数";
            TxtPathTitle.Text = "先填蜡块数（≥ 1）再核对";
            TxtPathTitle.Foreground = Res("B.Text");
            TxtPathNote.Text = "蜡块数按病理科实际取材、包埋制作的数量填写；细胞 / TCT 类填玻片张数。";
            TxtPathBasis.Text = "";
            PathBadge.Background = Res("B.Muted");
            PathCard.Background = Res("B.InfoBg");
            PathCard.BorderBrush = Res("B.InfoBorder");
            return;
        }
        var pc = ComplianceChecker.CheckPathology(wax, PathModeValue(), PathLevelId(), TxtPathCharged.Text, _st.Zhijian);
        ShowPath(pc);
    }

    private void ShowPath(PathologyCheck pc)
    {
        PathGrid.ItemsSource = pc.Lines;
        TxtPathBadge.Text = pc.Verdict;
        TxtPathTitle.Text = pc.Title;
        TxtPathNote.Text = pc.Note;
        TxtPathBasis.Text = "依据：" + pc.Basis;

        var (badgeKey, bgKey, borderKey, titleKey) = pc.Tone switch
        {
            ComplianceChecker.ToneBad => ("B.Danger", "B.DangerSoft", "B.Danger", "B.Danger"),
            ComplianceChecker.ToneOk => ("B.Ok", "B.InfoBg", "B.InfoBorder", "B.Text"),
            _ => ("B.Warn", "B.WarnBg", "B.Warn", "B.Text"),
        };
        PathBadge.Background = Res(badgeKey);
        PathCard.Background = Res(bgKey);
        PathCard.BorderBrush = Res(borderKey);
        TxtPathTitle.Foreground = Res(titleKey);
    }

    // ================= 键盘 / 关闭 =================

    /// <summary>抽屉展开时由框架转发：Ctrl+F 定位输入区；Esc 交给外层收起抽屉</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            FocusSearch();
            e.Handled = true;
            return true;
        }
        return false;
    }

    public void FocusSearch()
    {
        if (!_ready) Init();
        if (_mode == "path") TxtWax.Focus();
        else TxtInput.Focus();
    }

    private void OnBack(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    // ================= 离屏截图 / 自检 =================

    /// <summary>
    /// 离屏诊断：mode = "list" 时 query 传 "demo" 用示例明细、或直接传明细文本（\n 换行）；
    /// mode = "path" 时 query 形如 "蜡块数:类型:级别(2|3):实收金额"。
    /// </summary>
    internal void Diag(string mode, string query)
    {
        if (!_ready) Init();
        if (mode == "path" || mode == "p")
        {
            TabPath.IsChecked = true;
            if (!string.IsNullOrEmpty(query))
            {
                var parts = query.Split(':');
                if (parts.Length >= 1 && int.TryParse(parts[0], out var wax)) TxtWax.Text = wax.ToString();
                if (parts.Length >= 2 && parts[1].Length > 0)
                {
                    for (var i = 0; i < CbPathMode.Items.Count; i++)
                        if ((CbPathMode.Items[i] as ComboBoxItem)?.Content as string == parts[1])
                            CbPathMode.SelectedIndex = i;
                }
                if (parts.Length >= 3 && parts[2].Length > 0) PathLevel.SelectedIndex = parts[2] == "3" ? 1 : 0;
                if (parts.Length >= 4) TxtPathCharged.Text = parts[3];
            }
            RunPath();
            return;
        }

        TabList.IsChecked = true;
        if (query == "demo" || query == "sample")
        {
            TxtInput.Text = SampleText;
            RunList();
        }
        else if (!string.IsNullOrEmpty(query))
        {
            TxtInput.Text = query.Replace("\\n", "\n");
            RunList();
        }
    }

    private static Brush Res(string key)
        => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
}
