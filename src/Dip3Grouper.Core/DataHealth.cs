using System.Text.Json;

namespace Dip3Grouper;

/// <summary>数据体检 · 一个检查项的结果。</summary>
public sealed class HealthCheck
{
    public string Label { get; set; } = "";
    /// <summary>ok / warn / bad / info</summary>
    public string Status { get; set; } = "ok";
    public string Detail { get; set; } = "";
    /// <summary>提示 / 修复建议（有则显示在详情下方）</summary>
    public string Hint { get; set; } = "";
    public string StatusText => Status switch { "bad" => "异常", "warn" => "提醒", "info" => "提示", _ => "正常" };
    public bool IsBad => Status == "bad";
    public bool IsWarn => Status == "warn";
    public bool IsInfo => Status == "info";
    public bool IsOk => Status == "ok";
}

/// <summary>数据体检 · 一次体检的结果。</summary>
public sealed class DataHealthReport
{
    public List<HealthCheck> Checks { get; set; } = new();
    public int Bad => Checks.Count(c => c.Status == "bad");
    public int Warn => Checks.Count(c => c.Status == "warn");
    public int Info => Checks.Count(c => c.Status == "info");
    public int Ok => Checks.Count(c => c.Status == "ok");
    public string Summary => Bad == 0 && Warn == 0
        ? $"共 {Checks.Count} 项检查，全部正常"
        : $"共 {Checks.Count} 项检查：异常 {Bad} · 提醒 {Warn} · 提示 {Info}";
}

/// <summary>
/// 数据体检（只读）：把本机 data / config 各文件的完整性、版本新鲜度、本机私有数据状态集中看一遍。
/// 不修改任何文件；导入、更新前先体检能提前发现「缺文件 / JSON 损坏 / 数据过期 / 备份堆积」。
/// 纯函数式，桌面端后台「数据体检」页与自检共用。
/// </summary>
public static class DataHealth
{
    public const string Ok = "ok";
    public const string Warn = "warn";
    public const string Bad = "bad";
    public const string Info = "info";

    /// <summary>体检全部数据文件与运行状态。</summary>
    public static DataHealthReport Run(AppState state = null)
    {
        var r = new DataHealthReport();
        var root = AppPaths.Root;

        // ① 业务数据文件：逐项看存在 / 可解析 / 条数
        CheckDiseaseConfig(r, root);
        CheckLixiang(r, state);
        CheckDezhou(r, state);
        CheckPay(r);
        CheckDrug(r);
        CheckGuifan(r);
        CheckWuhao(r, state);
        CheckZhijian(r, state);
        CheckMappingZonghe(r);

        // ② 数据新鲜度：关键文件最近多久没更新
        CheckFreshness(r, root);

        // ③ 本机私有数据：有没有、大不大、备份目录是不是越堆越多
        CheckPrivate(r, root);

        // ④ 备份与可用空间
        CheckBackup(r, root);
        CheckDisk(r, root);

        return r;
    }

    // ---------------- 各数据文件 ----------------

