using System.Globalization;
using System.Text;
using NPOI.SS.UserModel;

namespace Dip3Grouper;

/// <summary>
/// 收费合规自查 · Excel 批量导入与整改清单导出（纯逻辑，不碰界面）。
/// 导入：读首个工作表，自动识别「项目/名称/编码」「数量」「金额/实收/总价」「单价」列，
/// 规整成 <see cref="ComplianceChecker.ParseLines"/> 可解析的 Tab 分隔文本；支持只有单价时按数量×单价折算金额。
/// 导出：汇总 + 整改清单（违规/应减收/需核对，含依据原文与处理建议）+ 全量结果，三个工作表。
/// </summary>
public static class ComplianceExcel
{
    /// <summary>从 Excel 字节流读取收费明细，返回规范文本（每行：名称\t数量\t金额）。</summary>
    public static string ToLinesText(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return "";
        var wb = ExcelUtil.Open(bytes);
        var sh = wb.GetSheetAt(0);
        var aoa = ExcelUtil.ReadAoa(sh);
        return ToLinesText(aoa);
    }

    /// <summary>从二维数组（AOA）识别列并规整为明细文本，便于自检直接喂表。</summary>
    public static string ToLinesText(List<List<string>> aoa)
    {
        if (aoa == null || aoa.Count == 0) return "";
        var headIdx = FindHeader(aoa);
        int nameCol = 0, qtyCol = -1, amountCol = -1, priceCol = -1;
        if (headIdx >= 0)
        {
            var head = aoa[headIdx];
            for (var c = 0; c < head.Count; c++)
            {
                var h = (head[c] ?? "").Replace(" ", "").Replace("\u3000", "").Trim();
                if (h.Length == 0) continue;
                if (nameCol == 0 && (h.Contains("项目") || h.Contains("名称") || h.Contains("收费项") || h.Contains("编码")))
                    nameCol = c;
                if (qtyCol < 0 && (h.Contains("数量") || h.Contains("次数") || h.Contains("例数") || h.Contains("计费数")))
                    qtyCol = c;
                if (amountCol < 0 && (h.Contains("金额") || h.Contains("实收") || h.Contains("总价") || h.Contains("合计")))
                    amountCol = c;
                else if (amountCol < 0 && h.Contains("单价"))
                    priceCol = c;
            }
        }

        var sb = new StringBuilder();
        for (var r = headIdx + 1; r < aoa.Count; r++)
        {
            var row = aoa[r];
            if (row == null) continue;
            var name = Get(row, nameCol).Trim();
            if (name.Length == 0) name = FirstNonEmpty(row);
            if (name.Length == 0) continue;
            if (ComplianceChecker.IsHeaderLike(name)) continue;

            var qty = 1m;
            var qtyRaw = qtyCol >= 0 ? Get(row, qtyCol) : "";
            if (qtyRaw.Length > 0 && decimal.TryParse(qtyRaw.Replace(",", ""), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var q) && q > 0) qty = q;

            var amountRaw = amountCol >= 0 ? Get(row, amountCol) : "";
            var amount = ComplianceChecker.TryMoney(amountRaw, out var a) ? (decimal?)a : null;
            if (!amount.HasValue && priceCol >= 0 && ComplianceChecker.TryMoney(Get(row, priceCol), out var p))
                amount = Math.Round(p * qty, 2);

            sb.Append(name).Append('\t').Append(ComplianceChecker.Num(qty));
            if (amount.HasValue) sb.Append('\t').Append(ComplianceChecker.Num(amount.Value));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>定位表头行（前 8 行内有「项目/名称」且带「数量/金额/单价」）。找不到返回 -1。</summary>
    private static int FindHeader(List<List<string>> aoa)
    {
        var max = Math.Min(aoa.Count, 8);
        for (var r = 0; r < max; r++)
        {
            var line = string.Join(" ", aoa[r] ?? new List<string>()).Replace(" ", "").Replace("\u3000", "");
            var hasName = line.Contains("项目") || line.Contains("名称") || line.Contains("收费项") || line.Contains("编码");
            var hasNum = line.Contains("数量") || line.Contains("金额") || line.Contains("实收")
                      || line.Contains("单价") || line.Contains("总价") || line.Contains("合计");
            if (hasName && hasNum) return r;
        }
        return -1;
    }

    private static string Get(List<string> row, int col)
        => col >= 0 && col < row.Count ? (row[col] ?? "").Trim() : "";

    private static string FirstNonEmpty(List<string> row)
        => row.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim() ?? "";

    // ==================================================================
    // 导出整改清单
    // ==================================================================

    private static readonly object[] Head =
    {
        "行号", "判定", "分类", "项目名称", "项目编码", "数量", "实收金额", "标准金额",
        "涉嫌多收", "结论", "依据原文", "处理建议",
    };

    private static readonly int[] HeadWidths =
        { 8, 15, 12, 30, 18, 8, 12, 12, 12, 46, 60, 60 };

    /// <summary>生成整改清单工作簿：汇总 + 整改清单（仅问题行）+ 全量结果。</summary>
    public static byte[] BuildReport(ComplianceReport rep, string sourceName, string generatedAt)
    {
        rep ??= new ComplianceReport();
        var fix = rep.Rows.Where(r => r.Tone == ComplianceChecker.ToneBad
                                   || r.Tone == ComplianceChecker.ToneDeduct
                                   || r.Tone == ComplianceChecker.ToneCheck).ToList();

        var summarize = new List<List<object>>
        {
            new() { "收费合规自查 · 整改清单" },
            new() { "医院级别", rep.LevelName },
            new() { "明细来源", string.IsNullOrWhiteSpace(sourceName) ? "手工粘贴" : sourceName },
            new() { "生成时间", generatedAt ?? "" },
            new() { "检查条数", rep.Total },
            new() { "违规（不可另收/超标准）", rep.Bad },
            new() { "应减收", rep.Deduct },
            new() { "需核对", rep.Check },
            new() { "提示", rep.Info },
            new() { "通过", rep.Ok },
            new() { "涉嫌多收合计（元）", rep.Overcharge > 0 ? ComplianceChecker.Num(rep.Overcharge) : "0" },
            new() { "口径说明", "依据德州市现行物价标准与基本物耗/边界清单；本表为自查参考，最终以医院收费管理与医保结算口径为准。" },
        };

        var fixAoa = new List<List<object>> { Head.ToList() };
        if (fix.Count == 0)
            fixAoa.Add(new List<object> { "", "通过", "", "未发现违规、应减收或需核对项目" });
        else
            foreach (var r in fix) fixAoa.Add(RowToAoa(r));

        var allAoa = new List<List<object>> { Head.ToList() };
        foreach (var r in rep.Rows) allAoa.Add(RowToAoa(r));

        return ExcelUtil.BuildWorkbook(new[]
        {
            new ExcelUtil.SheetSpec { Name = "汇总", Aoa = summarize, ColWidths = new[] { 28, 68 } },
            new ExcelUtil.SheetSpec { Name = "整改清单", Aoa = fixAoa, ColWidths = HeadWidths },
            new ExcelUtil.SheetSpec { Name = "全量结果", Aoa = allAoa, ColWidths = HeadWidths },
        });
    }

    private static List<object> RowToAoa(ComplianceRow r) => new()
    {
        r.LineNo,
        r.Verdict,
        r.Category,
        r.Name,
        r.Code,
        r.QtyText,
        r.Amount.HasValue ? ComplianceChecker.Num(r.Amount.Value) : "",
        r.StdTotal.HasValue ? ComplianceChecker.Num(r.StdTotal.Value) : r.StdUnit.HasValue ? ComplianceChecker.Num(r.StdUnit.Value) : "",
        r.Over > 0 ? ComplianceChecker.Num(r.Over) : "",
        r.Title,
        r.Basis,
        r.Note,
    };
}
