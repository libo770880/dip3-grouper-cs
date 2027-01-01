using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Dip3Grouper;

namespace Dip3GrouperApp.Desktop.Views.Admin;

/// <summary>
/// 后台「数据体检」页：
/// ① 一键体检（数据文件是否齐全 / 能否解析 / 条数是否正常 / 是否过旧 / 备份与磁盘）；
/// ② 本机数据备份 / 迁移（设置 / 主题 / 字号 / 口令 / 收藏 / 历史 / 物价 AI / 物耗手工维护），
///    换电脑时打成一个 zip 带走，导入前校验 SHA-256、自动备份旧文件。
/// </summary>
public partial class AdminHealthView : UserControl
{
    private bool _loaded;
    private bool _busy;

    public AdminHealthView()
    {
        InitializeComponent();
    }

    /// <summary>首次进入时加载（与其它后台页一致的懒加载约定）</summary>
    public void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        BuildSpecs();
        OnRun(null, null);
        RenderDiff();
    }

    /// <summary>诊断/自检用：当前差异摘要条数</summary>
    internal int DiffCount => new UpdateDiffDigestStore().Count;

    private void RenderDiff()
    {
        var store = new UpdateDiffDigestStore();
        var shown = store.Entries.Take(8).Select(e => new UpdateDiffEntry
        {
            Time = e.Time, Source = e.Source, Title = e.Title, Summary = e.Summary,
            Lines = e.Lines.Take(10).ToList(),
        }).ToList();
        DiffList.ItemsSource = shown;
        TxtDiffEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtDiffHint.Text = store.Count == 0
            ? "每次数据更新或解读辅导增量落库后，自动记录「本次改了哪几条」，便于核对政策变化。"
            : $"共 {store.Count} 次增量落库记录（展示最近 {shown.Count} 次，完整内容可导出文本）。";
    }

    private void OnDiffExport(object sender, RoutedEventArgs e)
    {
        var store = new UpdateDiffDigestStore();
        if (store.Count == 0) { TxtDiffHint.Text = "还没有可导出的更新差异记录。"; return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出数据更新差异摘要",
            FileName = "数据更新差异_" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt",
            Filter = "文本文件|*.txt",
            DefaultExt = ".txt",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName,
                string.Join("\n\n", store.Entries.Select(x => x.FormatText())),
                new System.Text.UTF8Encoding(false));
            TxtDiffHint.Text = $"已导出 {store.Count} 次差异 → {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex) { TxtDiffHint.Text = "导出失败：" + ex.Message; }
    }

    private void OnDiffClear(object sender, RoutedEventArgs e)
    {
        new UpdateDiffDigestStore().Clear();
        RenderDiff();
    }

    // ================= 体检 =================

    private void OnRun(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        BtnRun.IsEnabled = false;
        try
        {
            var report = DataHealth.Run(App.State);
            CheckGrid.ItemsSource = report.Checks;
            TxtBadCount.Text = report.Bad.ToString();
            TxtWarnCount.Text = report.Warn.ToString();
            TxtOkCount.Text = report.Ok.ToString();
            ChipBad.Visibility = report.Bad > 0 ? Visibility.Visible : Visibility.Collapsed;
            ChipWarn.Visibility = report.Warn > 0 ? Visibility.Visible : Visibility.Collapsed;
            ChipOk.Visibility = Visibility.Visible;
            TxtSummary.Text = report.Summary;
            TxtSummary.SetResourceReference(TextBlock.ForegroundProperty, report.Bad > 0 ? "B.Danger" : "B.Muted");
            AuditLog.Write(AuditAction.Setting, "数据体检", $"一键体检：{report.Summary}");
        }
        catch (Exception ex)
        {
            TxtSummary.Text = "体检失败：" + ex.Message;
            TxtSummary.SetResourceReference(TextBlock.ForegroundProperty, "B.Danger");
        }
        finally
        {
            _busy = false;
            BtnRun.IsEnabled = true;
        }
    }

    /// <summary>
    /// 补全缺失 / 修正已知折行错乱的业务数据文件（启动后也会自动静默跑一次），
    /// 逐个对官方仓库 SHA256SUMS 校验，覆盖前自动备份；正常已有文件与私有配置一律不动。
    /// </summary>
    private async void OnSeed(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var missing = DataSeedClient.NeedsRepair();
        if (missing.Count == 0)
        {
            TxtSummary.Text = "业务数据文件齐全，没有需要补全或修正的。";
            return;
        }
        var labels = string.Join("、", missing.Select(m => m.Label));
        if (MessageBox.Show(Window.GetWindow(this),
                $"发现 {missing.Count} 个缺失或已知文字错乱的数据文件：{labels}。\n\n从官方仓库下载并按 SHA-256 校验后补全/修正（旧文件自动备份）？",
                "补全 / 修正数据", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _busy = true;
        BtnRun.IsEnabled = false;
        BtnSeed.IsEnabled = false;
        string msg;
        try
        {
            TxtSummary.Text = "正在从官方仓库补全/修正数据…";
            var res = await DataSeedClient.EnsureMissingAsync((_, s) => Dispatcher.Invoke(() => TxtSummary.Text = s));
            if (res.Ok && res.Applied.Count > 0) App.State.ReloadAll();
            msg = res.Message;
        }
        catch (Exception ex)
        {
            msg = "补全失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
            BtnRun.IsEnabled = true;
            BtnSeed.IsEnabled = true;
        }
        OnRun(null, null);
        TxtSummary.Text = msg;
    }

    private void OnOpenDir(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.Root) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("打开失败：" + ex.Message, "数据体检", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // ================= 本机数据备份 / 迁移 =================

    /// <summary>一条可备份条目的界面模型（勾选状态 + 本机现状）。</summary>
    public sealed class SpecVm
    {
        public LocalBackupSpec Spec { get; init; }
        public string Display { get; init; } = "";
        public bool IsChecked { get; set; }
        public bool CanCheck { get; init; }
    }

    private readonly List<SpecVm> _specs = new();

    private void BuildSpecs()
    {
        _specs.Clear();
        foreach (var (spec, fi) in LocalDataBackup.Inspect())
        {
            var state = fi == null ? "（本机无此文件）" : DataCatalog.SizeText(fi.Length);
            _specs.Add(new SpecVm
            {
                Spec = spec,
                Display = $"{spec.Label} · {state}",
                IsChecked = fi != null && spec.DefaultOn,
                CanCheck = fi != null,
            });
        }
        SpecList.ItemsSource = _specs;
    }

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        BuildSpecs();
        SetStatus(TxtBackupStatus, "已刷新本机数据现状。", true);
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var picked = _specs.Where(s => s.IsChecked).Select(s => s.Spec).ToList();
        if (picked.Count == 0)
        {
            SetStatus(TxtBackupStatus, "请先勾选要导出的本机数据（至少一项）。", false);
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出本机数据包",
            FileName = $"DIP3-本机数据包-{Environment.MachineName}-{DateTime.Now:yyyyMMdd}.zip",
            Filter = "本机数据包 (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            _busy = true;
            BtnExport.IsEnabled = BtnImport.IsEnabled = BtnRefresh.IsEnabled = false;
            var set = picked.ToHashSet();
            var res = LocalDataBackup.Export(dlg.FileName, s => set.Contains(s),
                (pct, msg) => Dispatcher.Invoke(() => SetStatus(TxtBackupStatus, msg, true)));
            SetStatus(TxtBackupStatus, res.Ok ? res.Message + "：" + res.FilePath : res.Message, res.Ok);
            if (res.Ok) AuditLog.Write(AuditAction.Export, "本机数据", $"导出本机数据包 {Path.GetFileName(res.FilePath)}（{res.FileCount} 个文件）");
        }
        catch (Exception ex)
        {
            SetStatus(TxtBackupStatus, "导出失败：" + ex.Message, false);
        }
        finally
        {
            _busy = false;
            BtnExport.IsEnabled = BtnImport.IsEnabled = BtnRefresh.IsEnabled = true;
        }
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入本机数据包",
            Filter = "本机数据包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;

        // 先看包里有什么，让用户确认会覆盖哪些本机文件
        var preview = LocalDataBackup.InspectPackage(dlg.FileName);
        if (!preview.Ok)
        {
            SetStatus(TxtBackupStatus, preview.Message, false);
            return;
        }
        var names = string.Join("\n", preview.Entries.Take(12).Select(e => "· " + e.Label + "（" + e.RelPath + "）"));
        if (preview.Entries.Count > 12) names += $"\n… 共 {preview.Entries.Count} 个文件";
        var ask = MessageBox.Show(Window.GetWindow(this),
            $"将导入以下 {preview.Entries.Count} 个文件并覆盖本机同名数据：\n\n{names}\n\n" +
            "导入前会把被覆盖的旧文件备份到 data/_backup/；确认继续？",
            "导入本机数据包", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (ask != MessageBoxResult.OK) return;

        try
        {
            _busy = true;
            BtnExport.IsEnabled = BtnImport.IsEnabled = BtnRefresh.IsEnabled = false;
            var res = LocalDataBackup.Import(dlg.FileName, null,
                (pct, msg) => Dispatcher.Invoke(() => SetStatus(TxtBackupStatus, msg, true)));
            if (res.Applied.Count > 0)
            {
                LocalDataBackup.ReloadAfterImport(App.State);
                OnRun(null, null);
                BuildSpecs();
            }
            SetStatus(TxtBackupStatus, res.Message, res.Ok);
        }
        catch (Exception ex)
        {
            SetStatus(TxtBackupStatus, "导入失败：" + ex.Message, false);
        }
        finally
        {
            _busy = false;
            BtnExport.IsEnabled = BtnImport.IsEnabled = BtnRefresh.IsEnabled = true;
        }
    }

    private void SetStatus(TextBlock target, string text, bool ok)
    {
        target.Text = text ?? "";
        target.SetResourceReference(TextBlock.ForegroundProperty, ok ? "B.Muted" : "B.Danger");
    }

    // ================= 诊断 / 自检钩子 =================

    /// <summary>自检用：最近一次体检结果行数</summary>
    internal int DiagCheckCount => CheckGrid.Items.Count;

    /// <summary>自检用：勾选的条目名</summary>
    internal List<string> DiagCheckedSpecs => _specs.Where(s => s.IsChecked).Select(s => s.Spec.RelPath).ToList();

    /// <summary>自检用：按相对路径勾选 / 取消</summary>
    internal void DiagSetSpec(string relPath, bool on)
    {
        foreach (var s in _specs)
            if (s.Spec.RelPath == relPath) s.IsChecked = on;
    }
}
