using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Dip3Grouper;

namespace Dip3GrouperApp.Desktop;

/// <summary>
/// Release 检查更新（Gitee 优先，GitHub 回退）。
/// 原理：启动后（以及点「检查更新」时）依次请求
/// Gitee: https://gitee.com/api/v5/repos/&lt;owner&gt;/{repo}/releases/latest
/// GitHub: https://api.github.com/repos/&lt;owner&gt;/{repo}/releases/latest
/// 两者返回字段一致（tag_name / body / assets[].browser_download_url），
/// 优先下载匹配当前版本的增量包；没有增量包时使用校验过的整包。
/// 仓库公开，整个流程不需要任何 Token / 登录。国内访问 Gitee 更快，故优先，
/// Gitee 连不上（仓库未建 / 网络问题）才回退 GitHub，保证迁移期不失去更新能力。
/// 发布新版本的固定动作：改 Directory.Build.props → publish-desktop.bat 重打包 →
/// 生成增量包/整包 → 更新仓库根目录 SHA256SUMS 并提交 → Gitee 用 API 建 Release 并上传附件
/// （tools/gitee_release.py，tag 用 vX.Y.Z）→ 同步 GitHub Release 兜底。
/// Gitee 附件接口不返回 size/digest，故 Gitee 资产走 SelectAttested + SHA256SUMS 校验；
/// GitHub 资产仍用自带的 sha256: digest。检查失败（无网 / 被墙 / 限流）一律静默或提示失败。
/// </summary>
internal static class UpdateChecker
{
    /// <summary>与程序程序集及菜单共用版本号。</summary>
    public static string CurrentVersion => AppVersion.Current;

    private const string RepoName = "dip3-grouper-cs";
    // Gitee（主源）—— 个人空间路径
    private const string GiteeOwner = "libo1233212";
    private const string GiteeLatestApi = $"https://gitee.com/api/v5/repos/{GiteeOwner}/{RepoName}/releases/latest";
    private const string GiteeReleasesPage = $"https://gitee.com/{GiteeOwner}/{RepoName}/releases";
    /// <summary>Gitee 附件没有 digest 字段，大小与 SHA-256 以仓库根目录的 SHA256SUMS 为准（master 分支）。</summary>
    internal const string GiteeSumsUrl = $"https://gitee.com/{GiteeOwner}/{RepoName}/raw/master/SHA256SUMS";
    /// <summary>自检读取：主源 API（Gitee）</summary>
    internal const string PrimaryApi = GiteeLatestApi;
    // GitHub（回退源）—— 原 owner，自检 LatestApi 断言保持指向它
    private const string RepoOwner = "libo770880";
    private const string LatestApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    private const string ReleasesPage = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private static readonly HttpClient Http = new()
    {
        // 检查更新不能拖慢启动：8 秒拿不到就当没有
        Timeout = TimeSpan.FromSeconds(8),
    };

    static UpdateChecker()
    {
        // GitHub API 要求所有请求带 User-Agent，否则 403
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DIP3-Desktop-Updater/" + CurrentVersion);
    }

    private static readonly SemaphoreSlim Gate = new(1);

    /// <summary>Source = 命中的源（Gitee / GitHub）</summary>
    public sealed record ReleaseInfo(string Tag, string Notes, PortableUpdate.Asset Asset,
        PortableUpdate.Asset Full, string Source);

    /// <summary>取最新 Release 信息：Gitee 优先，失败回退 GitHub；都失败返回 null（静默）。
    /// 两个源 tag 相同时优先取带可用校验资产的那个源（Gitee 附件或 GitHub 资产），
    /// 都没有则回退未校验信息（只能手动下载）。</summary>
    public static async Task<ReleaseInfo> CheckAsync(CancellationToken ct = default)
    {
        var gitee = await CheckSourceAsync(GiteeLatestApi, GiteeReleasesPage, "Gitee", ct).ConfigureAwait(false);
        var github = await CheckSourceAsync(LatestApi, ReleasesPage, "GitHub", ct).ConfigureAwait(false);
        if (gitee is null) return github;
        if (github is null) return gitee;
        if (TagNewer(github.Tag, gitee.Tag)) return github;
        if (TagNewer(gitee.Tag, github.Tag)) return gitee;
        return gitee.Asset is not null ? gitee : github.Asset is not null ? github : gitee;
    }

