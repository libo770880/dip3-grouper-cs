using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dip3Grouper;

/// <summary>
/// 缺失业务数据的「官方仓库补全」。
///
/// <para><b>为什么需要它：</b>v1.5.18 及更早的更新器只认程序文件 —— 老客户端用增量包升级时，
/// 包里新增的业务数据（<c>dezhou-pay.json</c> / <c>drug-catalog.json</c> / <c>drug-policy.json</c>）
/// 进不了本机 <c>data\</c>，升级后「医保药品」「物价支付列」会是空的。新版本启动后静默查一次：
/// <b>只补本机缺失</b>的白名单数据文件，已有文件一律不覆盖，设置 / 收藏 / 审计 / 物价 AI 配置永不触碰。</para>
///
/// <para><b>来源与校验：</b>Gitee 仓库 contents 接口（主，base64 包装，1 MB 以上的
/// <c>drug-catalog.json</c> 也能取；Gitee raw 对该文件返回 451）→ GitHub 仓库 contents 接口（备一，
/// base64 包装，<c>raw.githubusercontent.com</c> 在部分网络不可达时仍可用）→ GitHub 仓库 raw（备二）。
/// 每个文件都要对上仓库 <c>SHA256SUMS</c> 里的哈希与字节数（条目名即相对路径，
/// 如 <c>data/drug-catalog.json</c>）才落盘；对不上就拒收。</para>
/// </summary>
public static class DataSeedClient
{
    /// <summary>Gitee 仓库 contents API 前缀（主源；返回 JSON + base64 content，1 MB 以上文件也能取）</summary>
    public const string GiteeContents = "https://gitee.com/api/v5/repos/libo1233212/dip3-grouper-cs/contents/";

    /// <summary>GitHub 仓库 contents API 前缀（备源一；同为 JSON + base64 content）</summary>
    public const string GitHubContents = "https://api.github.com/repos/libo770880/dip3-grouper-cs/contents/";

    /// <summary>GitHub 仓库 raw 前缀（备源二）</summary>
    public const string GitHubRaw = "https://raw.githubusercontent.com/libo770880/dip3-grouper-cs/main/";

    public const string GitHubSumsUrl = GitHubRaw + "SHA256SUMS";
    public const string GitHubSumsApiUrl = GitHubContents + "SHA256SUMS?ref=main";
    public const string GiteeSumsUrl = "https://gitee.com/libo1233212/dip3-grouper-cs/raw/master/SHA256SUMS";

    /// <summary>该地址返回的是 contents API 的 JSON（而不是文件原始字节）</summary>
    public static bool IsContentsApi(string url)
        => url.StartsWith(GiteeContents, StringComparison.Ordinal) ||
           url.StartsWith(GitHubContents, StringComparison.Ordinal);

