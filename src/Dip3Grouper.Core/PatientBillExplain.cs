using System.Globalization;
using System.Text;

namespace Dip3Grouper;

/// <summary>患者费用解释单的一行（通俗口径，不直接暴露内部审计用词）。</summary>
public sealed class BillExplainLine
{
    public int LineNo { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string QtyText { get; set; } = "";
    public string AmountText { get; set; } = "";
    /// <summary>医保 / 自付通俗说明</summary>
    public string PayText { get; set; } = "目录未收录，按本院口径";
    /// <summary>正常收费 / 请到窗口核实 / 需核对</summary>
    public string StatusText { get; set; } = "正常收费";
    public bool Warning { get; set; }
    public string Hint { get; set; } = "";
    public string Basis { get; set; } = "";
}

/// <summary>一次患者费用解释单。</summary>
public sealed class PatientBillExplainReport
{
    public string Patient { get; set; } = "";
    public string Dept { get; set; } = "";
    public string Date { get; set; } = "";
    public string LevelName { get; set; } = "三级";
    public List<BillExplainLine> Lines { get; set; } = new();
    public decimal TotalAmount { get; set; }
    public decimal WarningAmount { get; set; }
    public int WarningCount { get; set; }

    public string Summary => WarningCount == 0
        ? $"共 {Lines.Count} 项，合计 ¥{ComplianceChecker.Num(TotalAmount)}；未发现需到窗口核实的收费项。"
        : $"共 {Lines.Count} 项，合计 ¥{ComplianceChecker.Num(TotalAmount)}；其中 {WarningCount} 项需到收费窗口核实（涉及 ¥{ComplianceChecker.Num(WarningAmount)}）。";
}

/// <summary>
/// 患者费用解释单：把已通过 <see cref="ComplianceChecker.Check"/> 的收费明细，
/// 转成给患者看的通俗说明（每项医保/自付口径 + 哪些项目需到收费窗口核实 + 依据），
/// 并生成 A4 打印友好的 HTML（纯逻辑，不碰界面与网络）。
/// </summary>
public static class PatientBillExplain
{
    /// <param name="pay">可选：32 号支付目录（档案里的支付类别 / 先自付 / 不予支付 / 过渡期）</param>
    public static PatientBillExplainReport Build(ComplianceReport rep, DezhouPriceStore dz,
        string patient = "", string dept = "", string date = "", PayCatalogStore pay = null)
    {
        rep ??= new ComplianceReport();
        var outRep = new PatientBillExplainReport
        {
            Patient = string.IsNullOrWhiteSpace(patient) ? "（填写患者姓名）" : patient.Trim(),
            Dept = string.IsNullOrWhiteSpace(dept) ? "（填写科室）" : dept.Trim(),
            Date = string.IsNullOrWhiteSpace(date) ? DateTime.Now.ToString("yyyy-MM-dd") : date.Trim(),
            LevelName = rep.LevelName,
        };
        foreach (var row in rep.Rows)
        {
            var it = string.IsNullOrEmpty(row.Code) ? null : dz?.ByCode(row.Code);
            var warn = row.Tone == ComplianceChecker.ToneBad
                    || row.Tone == ComplianceChecker.ToneDeduct
                    || row.Tone == ComplianceChecker.ToneCheck;
            var line = new BillExplainLine
            {
                LineNo = row.LineNo,
                Name = row.Name,
                Code = row.Code,
                QtyText = row.QtyText,
                AmountText = row.AmountText,
                PayText = PayTextOf(it, row, pay),
                StatusText = warn ? "请到窗口核实" : "正常收费",
                Warning = warn,
                Hint = HintOf(row, warn, rep.LevelName),
                Basis = row.Basis ?? "",
            };
            outRep.Lines.Add(line);
            if (row.Amount.HasValue) outRep.TotalAmount += row.Amount.Value;
            if (warn)
            {
                outRep.WarningCount++;
                if (row.Amount.HasValue) outRep.WarningAmount += row.Amount.Value;
            }
        }
        outRep.TotalAmount = Math.Round(outRep.TotalAmount, 2);
        outRep.WarningAmount = Math.Round(outRep.WarningAmount, 2);
        return outRep;
    }