    private static void CheckDiseaseConfig(DataHealthReport r, string root)
    {
        var path = Path.Combine(root, "config", "dip3-config.json");
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck { Label = "病种库配置 dip3-config.json", Status = Bad, Detail = "文件不存在（config/dip3-config.json）", Hint = "运行一次数据更新 / 在线更新，或在「病种库管理」重新导入。" });
            return;
        }
        try
        {
            var cfg = Js.ReadJsonFile<Dip3Config>(path);
            var total = (cfg?.Xianqi?.Count ?? 0) + (cfg?.Bingxiang?.Count ?? 0) + (cfg?.Jichu?.Count ?? 0)
                      + (cfg?.Jiceng?.Count ?? 0) + (cfg?.FzShaoshang?.Count ?? 0) + (cfg?.FzZhongliu?.Count ?? 0);
            if (cfg == null || total == 0)
                r.Checks.Add(new HealthCheck { Label = "病种库配置 dip3-config.json", Status = Bad, Detail = "JSON 能读但没有任何病种条目" });
            else
                r.Checks.Add(new HealthCheck
                {
                    Label = "病种库配置 dip3-config.json", Status = Ok,
                    Detail = $"{total:N0} 条病种（先期 {cfg.Xianqi.Count} / 并项 {cfg.Bingxiang.Count} / 基础 {cfg.Jichu.Count} / 基层 {cfg.Jiceng.Count}）· {SizeText(new FileInfo(path).Length)}",
                });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "病种库配置 dip3-config.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message, Hint = "文件可能被写坏，用备份还原或重新导入。" });
        }
    }

    private static void CheckLixiang(DataHealthReport r, AppState state)
    {
        var path = AppPaths.LixiangFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck { Label = "立项指南 lixiang.json", Status = Bad, Detail = "文件不存在", Hint = "在「立项指南」页或数据更新中恢复。" });
            return;
        }
        try
        {
            var lx = state?.Lixiang ?? new LixiangStore();
            if (state == null) lx.Load();
            var rows = lx.State?.Sections?.Values.Sum(s => s.Rows?.Count ?? 0) ?? 0;
            var jd = lx.State?.Jiedu?.List?.Count ?? 0;
            r.Checks.Add(new HealthCheck
            {
                Label = "立项指南 lixiang.json", Status = rows > 0 ? Ok : Bad,
                Detail = rows > 0
                    ? $"{lx.State.Sections.Count} 类指南 · {rows:N0} 条项目 · {jd} 条解读辅导 · {SizeText(new FileInfo(path).Length)}"
                    : "没有解析到任何立项指南区段",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "立项指南 lixiang.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message, Hint = "用备份还原或重新导入。" });
        }
    }

    private static void CheckDezhou(DataHealthReport r, AppState state)
    {
        var path = AppPaths.DezhouFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck { Label = "德州物价 dezhou-price.json", Status = Bad, Detail = "文件不存在", Hint = "在「德州物价」页或数据更新中恢复。" });
            return;
        }
        try
        {
            var file = Js.ReadJsonFile<DezhouPriceFile>(path);
            var items = file?.Items ?? new List<DezhouPriceItem>();
            var noPrice = items.Count(i => i.Kind == "main" && string.IsNullOrWhiteSpace(i.Price3) && string.IsNullOrWhiteSpace(i.Price2) && string.IsNullOrWhiteSpace(i.Price1));
            if (items.Count == 0)
                r.Checks.Add(new HealthCheck { Label = "德州物价 dezhou-price.json", Status = Bad, Detail = "没有解析到任何物价项目" });
            else
                r.Checks.Add(new HealthCheck
                {
                    Label = "德州物价 dezhou-price.json", Status = Ok,
                    Detail = $"{items.Count:N0} 条（主项 {items.Count(i => i.Kind == "main")} / 加收 {items.Count(i => i.Kind == "add")} / 扩展 {items.Count(i => i.Kind == "ext")}）· 作废对照 {file.Cancels?.Count ?? 0} · 旧版 {file.Legacy?.Count ?? 0} · {SizeText(new FileInfo(path).Length)}"
                             + (noPrice > 0 ? $" · 其中 {noPrice} 条主项未设价" : ""),
                });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "德州物价 dezhou-price.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message, Hint = "用备份还原或重新导入。" });
        }
    }

    /// <summary>德州支付目录（32 号）：与物价库双轨，缺文件只提醒不报错（旧版本数据包可能没有）。</summary>
    private static void CheckPay(DataHealthReport r)
    {
        var path = AppPaths.DezhouPayFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck
            {
                Label = "德州支付目录 dezhou-pay.json（32号）", Status = Info,
                Detail = "文件不存在（医保支付口径不可用，其他页面不受影响）", Hint = "在「数据体检 → 补全 / 修正数据」拉取（启动时也会自动补全/修正），或从备份还原。",
            });
            return;
        }
        try
        {
            var f = Js.ReadJsonFile<PayCatalogFile>(path);
            var items = f?.Items ?? new List<PayCatalogItem>();
            if (items.Count == 0)
            {
                r.Checks.Add(new HealthCheck { Label = "德州支付目录 dezhou-pay.json（32号）", Status = Warn, Detail = "没有解析到任何支付目录条目" });
                return;
            }
            r.Checks.Add(new HealthCheck
            {
                Label = "德州支付目录 dezhou-pay.json（32号）", Status = Ok,
                Detail = $"{items.Count:N0} 条 · 医保支付 {items.Count(i => i.Covered):N0} / 不予支付 {items.Count(i => !i.Covered):N0}"
                         + $" · 甲类 {items.Count(i => i.PayClass == "甲"):N0} / 乙类 {items.Count(i => i.PayClass == "乙"):N0}"
                         + $" · 限额 {items.Count(i => i.Capped):N0} · 过渡期 {items.Count(i => i.Transition):N0} · {SizeText(new FileInfo(path).Length)}",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "德州支付目录 dezhou-pay.json（32号）", Status = Bad, Detail = "JSON 解析失败：" + ex.Message, Hint = "用备份还原或重新导入。" });
        }
    }

    /// <summary>医保药品目录（33 号）：品种 + 饮片 + 商保创新药 + 过渡期。</summary>
    private static void CheckDrug(DataHealthReport r)
    {
        var path = AppPaths.DrugCatalogFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck
            {
                Label = "医保药品目录 drug-catalog.json（33号）", Status = Info,
                Detail = "文件不存在（「医保药品」页为空，其他页面不受影响）", Hint = "在「数据体检 → 补全 / 修正数据」拉取（启动时也会自动补全/修正），或从备份还原。",
            });
            return;
        }
        try
        {
            var f = Js.ReadJsonFile<DrugCatalogFile>(path);
            var items = f?.Items ?? new List<DrugItem>();
            if (items.Count == 0)
            {
                r.Checks.Add(new HealthCheck { Label = "医保药品目录 drug-catalog.json（33号）", Status = Warn, Detail = "没有解析到任何药品品种" });
                return;
            }
            var dec = f?.Decoctions ?? new List<DrugDecoction>();
            r.Checks.Add(new HealthCheck
            {
                Label = "医保药品目录 drug-catalog.json（33号）", Status = Ok,
                Detail = $"{items.Count:N0} 个品种 · 甲类 {items.Count(i => i.PayClass == "甲"):N0} / 乙类 {items.Count(i => i.PayClass == "乙"):N0}"
                         + $" · 饮片 {dec.Count:N0}（□ 单味不付 {dec.Count(d => d.SingleNoPay):N0}）"
                         + $" · 商保创新药 {f?.Commercial?.Count ?? 0} · 过渡期药 {f?.Transition?.Count ?? 0} · {SizeText(new FileInfo(path).Length)}",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "医保药品目录 drug-catalog.json（33号）", Status = Bad, Detail = "JSON 解析失败：" + ex.Message, Hint = "用备份还原或重新导入。" });
        }
    }

    private static void CheckGuifan(DataHealthReport r)
    {
        var path = AppPaths.GuifanFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck { Label = "国家技术规范 guifan.json", Status = Warn, Detail = "文件不存在（该页首次使用会加载，缺失时页面为空）", Hint = "用数据更新恢复。" });
            return;
        }
        try
        {
            var f = Js.ReadJsonFile<GuifanFile>(path);
            var n = f?.Items?.Count ?? 0;
            r.Checks.Add(new HealthCheck
            {
                Label = "国家技术规范 guifan.json", Status = n > 0 ? Ok : Warn,
                Detail = $"{n:N0} 条 · {SizeText(new FileInfo(path).Length)}",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "国家技术规范 guifan.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message });
        }
    }

    private static void CheckWuhao(DataHealthReport r, AppState state)
    {
        var path = AppPaths.WuhaoFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck { Label = "基本物耗指引 wuhao.json", Status = Bad, Detail = "文件不存在", Hint = "用数据更新恢复。" });
            return;
        }
        try
        {
            var f = Js.ReadJsonFile<WuhaoFile>(path);
            var n = f?.Items?.Count ?? 0;
            var e = f?.Edges?.Count ?? 0;
            var s = f?.Sources?.Count ?? 0;
            var broken = f?.Items?.Count(i => string.IsNullOrWhiteSpace(i.Name)) ?? 0;
            var status = n > 0 && s > 0 && broken == 0 ? Ok : Warn;
            r.Checks.Add(new HealthCheck
            {
                Label = "基本物耗指引 wuhao.json", Status = status,
                Detail = $"{n} 条物耗 · {e} 条边界判断 · {s} 类条款" + (broken > 0 ? $" · {broken} 条缺名称" : "") + $" · {SizeText(new FileInfo(path).Length)}",
                Hint = broken > 0 ? "有物耗条目缺名称，判定可能失准；用数据更新恢复，或到「基本物耗指引」手工维护页修正。" : "",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "基本物耗指引 wuhao.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message });
        }
    }

    private static void CheckZhijian(DataHealthReport r, AppState state)
    {
        var path = AppPaths.ZhijianFile;
        if (!File.Exists(path))
        {
            r.Checks.Add(new HealthCheck { Label = "病理开具指引 zhijian.json", Status = Warn, Detail = "文件不存在", Hint = "用数据更新恢复。" });
            return;
        }
        try
        {
            var f = Js.ReadJsonFile<ZhijianFile>(path);
            var entries = f?.Systems?.Sum(s => s.Items?.Count ?? 0) ?? 0;
            var lv = f?.Levels?.Count ?? 0;
            r.Checks.Add(new HealthCheck
            {
                Label = "病理开具指引 zhijian.json", Status = entries > 0 && lv >= 2 ? Ok : Warn,
                Detail = $"{f?.Systems?.Count ?? 0} 个系统 · {entries} 条档位 · {lv} 个价格档（{string.Join("/", f?.Levels?.Select(x => x.Name) ?? new List<string>())}）",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "病理开具指引 zhijian.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message });
        }
    }

    private static void CheckMappingZonghe(DataHealthReport r)
    {
        try
        {
            var map = Js.ReadJsonFile<MappingFile>(AppPaths.MappingFile);
            var n = map?.Rows?.Count ?? 0;
            r.Checks.Add(new HealthCheck
            {
                Label = "医保编码映射 mappings.json", Status = n > 0 ? Ok : Warn,
                Detail = n > 0 ? $"{n:N0} 条映射 · {SizeText(new FileInfo(AppPaths.MappingFile).Length)}" : "没有映射数据（启用诊断映射转换时会为空）",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "医保编码映射 mappings.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message });
        }
        try
        {
            var z = Js.ReadJsonFile<ZongheFile>(AppPaths.ZongheFile);
            var n = z?.Rows?.Count ?? 0;
            r.Checks.Add(new HealthCheck
            {
                Label = "综合病组规则 zonghe.json", Status = Ok,
                Detail = n > 0 ? $"{n} 条追加规则" : "无追加规则（仅用内置规则）",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "综合病组规则 zonghe.json", Status = Bad, Detail = "JSON 解析失败：" + ex.Message });
        }
    }

    // ---------------- 新鲜度 / 私有数据 / 备份 / 磁盘 ----------------

    private static void CheckFreshness(DataHealthReport r, string root)
    {
        // 业务数据里最近一次改动的时间：太久没更新说明数据源可能没同步
        DateTime newest = DateTime.MinValue;
        var newestLabel = "";
        foreach (var rel in new[] { "config/dip3-config.json", "data/lixiang.json", "data/dezhou-price.json", "data/guifan.json", "data/wuhao.json", "data/zhijian.json" })
        {
            var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(p)) continue;
            var t = File.GetLastWriteTime(p);
            if (t > newest) { newest = t; newestLabel = rel; }
        }
        if (newest == DateTime.MinValue) return;
        var days = (DateTime.Now - newest).TotalDays;
        if (days > 180)
            r.Checks.Add(new HealthCheck
            {
                Label = "数据新鲜度", Status = Warn,
                Detail = $"业务数据最近一次更新在 {days:0} 天前（{newestLabel}，{newest:yyyy-MM-dd}）",
                Hint = "如物价 / 立项指南有正式发文，请到「数据更新」检查或到对应页更新。",
            });
        else
            r.Checks.Add(new HealthCheck
            {
                Label = "数据新鲜度", Status = Ok,
                Detail = $"最近更新 {days:0} 天前（{newest:yyyy-MM-dd}，{newestLabel}）",
            });
    }

    private static void CheckPrivate(DataHealthReport r, string root)
    {
        var settings = Path.Combine(root, "data", "settings.json");
        if (File.Exists(settings))
        {
            try
            {
                var s = Js.ReadJsonFile<AppSettings>(settings);
                var pwdDefault = SettingsStore.IsDefaultPassword;
                r.Checks.Add(new HealthCheck
                {
                    Label = "本机设置 settings.json", Status = Ok,
                    Detail = $"主题 {s?.Theme ?? "-"} · 后台账号 {s?.AdminUser ?? "-"} · " +
                             (pwdDefault ? "口令仍是出厂默认（admin / admin123）" : "口令已自定义")
                             + $" · 缩放 {((s?.UiScale ?? 1.0) * 100):0}%",
                    Hint = pwdDefault ? "建议在「系统设置」改掉默认口令。" : "",
                });
            }
            catch (Exception ex)
            {
                r.Checks.Add(new HealthCheck { Label = "本机设置 settings.json", Status = Bad, Detail = "解析失败：" + ex.Message });
            }
        }
        else
        {
            r.Checks.Add(new HealthCheck { Label = "本机设置 settings.json", Status = Info, Detail = "尚无本机设置（首次运行会按默认值重建）" });
        }

        // 本机私有维护：物耗手工维护 / 物价 AI 配置 / 收藏 / 分组历史
        var parts = new List<string>();
        if (File.Exists(AppPaths.WuhaoUserFile)) parts.Add("物耗手工维护 " + SumItems(AppPaths.WuhaoUserFile));
        if (File.Exists(AppPaths.PriceAiFile)) parts.Add("物价 AI 已配置");
        if (File.Exists(AppPaths.DezhouFavFile)) parts.Add("物价收藏 " + CountTopLevel(AppPaths.DezhouFavFile, "items") + " 条");
        if (File.Exists(AppPaths.GroupHistoryFile)) parts.Add("分组历史 " + CountTopLevel(AppPaths.GroupHistoryFile, "items") + " 条");
        r.Checks.Add(new HealthCheck
        {
            Label = "本机私有数据", Status = Info,
            Detail = parts.Count == 0 ? "暂无本机维护数据" : string.Join(" · ", parts),
            Hint = "这些只在本机生效、不参与数据分发；换电脑时请用上方「导出本机数据包」迁移。",
        });
    }

    private static string SumItems(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var n = 0;
            foreach (var k in new[] { "items", "edges", "deletedItems", "deletedEdges" })
                if (doc.RootElement.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array) n += a.GetArrayLength();
            return n + " 项";
        }
        catch { return "（损坏）"; }
    }

    private static string CountTopLevel(string path, string arrayKey)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty(arrayKey, out var a) && a.ValueKind == JsonValueKind.Array)
                return a.GetArrayLength().ToString();
        }
        catch { }
        return "0";
    }

    private static void CheckBackup(DataHealthReport r, string root)
    {
        var bak = Path.Combine(root, "data", "_backup");
        if (!Directory.Exists(bak))
        {
            r.Checks.Add(new HealthCheck { Label = "数据备份目录 data/_backup", Status = Info, Detail = "还没有备份（数据更新前的旧文件会备份到这里）" });
            return;
        }
        try
        {
            var files = Directory.GetFiles(bak, "*", SearchOption.AllDirectories);
            long bytes = 0;
            long oldest = long.MaxValue;
            foreach (var f in files)
            {
                var fi = new FileInfo(f);
                bytes += fi.Length;
                if (fi.LastWriteTime.Ticks < oldest) oldest = fi.LastWriteTime.Ticks;
            }
            var n = Directory.GetDirectories(bak).Length + 1;
            var status = bytes > 200L * 1024 * 1024 ? Warn : Info;
            r.Checks.Add(new HealthCheck
            {
                Label = "数据备份目录 data/_backup", Status = status,
                Detail = $"{files.Length} 个文件 · {SizeText(bytes)}" + (files.Length > 0 ? $" · 最早 {new DateTime(oldest):yyyy-MM-dd}" : ""),
                Hint = status == Warn ? "备份累计已超过 200 MB，可在「数据更新 → 备份与回滚」里清理旧备份点。" : "",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "数据备份目录 data/_backup", Status = Warn, Detail = "无法统计：" + ex.Message });
        }
    }

    private static void CheckDisk(DataHealthReport r, string root)
    {
        try
        {
            var drive = Path.GetPathRoot(Path.GetFullPath(root));
            if (string.IsNullOrEmpty(drive)) return;
            var d = new DriveInfo(drive);
            var freeGb = d.AvailableFreeSpace / 1024.0 / 1024 / 1024;
            var status = freeGb < 1 ? Bad : freeGb < 5 ? Warn : Ok;
            r.Checks.Add(new HealthCheck
            {
                Label = "磁盘剩余空间", Status = status,
                Detail = $"{drive} 剩余 {freeGb:0.0} GB（共 {d.TotalSize / 1024.0 / 1024 / 1024:0.0} GB）",
                Hint = freeGb < 5 ? "剩余空间偏小，导出备份/更新包可能失败。" : "",
            });
        }
        catch (Exception ex)
        {
            r.Checks.Add(new HealthCheck { Label = "磁盘剩余空间", Status = Info, Detail = "无法获取：" + ex.Message });
        }
    }

    private static string SizeText(long bytes)
        => bytes < 1024 ? bytes + " B" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.0") + " KB" : (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
}