    /// <summary>tag a 是否比 tag b 新（独立于 CurrentVersion，用于比较两个源）。</summary>
    private static bool TagNewer(string a, string b)
    {
        var x = ParseVersion(a);
        var y = ParseVersion(b);
        if (x is null || y is null) return false;
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
            if (p != q) return p > q;
        }
        return false;
    }

    private static async Task<ReleaseInfo> CheckSourceAsync(string api, string page, string source,
        CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(api, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) return null;
            var arch = RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "x64", Architecture.X86 => "x86", _ => "" };
            tag = tag.Trim();
            var version = tag.TrimStart('v');
            var asset = PortableUpdate.Select(root, CurrentVersion, version, arch, page);
            var full = PortableUpdate.Select(root, version, version, arch, page);
            if (source == "Gitee" && (asset == null || full == null))
            {
                var sums = await FetchGiteeSumsAsync(ct).ConfigureAwait(false);
                if (sums != null)
                {
                    asset ??= PortableUpdate.SelectAttested(root, CurrentVersion, version, arch, page, sums);
                    full ??= PortableUpdate.SelectAttested(root, version, version, arch, page, sums);
                }
            }
            return new ReleaseInfo(tag,
                root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
                asset, full, source);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取 Gitee 仓库的 SHA256SUMS（Gitee 附件缺 size/digest 时的校验来源）；失败返回 null，不影响主流程。</summary>
    private static async Task<IReadOnlyDictionary<string, PortableUpdate.Checksum>> FetchGiteeSumsAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(GiteeSumsUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var map = PortableUpdate.ParseChecksums(text);
            return map.Count > 0 ? map : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 语义化版本比较：latestTag 是否比 <see cref="CurrentVersion"/> 新。
    /// 接受 v1.2.3 / 1.2.3 / 1.2 三种写法；逐段比数字，段数不足补 0；解析不了返回 false。
    /// </summary>
    public static bool IsNewer(string latestTag)
    {
        var cur = ParseVersion(CurrentVersion);
        var lat = ParseVersion(latestTag);
        if (cur is null || lat is null) return false;
        for (var i = 0; i < Math.Max(cur.Length, lat.Length); i++)
        {
            var a = i < cur.Length ? cur[i] : 0;
            var b = i < lat.Length ? lat[i] : 0;
            if (a != b) return b > a;
        }
        return false;
    }

    private static int[] ParseVersion(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        var dot = s.IndexOfAny(['-', '+']);
        if (dot >= 0) s = s[..dot];
        var parts = s.Split('.');
        if (parts.Length is < 1 or > 4) return null;
        var nums = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out var n) || n < 0) return null;
            nums[i] = n;
        }
        return nums;
    }

    /// <summary>
    /// 启动后的静默检查：有新版才打扰用户（弹一个选择框），其余情况（最新 / 无网）一声不吭。
    /// </summary>
    public static async void CheckOnStartup(Window owner)
    {
        await CheckAndOfferAsync(owner, true);
    }

    /// <summary>
    /// 手动「检查更新」：把结果明确告诉用户（已是最新也报），失败也报。
    /// 返回给按钮刷新提示条用的短文案。
    /// </summary>
    public static Task CheckManualAsync(Window owner) => CheckAndOfferAsync(owner, false);

    private static async Task CheckAndOfferAsync(Window owner, bool silent)
    {
        if (!await Gate.WaitAsync(0)) return;
        try
        {
            var rel = await CheckAsync();
            if (owner is not { IsLoaded: true }) return;
            if (rel is null || !IsNewer(rel.Tag))
            {
                if (!silent)
                    MessageBox.Show(owner, rel == null ? "暂时无法连接 Gitee / GitHub，请稍后重试。"
                        : $"已是最新版本 v{CurrentVersion}。\n\n（{rel.Source} 最新 Release：{rel.Tag}）", "检查更新");
                return;
            }
            var app = AppContext.BaseDirectory;
            if (!File.Exists(Path.Combine(app, "hostfxr.dll")) || Path.GetFileName(Environment.ProcessPath) != AppUpdateClient.MainExeName ||
                rel.Asset == null)
            {
                if (MessageBox.Show(owner, $"发现新版本 {rel.Tag}（来源 {rel.Source}）。此安装需要手动下载，是否打开下载页？",
                    "软件更新", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) == MessageBoxResult.Yes)
                    OpenReleasesPage(rel.Source == "Gitee" ? GiteeReleasesPage : ReleasesPage);
                return;
            }
            var page = rel.Source == "Gitee" ? GiteeReleasesPage : ReleasesPage;
            if (!await InstallAsync(owner, rel, rel.Asset, app, rel.Source, page)
                && rel.Asset.Incremental && rel.Full != null && owner.IsLoaded)
                await InstallAsync(owner, rel, rel.Full, app, rel.Source, page);
        }
        catch (Exception ex)
        {
            if (owner.IsLoaded) MessageBox.Show(owner, ex.Message, "软件更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Gate.Release(); }
    }

    private static async Task<bool> InstallAsync(Window owner, ReleaseInfo rel, PortableUpdate.Asset asset, string app,
        string source, string page)
    {
        var mode = asset.Incremental ? "增量包" : "完整更新包";
        var notes = rel.Notes.Length > 500 ? rel.Notes[..500] + "…" : rel.Notes;
        if (MessageBox.Show(owner, $"发现新版本 {rel.Tag}（当前 v{CurrentVersion}）。\n\n{notes}\n\n" +
            $"是否下载{mode}（{DataCatalog.SizeText(asset.Size)}）？更新会保留本机设置、收藏与私有数据；" +
            "随包下发的业务数据（物价 / 医保支付目录 / 药品目录等）以新版为准，旧文件自动备份到 data\\_backup。",
            "软件更新", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes)
            return true;

        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var bar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 12, 0, 16) };
        var status = new TextBlock { Text = $"正在连接 {source}…" };
        var stop = new Button { Content = "取消", Width = 78, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(status); panel.Children.Add(bar); panel.Children.Add(stop);
        var dialog = new Window { Owner = owner, Title = "正在更新 DIP 3.0", Width = 380,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Content = panel };
        dialog.Closed += (_, _) => cancel.Cancel();
        stop.Click += (_, _) => dialog.Close();
        var work = Path.Combine(Path.GetTempPath(), "DIP3-update-" + Guid.NewGuid().ToString("N"));
        bool handedOff = false;
        dialog.Show();
        try
        {
            using var download = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            download.DefaultRequestHeaders.UserAgent.ParseAdd("DIP3-Desktop-Updater/" + CurrentVersion);
            var progress = new Progress<int>(p => { bar.Value = p; status.Text = $"下载{mode}  {p}%"; });
            var zip = await PortableUpdate.DownloadAsync(download, asset, work, progress, cancel.Token);
            status.Text = "正在校验并准备更新文件…";
            var plan = await Task.Run(() => PortableUpdate.Prepare(zip, app, work, asset.Incremental, rel.Tag.TrimStart('v'),
                Environment.GetCommandLineArgs().Skip(1).ToArray()), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            dialog.Close();
            if (MessageBox.Show(owner, "更新已校验。现在重启应用？当前未保存的录入内容会丢失。",
                "安装更新", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return true;
            PortableUpdate.Launch(plan);
            handedOff = true;
            if (owner is MainWindow main) main.PrepareSystemShutdown();
            Application.Current.Shutdown();
            return true;
        }
        catch (OperationCanceledException)
        {
            if (dialog.IsVisible) { dialog.Close(); MessageBox.Show(owner, "下载超时，可以稍后重试。", "软件更新"); }
            return true;
        }
        catch (Exception ex)
        {
            if (dialog.IsVisible) dialog.Close();
            if (!owner.IsLoaded) return true;
            if (asset.Incremental && rel.Full != null)
                return MessageBox.Show(owner, $"增量更新未应用：{ex.Message}\n\n是否改为下载完整程序包？",
                    "软件更新", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes;
            if (MessageBox.Show(owner, $"无法完成软件内更新：{ex.Message}\n\n是否打开手动下载页？",
                "软件更新", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                OpenReleasesPage(page);
            return true;
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            if (!handedOff) { try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { } }
        }
    }

    private static void OpenReleasesPage(string url)
    {
        try
        {
            // UseShellExecute=true：走系统默认浏览器，不需要额外依赖
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("打开浏览器失败：" + ex.Message +
                $"\n\n请手动访问：\nGitee：{GiteeReleasesPage}\nGitHub：{ReleasesPage}",
                "软件更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