    /// <summary>本机缺失（不存在或为空文件）的可分发数据文件</summary>
    public static List<DataFileSpec> Missing()
    {
        var list = new List<DataFileSpec>();
        foreach (var spec in DataCatalog.Specs)
        {
            var path = DataCatalog.LocalPath(spec);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) list.Add(spec);
        }
        return list;
    }

    /// <summary>
    /// 32 号目录早期按 PDF 字符坐标拆行留下的错乱文本特征（v1.5.21 已按平铺原文重建）。
    /// 命中这些特征说明本机是旧版数据，可按官方仓库重拉修正（覆盖前自动备份）。
    /// </summary>
    private static readonly string[] KnownCorruptMarkers =
    {
        "收费液疗程内复诊", "其他的不可以5元5", "医院医院", "三级医院元"
    };

    /// <summary>含已知折行错乱文本、需要按官方仓库修正的白名单数据文件</summary>
    public static List<DataFileSpec> Corrupted()
    {
        var list = new List<DataFileSpec>();
        foreach (var spec in DataCatalog.Specs)
        {
            var path = DataCatalog.LocalPath(spec);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) continue;
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch { continue; }
            foreach (var marker in KnownCorruptMarkers)
                if (text.Contains(marker, StringComparison.Ordinal))
                {
                    list.Add(spec);
                    break;
                }
        }
        return list;
    }

    /// <summary>需要处理的文件：缺失（补）+ 已知错乱（修正），去重</summary>
    public static List<DataFileSpec> NeedsRepair()
        => Missing().Concat(Corrupted())
            .GroupBy(s => s.RelPath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).ToList();

    /// <summary>某个数据文件的下载地址（先 Gitee contents API，再 GitHub contents API，末 GitHub raw）</summary>
    public static IEnumerable<string> Sources(string relPath)
    {
        yield return GiteeContents + relPath + "?ref=master";
        yield return GitHubContents + relPath + "?ref=main";
        yield return GitHubRaw + relPath;
    }

    /// <summary>
    /// 把 contents 接口（Gitee / GitHub）返回的 JSON（<c>{encoding:"base64", content:"..."}</c>）
    /// 解成文件字节；格式不对不是文件都返回 null。
    /// </summary>
    public static byte[] TryDecodeGiteeContent(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.String) return null;
            if (doc.RootElement.TryGetProperty("type", out var type) && type.GetString() != "file") return null;
            if (doc.RootElement.TryGetProperty("encoding", out var enc) &&
                !string.Equals(enc.GetString(), "base64", StringComparison.OrdinalIgnoreCase)) return null;
            var raw = new StringBuilder();
            foreach (var ch in c.GetString()!)
                if (!char.IsWhiteSpace(ch)) raw.Append(ch);
            return raw.Length == 0 ? null : Convert.FromBase64String(raw.ToString());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>内容 SHA-256 是否与校验清单一致（期望值必须是 64 位十六进制）</summary>
    public static bool ShaMatches(byte[] bytes, string expected)
        => bytes is { Length: > 0 } && expected is { Length: 64 } &&
           Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>合并三个源的校验清单（任一源尚未同步新条目或暂时不可达时，另一源仍可补齐）</summary>
    private static async Task<Dictionary<string, PortableUpdate.Checksum>> FetchSumsAsync(HttpClient http, CancellationToken ct)
    {
        var merged = new Dictionary<string, PortableUpdate.Checksum>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in new[] { GiteeSumsUrl, GitHubSumsUrl, GitHubSumsApiUrl })
        {
            try
            {
                using var resp = await http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) continue;
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (IsContentsApi(url))
                {
                    var rawBytes = TryDecodeGiteeContent(body);
                    if (rawBytes == null) continue;
                    body = Encoding.UTF8.GetString(rawBytes);
                }
                foreach (var kv in PortableUpdate.ParseChecksums(body))
                    merged.TryAdd(kv.Key, kv.Value);
            }
            catch
            {
                // 换下一个源
            }
        }
        return merged.Count > 0 ? merged : null;
    }

    /// <summary>
    /// 补全本机缺失、并修正已知折行错乱的业务数据文件。
    /// 什么都不需要处理时直接返回（不发任何网络请求）；已有正常文件一律不覆盖，
    /// 私有设置与 AI 配置永不触碰。完成后由调用方触发 <c>AppState.ReloadAll()</c>。
    /// </summary>
    public static async Task<DataApplyResult> EnsureMissingAsync(Action<int, string> progress = null,
        CancellationToken ct = default)
    {
        var result = new DataApplyResult();
        var missing = NeedsRepair();
        if (missing.Count == 0)
        {
            result.Ok = true;
            result.Message = "业务数据文件齐全，无需补全或修正。";
            return result;
        }

        var temp = Path.Combine(Path.GetTempPath(), "dip3-seed-" + Guid.NewGuid().ToString("N"));
        try
        {
            progress?.Invoke(2, "正在获取官方校验清单…");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Dip3Grouper-Desktop/" + AppVersion.Current);

            var sums = await FetchSumsAsync(http, ct);
            if (sums == null)
            {
                result.Message = "无法获取官方校验清单（SHA256SUMS），未做补全，可稍后重试。";
                return result;
            }

            Directory.CreateDirectory(temp);
            var staged = new List<(DataFileSpec Spec, string Path)>();
            for (var i = 0; i < missing.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var spec = missing[i];
                progress?.Invoke(5 + i * 70 / missing.Count, $"正在补全/修正 {spec.Label}（{i + 1}/{missing.Count}）…");

                if (!sums.TryGetValue(spec.RelPath, out var sum) || sum.Sha256 is not { Length: 64 })
                {
                    result.Failed.Add(spec.Label + "（校验清单无此文件条目）");
                    continue;
                }

                byte[] bytes = null;
                string last = null;
                foreach (var url in Sources(spec.RelPath))
                {
                    try
                    {
                        using var resp = await http.GetAsync(url, ct);
                        if (!resp.IsSuccessStatusCode) { last = "HTTP " + (int)resp.StatusCode; continue; }
                        var body = await resp.Content.ReadAsByteArrayAsync(ct);
                        var data = IsContentsApi(url)
                            ? TryDecodeGiteeContent(Encoding.UTF8.GetString(body))
                            : body;
                        if (ShaMatches(data, sum.Sha256) && data.Length == sum.Size)
                        {
                            bytes = data;
                            break;
                        }
                        last = data == null ? "返回内容无法解析" : "SHA-256 与校验清单不一致";
                    }
                    catch (Exception e)
                    {
                        last = DataUpdateClient.Friendly(e);
                    }
                }

                if (bytes == null)
                {
                    result.Failed.Add(spec.Label + "（下载失败：" + (last ?? "未知错误") + "）");
                    continue;
                }

                var path = Path.Combine(temp, spec.Name);
                await File.WriteAllBytesAsync(path, bytes, ct);
                staged.Add((spec, path));
            }

            if (staged.Count == 0)
            {
                result.Ok = false;
                result.Message = "补全失败：" + string.Join("；", result.Failed);
                return result;
            }

            progress?.Invoke(85, "正在写入缺失的数据文件…");
            var outcome = DataUpdateClient.Install(staged, null);
            result.Applied = outcome.Applied;
            result.Failed.AddRange(outcome.Failed);
            result.BackupDir = outcome.BackupDir;
            result.Ok = result.Failed.Count == 0;
            result.Message = result.Ok
                ? $"已从官方仓库补全/修正 {result.Applied.Count} 个数据文件（旧文件已备份）。"
                : $"补全/修正 {result.Applied.Count} 个，失败 {result.Failed.Count} 个：" + string.Join("；", result.Failed);
            AuditLog.Write(AuditAction.Update, "数据",
                $"补全/修正数据文件 {result.Applied.Count} 个（官方仓库）",
                result.Ok, result.Ok ? null : string.Join("；", result.Failed));
            progress?.Invoke(100, "补全/修正完成");
            return result;
        }
        catch (Exception e)
        {
            result.Ok = false;
            result.Message = "补全失败：" + e.Message;
            return result;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* 尽力而为 */ }
        }
    }
}