    private static string PayTextOf(DezhouPriceItem it, ComplianceRow row, PayCatalogStore pay = null)
    {
        // 32 号支付目录优先：甲乙类、先自付、不予支付、过渡期都是患者最关心的结论
        var p = it == null ? null : pay?.Find(it.Code);
        if (p != null)
        {
            if (!p.Covered)
                return p.Transition
                    ? "过渡期内医保支付，2027-12-31 后医保基金不予支付"
                    : "医保基金不予支付（全自费）";
            if (p.Capped) return $"医保限额支付（超出限额部分个人自付：{p.SelfPay}）";
            if (p.PayClass == "甲") return "医保甲类（不设个人先自付）";
            if (p.PayClass == "乙") return $"医保乙类（个人先自付：{p.SelfPay}）";
            return "医保支付（类别以结算系统为准）";
        }
        if (it == null && (row.Category == "药品" || row.Category == "中药饮片"))
            return DrugPayText(row);
        if (it == null)
            return row.Category == "基本物耗" || row.Category == "边界耗材"
                ? "耗材类（按院内采购价零差率或按政策执行）"
                : "目录未收录，按本院口径";
        var ins = (it.Insurance ?? "").Trim();
        var self = (it.SelfPay ?? "").Trim();
        var parts = new List<string>();
        if (ins.Length > 0) parts.Add("医保：" + ins);
        if (self.Length > 0) parts.Add("自付：" + self);
        return parts.Count > 0 ? string.Join(" · ", parts) : "医保类别以本院结算系统为准";
    }

    /// <summary>药品目录（33号）行 → 患者能听懂的一句话（据合规自查写好的 PayText 翻译）。</summary>
    private static string DrugPayText(ComplianceRow row)
    {
        var t = (row.PayText ?? "").Trim();
        if (t.StartsWith("甲类")) return "医保甲类（不设个人先自付）";
        if (t.StartsWith("乙类")) return "医保" + t;
        if (t == "基本医保不予支付") return "基本医保不予支付（商保创新药，自费或商保支付）";
        if (t == "单味不支付") return "中药饮片：单独使用统筹基金不予支付";
        if (t.StartsWith("过渡期")) return $"过渡期药品（{t}前按原标准支付）";
        if (t.StartsWith("饮片")) return "中药饮片（基金予以支付）";
        return t.Length > 0 ? t : "按药品目录口径";
    }

    private static string HintOf(ComplianceRow row, bool warn, string levelName)
    {
        if (!warn) return "";
        return row.Tone switch
        {
            ComplianceChecker.ToneBad => row.Verdict == "超标准收费"
                ? $"按{levelName}标准价应收 {row.StdText}，本项金额高于标准，请到收费窗口核实差额。"
                : "该项目属基本物耗或收费存在争议，请到收费窗口核实是否已包含在项目价内。",
            ComplianceChecker.ToneDeduct => "可另收，但对应主项目须同步减收，请到收费窗口核实是否已扣减。",
            _ => string.IsNullOrWhiteSpace(row.Title) ? "请到收费窗口核实。" : row.Title,
        };
    }

