using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Dip3Grouper;

/// <summary>本机数据备份 · 包内一个文件的记录。</summary>
public sealed class LocalBackupEntry
{
    /// <summary>包内相对路径，如 data/settings.json</summary>
    public string RelPath { get; set; } = "";
    /// <summary>中文说明（界面显示）</summary>
    public string Label { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>是否属于本机私有配置（需用户在导入时勾选）</summary>
    public bool Private { get; set; }
}

/// <summary>本机数据备份 · 清单（包内 manifest.json）。</summary>
public sealed class LocalBackupManifest
{
    public string Generator { get; set; } = "Dip3Grouper";
    public int Version { get; set; } = 1;
    public string AppVersion { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string Machine { get; set; } = "";
    public List<LocalBackupEntry> Files { get; set; } = new();
}

/// <summary>本机数据备份 · 一个可备份 / 可还原文件的定义。</summary>
public sealed class LocalBackupSpec
{
    public string RelPath { get; init; }
    public string Label { get; init; }
    /// <summary>private=本机私有（设置 / 口令 / 收藏 / 历史 / 物耗维护 / AI 配置）；
    /// shared=与数据分发白名单重叠的业务数据（默认不进本机备份包，除非用户勾选）</summary>
    public bool Private { get; init; }
    /// <summary>是否默认选中</summary>
    public bool DefaultOn { get; init; }
}

public sealed class LocalBackupResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string FilePath { get; set; } = "";
    public int FileCount { get; set; }
    public long Bytes { get; set; }
    public LocalBackupManifest Manifest { get; set; }
}

/// <summary>本机数据备份 · 导入时的预览（未落盘，先看包里有什么、会不会覆盖）。</summary>
public sealed class LocalRestorePreview
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public LocalBackupManifest Manifest { get; set; }
    public List<LocalBackupEntry> Entries { get; set; } = new();
    /// <summary>导入前已自动备份到的目录（data/_backup/&lt;时间戳&gt;/）</summary>
    public string BackupDir { get; set; } = "";
    public List<string> Applied { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>
/// 本机数据备份与迁移：把「每台机器各自」的私有数据（设置 / 后台口令 / 主题 / 字号 / 收藏 /
/// 分组历史 / 物耗手工维护 / 物价 AI 配置）以及可勾选的业务数据打成一个 zip，拷到另一台机器
/// 导入即还原，效果等价于把绿色版整个目录搬过去，但不会碰程序本体的 exe / dll。
///
/// <para>与 <see cref="DataCatalog"/>（数据分发白名单：只下发业务数据、绝不带私有键）方向相反：
/// 本机数据包里**明确包含**私有键，因此导入前必须让用户看清清单并确认；
/// 导入时先走 <see cref="DataUpdateClient"/> 同一套「备份 → 原子替换」思路，把被覆盖的旧文件
/// 备份到 data/_backup/&lt;时间戳&gt;/，失败可回滚。</para>
/// </summary>
public static class LocalDataBackup
{
    public const string ManifestEntry = "manifest.json";
    public const string FilesPrefix = "files/";

    /// <summary>本机数据包可选的条目（顺序即界面显示顺序）。</summary>
    public static readonly IReadOnlyList<LocalBackupSpec> Specs = new[]
    {
        new LocalBackupSpec { RelPath = "data/settings.json", Label = "本机设置（软件名 / 主题 / 字号 / 后台口令 / 托盘）", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/dezhou-favorites.json", Label = "物价常用收藏", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/group-history.json", Label = "单条分组历史", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/wuhao.user.json", Label = "基本物耗本机手工维护", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/price-ai.json", Label = "物价解读 AI 本机配置（含模型地址与密钥）", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/quick-favorites.json", Label = "全局速查「我的常用」收藏", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/quick-history.json", Label = "全局速查「最近搜索」", Private = true, DefaultOn = true },
        new LocalBackupSpec { RelPath = "data/update-diff.json", Label = "数据更新差异摘要", Private = true, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/first-run-guide.json", Label = "首次上手引导标记", Private = true, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/notice-read.json", Label = "通知已读记录", Private = true, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/audit-log.json", Label = "操作审计日志", Private = true, DefaultOn = false },
        new LocalBackupSpec { RelPath = "config/dip3-config.json", Label = "病种库配置（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/lixiang.json", Label = "立项指南与解读（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/dezhou-price.json", Label = "德州物价（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/dezhou-pay.json", Label = "德州支付目录 32 号（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/drug-catalog.json", Label = "医保药品目录 33 号（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/drug-policy.json", Label = "药品目录政策要点 33 号（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/wuhao.json", Label = "基本物耗指引（业务数据）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/guifan.json", Label = "国家技术规范（业务数据，约 11 MB）", Private = false, DefaultOn = false },
        new LocalBackupSpec { RelPath = "data/zhijian.json", Label = "病理开具指引（业务数据）", Private = false, DefaultOn = false },
    };

    /// <summary>某个相对路径在本机的绝对路径。</summary>
    public static string LocalPath(string relPath)
        => Path.Combine(AppPaths.Root, relPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>列出可备份条目的本机现状（存在 / 大小 / 修改时间）。</summary>
    public static List<(LocalBackupSpec Spec, FileInfo File)> Inspect()
    {
        var list = new List<(LocalBackupSpec, FileInfo)>();
        foreach (var s in Specs)
        {
            var p = LocalPath(s.RelPath);
            list.Add((s, File.Exists(p) ? new FileInfo(p) : null));
        }
        return list;
    }

    /// <summary>
    /// 导出本机数据包。只打包 <paramref name="include"/> 里为 true 且本机存在的文件；
    /// 包内 manifest.json 记录每个文件的 SHA-256 与说明，导入时逐项校验。
    /// </summary>
    public static LocalBackupResult Export(string outFile, Func<LocalBackupSpec, bool> include = null,
        Action<int, string> progress = null)
    {
        var res = new LocalBackupResult { FilePath = outFile ?? "" };
        if (string.IsNullOrWhiteSpace(outFile))
        {
            res.Message = "未指定输出文件。";
            return res;
        }
        include ??= s => s.DefaultOn;

        var picked = Specs.Where(s => include(s) && File.Exists(LocalPath(s.RelPath))).ToList();
        if (picked.Count == 0)
        {
            res.Message = "没有可导出的本机数据（所选条目在本机都不存在）。";
            return res;
        }

        var dir = Path.GetDirectoryName(outFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var part = outFile + ".part";
        try { if (File.Exists(part)) File.Delete(part); } catch { }

        var manifest = new LocalBackupManifest
        {
            AppVersion = AppVersion.Current,
            CreatedAt = Js.Iso(),
            Machine = Environment.MachineName,
        };

        using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
        {
            for (var i = 0; i < picked.Count; i++)
            {
                var s = picked[i];
                var src = LocalPath(s.RelPath);
                var sha = DataCatalog.Sha256(src);
                var len = new FileInfo(src).Length;
                manifest.Files.Add(new LocalBackupEntry
                {
                    RelPath = s.RelPath, Label = s.Label, Size = len, Sha256 = sha ?? "", Private = s.Private,
                });
                zip.CreateEntryFromFile(src, FilesPrefix + s.RelPath, CompressionLevel.Optimal);
                progress?.Invoke(10 + i * 80 / picked.Count, $"正在打包 {s.Label}…");
            }
            var me = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal);
            using var ms = me.Open();
            var bytes = Encoding.UTF8.GetBytes(Js.ToJson(manifest));
            ms.Write(bytes, 0, bytes.Length);
        }

        if (File.Exists(outFile)) File.Delete(outFile);
        File.Move(part, outFile);
        res.Ok = true;
        res.FileCount = picked.Count;
        res.Bytes = new FileInfo(outFile).Length;
        res.Manifest = manifest;
        res.Message = $"已导出 {picked.Count} 个本机数据文件（{DataCatalog.SizeText(res.Bytes)}）";
        progress?.Invoke(100, "导出完成");
        AuditLog.Write(AuditAction.Export, "本机数据", $"导出本机数据包 {Path.GetFileName(outFile)}（{picked.Count} 个文件）");
        return res;
    }

    /// <summary>读取包内清单并校验每个条目（不改本机任何文件）。</summary>
    public static LocalRestorePreview InspectPackage(string zipFile)
    {
        var prev = new LocalRestorePreview();
        if (string.IsNullOrEmpty(zipFile) || !File.Exists(zipFile))
        {
            prev.Message = "数据包文件不存在。";
            return prev;
        }
        try
        {
            using var zip = ZipFile.OpenRead(zipFile);
            var me = zip.GetEntry(ManifestEntry);
            if (me == null)
            {
                prev.Message = "这不是本程序导出的本机数据包（缺少 manifest.json）。";
                return prev;
            }
            LocalBackupManifest man;
            using (var s = me.Open())
            using (var sr = new StreamReader(s, Encoding.UTF8))
                man = Js.FromJson<LocalBackupManifest>(sr.ReadToEnd());
            if (man?.Files == null || man.Files.Count == 0)
            {
                prev.Message = "数据包内清单为空或无法解析。";
                return prev;
            }
            prev.Manifest = man;
            prev.Entries = man.Files;
            prev.Ok = true;
            prev.Message = $"数据包创建于 {man.CreatedAt}，含 {man.Files.Count} 个文件";
            return prev;
        }
        catch (Exception ex)
        {
            prev.Message = "读取数据包失败：" + ex.Message;
            return prev;
        }
    }

    /// <summary>
    /// 导入本机数据包：校验 SHA-256 → 备份本机将被覆盖的同名文件到 data/_backup/&lt;时间戳&gt;/ →
    /// 逐个替换 → 记录审计。任一条目校验失败则整体放弃（本机数据零改动）。
    /// </summary>
    public static LocalRestorePreview Import(string zipFile, Func<LocalBackupEntry, bool> include = null,
        Action<int, string> progress = null)
    {
        var prev = new LocalRestorePreview();
        if (string.IsNullOrEmpty(zipFile) || !File.Exists(zipFile))
        {
            prev.Message = "数据包文件不存在。";
            return prev;
        }

        // 允许的相对路径 = Specs 里的（防路径穿越：只能还原白名单里的本机文件）
        var specByRel = Specs.ToDictionary(s => s.RelPath, StringComparer.OrdinalIgnoreCase);

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupDir = Path.Combine(DataUpdateClient.BackupRoot, stamp);
        for (var n = 1; Directory.Exists(backupDir); n++)
            backupDir = Path.Combine(DataUpdateClient.BackupRoot, stamp + "-" + n);

        try
        {
            using var zip = ZipFile.OpenRead(zipFile);
            var me = zip.GetEntry(ManifestEntry);
            if (me == null)
            {
                prev.Message = "这不是本程序导出的本机数据包（缺少 manifest.json）。";
                return prev;
            }
            LocalBackupManifest man;
            using (var s = me.Open())
            using (var sr = new StreamReader(s, Encoding.UTF8))
                man = Js.FromJson<LocalBackupManifest>(sr.ReadToEnd());
            if (man?.Files == null || man.Files.Count == 0)
            {
                prev.Message = "数据包内清单为空或无法解析。";
                return prev;
            }
            prev.Manifest = man;
            prev.Entries = man.Files;

            // ① 先全部校验 + 解到临时区；任何一条不对就放弃，不碰本机
            var staging = Path.Combine(Path.GetTempPath(), "dip3-localrestore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var staged = new List<(string Rel, string StagePath, LocalBackupEntry Entry)>();
            try
            {
                foreach (var e in man.Files)
                {
                    if (e == null || string.IsNullOrEmpty(e.RelPath)) continue;
                    if (!specByRel.ContainsKey(e.RelPath)) continue;            // 非本程序条目，忽略
                    if (include != null && !include(e)) continue;
                    var entry = zip.GetEntry(FilesPrefix + e.RelPath);
                    if (entry == null)
                    {
                        prev.Message = $"数据包缺少「{e.Label}」（{e.RelPath}），已放弃导入，本机数据未改动。";
                        return prev;
                    }
                    var sp = Path.Combine(staging, e.RelPath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(sp) ?? staging);
                    entry.ExtractToFile(sp, true);
                    var sha = DataCatalog.Sha256(sp);
                    if (!string.IsNullOrEmpty(e.Sha256) && !string.Equals(sha, e.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        prev.Message = $"「{e.Label}」校验失败（SHA-256 不一致），已放弃导入，本机数据未改动。";
                        return prev;
                    }
                    staged.Add((e.RelPath, sp, e));
                }

                if (staged.Count == 0)
                {
                    prev.Message = "没有可导入的条目（所选条目在包内不存在）。";
                    return prev;
                }

                // ② 备份本机将被覆盖的文件
                foreach (var (rel, _, _) in staged)
                {
                    var dst = LocalPath(rel);
                    if (!File.Exists(dst)) continue;
                    var bpath = Path.Combine(backupDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(bpath) ?? backupDir);
                    File.Copy(dst, bpath, true);
                }
                prev.BackupDir = Directory.Exists(backupDir) ? backupDir : "";

                // ③ 原子替换（先写同目录临时文件再 Move，避免半截文件）
                var i = 0;
                foreach (var (rel, sp, entry) in staged)
                {
                    var dst = LocalPath(rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? AppPaths.Root);
                    try
                    {
                        var tmp = dst + ".restore.tmp";
                        File.Copy(sp, tmp, true);
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(tmp, dst);
                        prev.Applied.Add(rel);
                        progress?.Invoke(30 + i * 60 / staged.Count, $"已导入 {entry.Label}…");
                    }
                    catch (Exception ex)
                    {
                        prev.Errors.Add($"{entry.Label}：{ex.Message}");
                    }
                    i++;
                }
            }
            finally
            {
                try { Directory.Delete(staging, true); } catch { }
            }

            prev.Ok = prev.Errors.Count == 0;
            prev.Message = prev.Ok
                ? $"已导入 {prev.Applied.Count} 个文件" + (prev.BackupDir.Length > 0 ? "（导入前的旧文件已备份到 data/_backup/）" : "")
                : $"导入完成 {prev.Applied.Count} 个，失败 {prev.Errors.Count} 个：" + string.Join("；", prev.Errors);
            AuditLog.Write(AuditAction.Update, "本机数据",
                $"导入本机数据包 {Path.GetFileName(zipFile)}（{prev.Applied.Count} 个文件）", prev.Ok,
                prev.Ok ? null : string.Join("；", prev.Errors));
            return prev;
        }
        catch (Exception ex)
        {
            prev.Message = "导入失败：" + ex.Message;
            return prev;
        }
    }

    /// <summary>导入后让当前进程的运行时状态与磁盘一致（设置 / 收藏 / 历史 / 物耗维护 / 物价 AI）。</summary>
    public static void ReloadAfterImport(AppState state)
    {
        try { SettingsStore.Reload(); } catch { }
        try { state?.DezhouFav.Load(); } catch { }
        try { state?.GroupHistory.UseFile(null); } catch { }
        try { state?.Wuhao.Reload(); } catch { }
        try { state?.ReloadAll(); } catch { }
    }
}
