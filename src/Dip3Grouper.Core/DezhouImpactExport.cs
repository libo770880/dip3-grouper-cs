using System.Globalization;

namespace Dip3Grouper;

/// <summary>物价变更「本院受影响清单」的一行（按本院级别与变更类型算）。</summary>
public sealed class DezhouImpactRow
{
    public string NewCode { get; set; } = "";
    public string NewName { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "";
    public string LevelName { get; set; } = "三级";
    public string NewPrice { get; set; } = "";
    public string OldCode { get; set; } = "";
    public string OldName { get; set; } = "";
    public string OldPrice { get; set; } = "";
    public double? Delta { get; set; }
    public double? Ratio { get; set; }
    /// <summary>涨价 / 降价 / 纯新增 / 仅作废对照 / 持平</summary>
    public string ChangeType { get; set; } = "";
    /// <summary>落地文号</summary>
    public string Doc { get; set; } = "";

    public string DeltaText => Delta.HasValue ? DeltaTextOf(Delta.Value) : "";
    public string RatioText => Ratio.HasValue ? Ratio.Value.ToString("0.##", CultureInfo.InvariantCulture) + "%" : "";
    public static string DeltaTextOf(double d) => (d > 0 ? "+" : "") + d.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>
/// 物价变更「本院受影响清单」：从现行项目 ↔ 旧版物价的比对结果里，
/// 按本院适用级别（三级/二级/一级）与变更类型（涨价/降价/纯新增/仅作废对照）筛出真正需要下发科室的条目，
/// 并导出「通知摘要 + 受影响清单 + 按类别汇总」三张表（纯逻辑，不碰界面）。
/// </summary>
public static class DezhouImpactExport
{
    public const string ChangeAll = "changed";
    public const string ChangeUp = "up";
    public const string ChangeDown = "down";
    public const string ChangeNew = "new";
    public const string ChangeCancel = "cancel";
    public const string ChangeFlat = "flat";

    public static string ChangeLabel(string change) => change switch
    {
        ChangeUp => "涨价",
        ChangeDown => "降价",
        ChangeNew => "纯新增",
        ChangeCancel => "仅作废对照",
        ChangeFlat => "持平",
        _ => "全部变化",
    };

    /// <summary>按级别与变更类型筛选受影响条目（按类别、新编码排序）。</summary>
    public static List<DezhouImpactRow> Filter(DezhouPriceStore dz, string level, string change,
        string category = "", string keyword = "")
    {
        level = NormalizeLevel(level);
        change = string.IsNullOrWhiteSpace(change) ? ChangeAll : change.Trim();
        var rows = new List<DezhouImpactRow>();
        if (dz == null) return rows;
        var cat = (category ?? "").Trim();
        var kw = (keyword ?? "").Trim();

        foreach (var r in dz.CompareRows())
        {
            if (cat.Length > 0 && !string.Equals((r.Category ?? "").Trim(), cat, StringComparison.Ordinal)) continue;
            if (kw.Length > 0 && !DezhouPriceStore.CompareMatches(r, "", kw, "")) continue;

            double? delta = DeltaOf(r, level);
            double? ratio = RatioOf(r, level);
            string type;
            if (r.OldSource == "none") type = "纯新增";
            else if (r.OldSource == "cancel") type = "仅作废对照";
            else if (delta is > 0) type = "涨价";
            else if (delta is < 0) type = "降价";
            else type = "持平";

            if (!MatchChange(type, change)) continue;
            var item = dz.ByCode(r.NewCode);
            rows.Add(new DezhouImpactRow
            {
                NewCode = r.NewCode,
                NewName = r.NewName,
                Category = r.Category,
                Kind = r.NewKind == "add" ? "加收项" : r.NewKind == "ext" ? "扩展项" : "主项目",
                LevelName = LevelNameOf(level),
                NewPrice = PriceOf(r, level, true),
                OldCode = r.OldCode ?? "",
                OldName = r.OldName ?? "",
                OldPrice = PriceOf(r, level, false),
                Delta = delta,
                Ratio = ratio,
                ChangeType = type,
                Doc = item?.Doc ?? "",
            });
        }
        rows.Sort((a, b) =>
        {
            var c = string.CompareOrdinal(a.Category ?? "", b.Category ?? "");
            return c != 0 ? c : string.CompareOrdinal(a.NewCode, b.NewCode);
        });
        return rows;
    }

    private static bool MatchChange(string type, string change) => change switch
    {
        ChangeUp => type == "涨价",
        ChangeDown => type == "降价",
        ChangeNew => type == "纯新增",
        ChangeCancel => type == "仅作废对照",
        ChangeFlat => type == "持平",
        _ => type != "持平",   // changed：涨价 + 降价 + 纯新增 + 仅作废对照
    };

    private static string NormalizeLevel(string level)
        => level == "2" || level == "1" ? level : "3";

    public static string LevelNameOf(string level) => level switch
    {
        "1" => "一级", "2" => "二级", _ => "三级",
    };

    private static double? DeltaOf(DezhouDraftCompareRow r, string level) => level switch
    {
        "2" => r.Delta2, "1" => r.Delta1, _ => r.Delta3,
    };

    private static double? RatioOf(DezhouDraftCompareRow r, string level) => level switch
    {
        "2" => r.Ratio2, "1" => r.Ratio1, _ => r.Ratio3,
    };

    private static string PriceOf(DezhouDraftCompareRow r, string level, bool isNew) => level switch
    {
        "2" => (isNew ? r.NewPrice2 : r.OldPrice2) ?? "",
        "1" => (isNew ? r.NewPrice1 : r.OldPrice1) ?? "",
        _ => (isNew ? r.NewPrice3 : r.OldPrice3) ?? "",
    };

    // ==================================================================
    // 导出工作簿
    // ==================================================================

    private static readonly object[] Head =
    {
        "新项目编码", "新项目名称", "类别", "性质", "本院级别", "本院适用价",
        "旧项目编码", "旧项目名称", "旧价", "差额（新−旧）", "涨幅%",
        "变更类型", "落地文号", "科室通知备注",
    };

    private static readonly int[] HeadWidths =
        { 130, 210, 100, 62, 70, 90, 110, 180, 84, 110, 84, 90, 130, 220 };

    /// <summary>生成「本院受影响清单」工作簿：通知摘要 + 受影响清单 + 按类别汇总。</summary>
    public static byte[] Build(IReadOnlyList<DezhouImpactRow> rows, string level, string change,
        string hospital, string dept, string generatedAt)
    {
        rows ??= Array.Empty<DezhouImpactRow>();
        level = NormalizeLevel(level);
        var up = rows.Count(r => r.ChangeType == "涨价");
        var down = rows.Count(r => r.ChangeType == "降价");
        var fresh = rows.Count(r => r.ChangeType == "纯新增");
        var cancel = rows.Count(r => r.ChangeType == "仅作废对照");
        var flat = rows.Count(r => r.ChangeType == "持平");
        var advice = rows.Count == 0
            ? "当前筛选条件下无受影响项目，无需下发科室通知。"
            : $"本次共 {rows.Count} 条受影响项目（涨价 {up} / 降价 {down} / 纯新增 {fresh} / 仅作废对照 {cancel}）。"
              + "请各相关科室核对本院收费目录与价格维护，按落地文号执行；差额与涨幅按本院适用级别计算，最终以医保结算口径为准。";

        var summary = new List<List<object>>
        {
            new() { "物价变更 · 本院受影响清单" },
            new() { "医院", string.IsNullOrWhiteSpace(hospital) ? "本院" : hospital.Trim() },
            new() { "科室", string.IsNullOrWhiteSpace(dept) ? "全部科室" : dept.Trim() },
            new() { "本院适用级别", LevelNameOf(level) },
            new() { "变更范围", ChangeLabel(change) },
            new() { "生成时间", generatedAt ?? "" },
            new() { "受影响合计", rows.Count },
            new() { "涨价", up },
            new() { "降价", down },
            new() { "纯新增", fresh },
            new() { "仅作废对照", cancel },
            new() { "持平", flat },
            new() { "科室通知口径", advice },
        };

        var aoa = new List<List<object>> { Head.ToList() };
        foreach (var r in rows)
            aoa.Add(new List<object>
            {
                r.NewCode, r.NewName, r.Category, r.Kind, r.LevelName, r.NewPrice,
                r.OldCode, r.OldName, r.OldPrice, r.DeltaText, r.RatioText,
                r.ChangeType, r.Doc, "",
            });
        if (rows.Count == 0)
            aoa.Add(new List<object> { "", "当前筛选条件下无受影响项目", "", "", "", "", "", "", "", "", "", "", "", "" });

        var catMap = new Dictionary<string, List<DezhouImpactRow>>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var k = string.IsNullOrWhiteSpace(r.Category) ? "（未分类）" : r.Category.Trim();
            if (!catMap.TryGetValue(k, out var l)) catMap[k] = l = new List<DezhouImpactRow>();
            l.Add(r);
        }
        var byCat = new List<List<object>>
        {
            new List<object> { "类别", "受影响", "涨价", "降价", "纯新增", "仅作废对照" },
        };
        foreach (var kv in catMap.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var l = kv.Value;
            byCat.Add(new List<object>
            {
                kv.Key, l.Count,
                l.Count(x => x.ChangeType == "涨价"), l.Count(x => x.ChangeType == "降价"),
                l.Count(x => x.ChangeType == "纯新增"), l.Count(x => x.ChangeType == "仅作废对照"),
            });
        }

        return ExcelUtil.BuildWorkbook(new[]
        {
            new ExcelUtil.SheetSpec { Name = "通知摘要", Aoa = summary, ColWidths = new[] { 22, 86 } },
            new ExcelUtil.SheetSpec { Name = "受影响清单", Aoa = aoa, ColWidths = ExcelUtil.WidthsFromPixels(HeadWidths) },
            new ExcelUtil.SheetSpec { Name = "按类别汇总", Aoa = byCat, ColWidths = new[] { 30, 12, 12, 12, 12, 16 } },
        });
    }
}