    /// <summary>生成 A4 打印友好的 HTML（内联样式、自动转义，可直接浏览器打印或另存 PDF）。</summary>
    public static string BuildHtml(PatientBillExplainReport rep)
    {
        rep ??= new PatientBillExplainReport();
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<title>患者费用解释单</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:'Microsoft YaHei',sans-serif;color:#1f2937;margin:0;padding:28px;background:#fff;font-size:13px;line-height:1.6}");
        sb.AppendLine(".page{max-width:860px;margin:0 auto}h1{font-size:22px;color:#1d4ed8;margin:0 0 6px;border-bottom:3px solid #1d4ed8;padding-bottom:10px}");
        sb.AppendLine(".meta{display:flex;gap:28px;flex-wrap:wrap;margin:14px 0 18px;color:#4b5563}");
        sb.AppendLine(".meta b{color:#111827}.summary{background:#eff6ff;border-left:4px solid #1d4ed8;padding:10px 14px;margin-bottom:16px;border-radius:4px}");
        sb.AppendLine(".warn{background:#fef2f2;border-left:4px solid #dc2626;padding:10px 14px;margin-bottom:16px;border-radius:4px;color:#991b1b}");
        sb.AppendLine("table{width:100%;border-collapse:collapse}th,td{border:1px solid #d1d5db;padding:7px 9px;text-align:left;vertical-align:top}");
        sb.AppendLine("th{background:#f3f4f6;font-weight:600;white-space:nowrap}tr.warn td{background:#fff7f7}");
        sb.AppendLine(".num{text-align:right;white-space:nowrap}.tag{display:inline-block;padding:1px 6px;border-radius:4px;font-size:11px;background:#dcfce7;color:#166534}");
        sb.AppendLine("tr.warn .tag{background:#fee2e2;color:#991b1b}.foot{margin-top:18px;color:#6b7280;font-size:11.5px;line-height:1.8}");
        sb.AppendLine("@media print{body{padding:0}.noprint{display:none}tr{page-break-inside:avoid}}");
        sb.AppendLine("</style></head><body><div class=\"page\">");
        sb.AppendLine("<div class=\"noprint\" style=\"text-align:right;margin-bottom:10px\"><button onclick=\"window.print()\" style=\"padding:7px 16px;background:#1d4ed8;color:#fff;border:0;border-radius:6px;cursor:pointer\">打印 / 另存 PDF</button></div>");
        sb.AppendLine("<h1>患者费用解释单</h1>");
        sb.AppendLine($"<div class=\"meta\"><span>患者：<b>{Esc(rep.Patient)}</b></span><span>科室：<b>{Esc(rep.Dept)}</b></span>"
                    + $"<span>日期：<b>{Esc(rep.Date)}</b></span><span>核对口径：<b>{Esc(rep.LevelName)}医院</b></span></div>");
        sb.AppendLine($"<div class=\"summary\">{Esc(rep.Summary)}</div>");
        if (rep.WarningCount > 0)
            sb.AppendLine($"<div class=\"warn\">以下 {rep.WarningCount} 项需到收费窗口进一步核实（涉及 ¥{ComplianceChecker.Num(rep.WarningAmount)}）。"
                        + "本单为收费依据说明，不构成最终结算结果；如确有重复或超标准收费，以医院退费处理为准。</div>");
        sb.AppendLine("<table><thead><tr><th>序号</th><th>收费项目</th><th>数量</th><th class=\"num\">金额</th>"
                    + "<th>医保 / 自付口径</th><th>核对结果</th><th>说明</th></tr></thead><tbody>");
        foreach (var l in rep.Lines)
        {
            sb.Append("<tr").Append(l.Warning ? " class=\"warn\"" : "").Append('>');
            sb.Append("<td>").Append(l.LineNo).Append("</td>");
            sb.Append("<td>").Append(Esc(l.Name));
            if (!string.IsNullOrEmpty(l.Code)) sb.Append("<br><span style=\"color:#6b7280;font-size:11px\">").Append(Esc(l.Code)).Append("</span>");
            sb.Append("</td><td>").Append(Esc(l.QtyText)).Append("</td>");
            sb.Append("<td class=\"num\">").Append(Esc(l.AmountText)).Append("</td>");
            sb.Append("<td>").Append(Esc(l.PayText)).Append("</td>");
            sb.Append("<td><span class=\"tag\">").Append(Esc(l.StatusText)).Append("</span></td>");
            sb.Append("<td>").Append(Esc(l.Hint)).Append("</td></tr>");
        }
        sb.AppendLine("</tbody></table>");
        sb.AppendLine("<div class=\"foot\">说明：① 本单依据德州市现行医疗服务价格项目、基本物耗/边界清单、本院物价目录、"
                    + "《德州市基本医疗保险、生育保险医疗服务项目支付目录》（德医保发〔2026〕32号）及《国家基本医疗保险、生育保险和工伤保险药品目录（2026年）》（德医保发〔2026〕33号）生成，"
                    + "仅用于帮助患者理解收费项目与医保口径；② 医保报销比例、起付线与自付金额以医保结算系统实际结算为准；"
                    + "③ 标注「请到窗口核实」的项目请持本单到收费窗口核对，涉及退费由收费窗口按流程办理。</div>");
        sb.AppendLine("</div></body></html>");
        return sb.ToString();
    }

    private static string Esc(string s)
        => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                    .Replace("\"", "&quot;").Replace("'", "&#39;");
}
