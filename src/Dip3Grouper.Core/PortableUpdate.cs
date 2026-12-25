using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dip3Grouper;

/// <summary>Program-only updates for the self-contained Windows desktop package.</summary>
public static class PortableUpdate
{
    public sealed record Asset(string Name, string Url, long Size, string Digest, bool Incremental);
    public sealed record FileHash(string Path, string Sha256);
    public sealed record Plan(string App, string Work, string[] Files, string[] RestartArgs);

    /// <summary>默认 GitHub 源（兼容旧调用与测试）。</summary>
    public static Asset Select(JsonElement release, string current, string target, string architecture)
        => Select(release, current, target, architecture,
            "https://github.com/libo770880/dip3-grouper-cs/releases");

    /// <summary>
    /// 从 Release 的 assets 里挑选「匹配当前版本的差量包」，没有则退到完整包。
    /// <paramref name="releasesPage"/> 是该 Release 所属仓库的 releases 页，用于校验下载 URL
    /// 必须来自本仓库（Gitee / GitHub 都支持），防止被塞进恶意下载地址。
    /// </summary>
    public static Asset Select(JsonElement release, string current, string target, string architecture,
        string releasesPage)
    {
        if (!release.TryGetProperty("assets", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        if (!PlainVersion(current) || !PlainVersion(target) || architecture is not ("x64" or "x86")) return null;
        var delta = $"DIP3-Desktop-delta-v{current}-to-v{target}-{architecture}.zip";
        var full = $"DIP3-Desktop-v{target}-{architecture}.zip";
        var expectedPrefix = (releasesPage ?? "").TrimEnd('/') + "/download/v" + target + "/";
        Asset Read(string name, bool incremental)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var n) || n.GetString() != name ||
                    !item.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) || bytes <= 0 ||
                    bytes > 512L * 1024 * 1024 ||
                    !item.TryGetProperty("digest", out var hash) || hash.GetString() is not string digest ||
                    !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 ||
                    !digest[7..].All(Uri.IsHexDigit) ||
                    !item.TryGetProperty("browser_download_url", out var address) || address.GetString() is not string url)
                    continue;
                // 下载 URL 必须来自本仓库（Gitee 或 GitHub）的该版本 Release 目录
                if (!url.StartsWith(expectedPrefix, StringComparison.Ordinal) ||
                    !url.EndsWith("/" + name, StringComparison.Ordinal)) continue;
                return new Asset(name, url, bytes, digest[7..], incremental);
            }
            return null;
        }
        var fallback = Read(full, false);
        var patch = Read(delta, true);
        return patch != null && (fallback == null || patch.Size < fallback.Size) ? patch : fallback;
    }

    /// <summary>SHA256SUMS 条目：文件字节数 + 小写 SHA-256（Gitee 附件接口不返回校验值，由仓库内 SHA256SUMS 提供）。</summary>
    public sealed record Checksum(long Size, string Sha256);

    /// <summary>解析仓库 SHA256SUMS：每行「SHA-256(64位十六进制)  字节数  文件名」，空白分隔；空行、# 注释、非法行忽略。</summary>
    public static Dictionary<string, Checksum> ParseChecksums(string text)
    {
        var map = new Dictionary<string, Checksum>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return map;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            var hash = parts[0];
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) continue;
            if (!long.TryParse(parts[1], out var size) || size <= 0 || size > 512L * 1024 * 1024) continue;
            var name = string.Join(" ", parts.Skip(2));
            map[name] = new Checksum(size, hash.ToLowerInvariant());
        }
        return map;
    }

    /// <summary>
    /// 从 Release 资产里挑选增量包/整包，大小与 SHA-256 取自 <paramref name="checksums"/>（SHA256SUMS），
    /// 而不是资产自带的 digest 字段 —— Gitee 附件接口只返回 name + browser_download_url。
    /// 下载 URL 仍限定必须是本仓库该版本 Release 目录（Gitee / GitHub 同规则）。
    /// </summary>
    public static Asset SelectAttested(JsonElement release, string current, string target, string architecture,
        string releasesPage, IReadOnlyDictionary<string, Checksum> checksums)
    {
        if (checksums == null || !release.TryGetProperty("assets", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        if (!PlainVersion(current) || !PlainVersion(target) || architecture is not ("x64" or "x86")) return null;
        var delta = $"DIP3-Desktop-delta-v{current}-to-v{target}-{architecture}.zip";
        var full = $"DIP3-Desktop-v{target}-{architecture}.zip";
        var expectedPrefix = (releasesPage ?? "").TrimEnd('/') + "/download/v" + target + "/";
        Asset Read(string name, bool incremental)
        {
            if (!checksums.TryGetValue(name, out var sum)) return null;
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var n) || n.GetString() != name) continue;
                if (!item.TryGetProperty("browser_download_url", out var address) || address.GetString() is not string url) continue;
                if (!url.StartsWith(expectedPrefix, StringComparison.Ordinal) ||
                    !url.EndsWith("/" + name, StringComparison.Ordinal)) continue;
                return new Asset(name, url, sum.Size, sum.Sha256, incremental);
            }
            return null;
        }
        var fallback = Read(full, false);
        var patch = Read(delta, true);
        return patch != null && (fallback == null || patch.Size < fallback.Size) ? patch : fallback;
    }

    private static bool PlainVersion(string value) => value != null && value.Split('.') is { Length: 3 } parts &&
        parts.All(p => p.Length is > 0 and < 9 && p.All(char.IsAsciiDigit));

    public static async Task<string> DownloadAsync(HttpClient http, Asset asset, string work,
        IProgress<int> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        var file = Path.Combine(work, "download.zip");
        using var response = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var output = File.Create(file);
        byte[] buffer = new byte[128 * 1024];
        long read = 0;
        int last = -1;
        for (int n; (n = await input.ReadAsync(buffer, ct)) != 0;)
        {
            read += n;
            if (read > asset.Size) throw new InvalidDataException("更新包大小不符。");
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            var current = (int)(100 * read / asset.Size);
            if (current != last) { progress?.Report(current); last = current; }
        }
        if (read != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包校验失败，未修改本机程序。");
        return file;
    }

    // Allow only program files in the root or the published satellite directory.
    internal static bool ProgramFile(string path)
    {
        var parts = path.Split('/');
        if (parts.Length != 1 && (parts.Length != 2 || parts[0] != "zh-Hans")) return false;
        var name = parts[^1];
        if (name.Length == 0 || name.StartsWith('.') || name.EndsWith('.') ||
            !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return false;
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3]))
            return false;
        return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
               name == AppUpdateClient.MainExeName;
    }

    /// <summary>
    /// 可随更新包下发的**业务数据文件**：只认 <see cref="DataCatalog.Specs"/> 白名单里的相对路径
    /// （<c>data/xxx.json</c>、<c>config/dip3-config.json</c>）。
    /// <para>本机私有文件（<c>settings.json</c>、收藏、审计日志、<c>price-ai.json</c> 的 AI 接口配置等）
    /// 不在白名单内 —— 更新包永远带不进、也改不了它们。</para>
    /// </summary>
    public static bool DataFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        foreach (var spec in DataCatalog.Specs)
            if (string.Equals(spec.RelPath, path, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>更新包允许落盘的条目：程序文件 / zh-Hans 卫星程序集，或白名单业务数据文件。</summary>
    public static bool UpdateFile(string path) => ProgramFile(path) || DataFile(path);

    public static Plan Prepare(string zipPath, string app, string work, bool incremental, string target, string[] restartArgs)
    {
        var stage = Path.Combine(work, "stage");
        Directory.CreateDirectory(stage);
        using var zip = ZipFile.OpenRead(zipPath);
        var prefix = incremental ? "" : "DIP3-Desktop-x64/";
        if (!incremental && !zip.Entries.Any(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)))
            prefix = zip.Entries.Any(e => e.FullName.StartsWith("DIP3-Desktop-x86/", StringComparison.Ordinal)) ? "DIP3-Desktop-x86/" : "";
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        FileHash[] baseFiles = null;
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("更新包目录结构不正确。");
            var path = entry.FullName[prefix.Length..];
            if (incremental && path == "DIP3-delta-manifest.json")
            {
                using var reader = new StreamReader(entry.Open());
                baseFiles = JsonSerializer.Deserialize<FileHash[]>(reader.ReadToEnd());
                continue;
            }
            if (!UpdateFile(path))
            {
                // 整包里有 data/_backup、临时文件等杂项，按老规矩忽略；增量包只允许程序文件与白名单数据。
                if (incremental) throw new InvalidDataException("增量包包含不在白名单内的文件。");
                continue;
            }
            if (!files.Add(path) || files.Count > 2000 || (total += entry.Length) > 750L * 1024 * 1024)
                throw new InvalidDataException("更新包包含重复文件或超过大小限制。");
            var dest = Path.Combine(stage, path);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest);
        }
        if (incremental)
        {
            if (baseFiles is not { Length: > 0 } || baseFiles.Length > 2000 ||
                baseFiles.Any(f => f == null || !ProgramFile(f.Path) || f.Sha256?.Length != 64 || !f.Sha256.All(Uri.IsHexDigit)) ||
                baseFiles.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != baseFiles.Length ||
                !baseFiles.Any(f => f.Path == AppUpdateClient.MainExeName) ||
                !baseFiles.Any(f => f.Path == "Dip3Grouper.Desktop.dll"))
                throw new InvalidDataException("增量包缺少有效的基础版本清单。");
            foreach (var file in baseFiles)
            {
                var existing = Path.Combine(app, file.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(existing))
                    throw new InvalidDataException("当前程序文件与增量包要求的基础版本不一致，请使用完整更新包。");
                using var stream = File.OpenRead(existing);
                if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("当前程序文件与增量包要求的基础版本不一致，请使用完整更新包。");
            }
        }
        var coreExe = Path.Combine(stage, AppUpdateClient.MainExeName);
        if (!files.Contains(AppUpdateClient.MainExeName) || !files.Contains("Dip3Grouper.Desktop.dll") ||
            FileVersionInfo.GetVersionInfo(coreExe).ProductVersion?.Split('+')[0] != target)
            throw new InvalidDataException("更新包内程序版本与发布版本不一致。");
        if (!incremental && !files.Contains("hostfxr.dll"))
            throw new InvalidDataException("整包缺少自带运行时。");
        return new Plan(Path.GetFullPath(app), Path.GetFullPath(work), files.Order(StringComparer.OrdinalIgnoreCase).ToArray(), restartArgs);
    }

    public static void Launch(Plan plan)
    {
        var scriptPath = Path.Combine(plan.Work, "apply.ps1");
        var planPath = Path.Combine(plan.Work, "plan.json");
        File.WriteAllText(planPath, JsonSerializer.Serialize(plan));
        using var script = typeof(PortableUpdate).Assembly.GetManifestResourceStream("Dip3.PortableUpdate.ps1")
            ?? throw new InvalidOperationException("更新组件缺失。");
        using (var file = File.Create(scriptPath)) script.CopyTo(file);
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(shell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
            scriptPath, planPath, Environment.ProcessId.ToString() })
            start.ArgumentList.Add(arg);
        using var helper = Process.Start(start) ?? throw new InvalidOperationException("无法启动更新组件。");
    }
}
