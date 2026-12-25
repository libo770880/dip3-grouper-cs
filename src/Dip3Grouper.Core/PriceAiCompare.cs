using System.Text;

namespace Dip3Grouper;

/// <summary>
/// 物价解读 AI 的两种新场景（复用同一套 RAG 证据编号与回答排版）：
/// ① 多项目对比解读：一次把 2~4 条物价装成 [P1]..[Pn]，回答「能否同时收费 / 计价口径差异 / 冲突点」；
/// ② 合规自查整改说明：把违规 / 应减收 / 需核对行装成 [C1]..[Cn]，生成可直接下发科室的整改说明。
/// 纯装配逻辑，不碰界面与网络，自检可直接断言证据与提示词。
/// </summary>
public static class PriceAiCompare
{
    public const int MaxBasket = 4;
    public const int MaxComplianceEvidence = 20;

    /// <summary>组装多项目对比提问（至少 2 条、最多 <see cref="MaxBasket"/> 条）。</summary>
    public static PriceAiAsk BuildForCompare(AppState st, IReadOnlyList<DezhouPriceItem> items, PriceAiSettings cfg)
    {
        cfg = PriceAiSettingsStore.Normalize(cfg);
        if (st.Lixiang.State.Sections.Count == 0) st.Lixiang.Load();
        if (st.Dezhou.Items.Count == 0) st.Dezhou.Load();
        var region = cfg.Region;
        var hasLocal = PriceAiKnowledge.LocalPriceAvailable(region);
        var picked = (items ?? Array.Empty<DezhouPriceItem>())
            .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Name))
            .Take(MaxBasket).ToList();
        var all = new List<PriceAiEvidence>();
        var titles = new List<string>();
        for (var i = 0; i < picked.Count; i++)
        {
            var ev = PriceAiKnowledge.PriceEvidenceOf(picked[i]);
            ev.Tag = "P" + (i + 1);
            all.Add(ev);
            titles.Add($"{picked[i].Code} {picked[i].Name}");
        }
        var q = string.Join(" ", picked.Select(x => (x.Name ?? "").Trim()));
        var guides = picked.Count == 0 ? new List<PriceAiEvidence>()
            : PriceAiKnowledge.SearchGuides(st, q, Math.Min(4, Math.Max(1, cfg.TopK)));
        var jiedu = picked.Count == 0 ? new List<PriceAiEvidence>()
            : PriceAiKnowledge.SearchJiedu(st, q, Math.Min(3, Math.Max(1, cfg.JieduK)));
        for (var i = 0; i < guides.Count; i++) { guides[i].Tag = "G" + (i + 1); all.Add(guides[i]); }
        for (var i = 0; i < jiedu.Count; i++) { jiedu[i].Tag = "J" + (i + 1); all.Add(jiedu[i]); }

        var sb = new StringBuilder();
        sb.AppendLine("你是医院医保物价解读助手。下面是一次「多项目对比解读」，用户给出多条本地物价项目，");
        sb.AppendLine("请严格依据证据回答，不得引用证据之外的政策、文号、比例或金额；证据不足就明确说「本机检索未找到对应条文」。");
        sb.AppendLine($"地区口径：{region}。");
        if (!hasLocal) sb.AppendLine("本地落地价表未收录本地区，禁止报出任何金额。");
        sb.AppendLine("回答要求：简体中文、条目式、简洁可操作；每个结论后用 [P#]/[G#]/[J#] 标注引用编号；");
        sb.AppendLine("按「总览 / 逐项计价口径 / 能否同时收费与冲突点 / 收费与临床注意事项」分层；");
        sb.AppendLine("严禁输出英文思考、思维链、自我说明、「Evidence:」或把证据原文重新列一遍；只输出最终回答。");
        sb.AppendLine();
        sb.AppendLine("=== 证据 ===");
        foreach (var e in all)
        {
            sb.AppendLine($"[{e.Tag}] {e.Source} · {e.Title}");
            sb.AppendLine(e.Text);
            sb.AppendLine();
        }

        return new PriceAiAsk
        {
            Question = "对比解读：" + string.Join("、", titles),
            Region = region,
            Evidences = all,
            HasLocalPrice = hasLocal,
            GuideCount = guides.Count,
            JieduCount = jiedu.Count,
            PriceCount = picked.Count,
            SystemPrompt = sb.ToString(),
            UserPrompt =
                $"请对比以下 {picked.Count} 条物价项目：\n" +
                string.Join("\n", titles.Select((t, i) => $"  {i + 1}. {t}（证据 [P{i + 1}]）")) + "\n" +
                "① 各项目分别是什么、怎么计价、价格与医保/自付口径有何差异；\n" +
                "② 这些项目能否同时收费？是否存在主项与加收项、基本物耗扣减、重复收费或计价说明限制；\n" +
                "③ 临床开单与收费时最容易搞错的 1~2 个点。\n" +
                "只引用证据编号，证据里没有的金额不得编造；直接给最终中文回答，不要输出思考过程或英文自我说明。",
            Status = $"对比 {picked.Count} 条 · 指南 {guides.Count} / 解读 {jiedu.Count} · 地区 {region}"
                  + (hasLocal ? "" : "（本地价格表未收录，不报金额）"),
        };
    }

    /// <summary>把收费合规自查的问题行装配成整改说明证据（[C1]..[Cn]）。</summary>
    public static PriceAiAsk BuildForCompliance(ComplianceReport rep, PriceAiSettings cfg)
    {
        cfg = PriceAiSettingsStore.Normalize(cfg);
        rep ??= new ComplianceReport();
        var problems = rep.Rows
            .Where(r => r.Tone == ComplianceChecker.ToneBad
                     || r.Tone == ComplianceChecker.ToneDeduct
                     || r.Tone == ComplianceChecker.ToneCheck)
            .Take(MaxComplianceEvidence).ToList();
        var all = problems.Select((r, i) => new PriceAiEvidence
        {
            Tag = "C" + (i + 1),
            Kind = "compliance",
            Source = "收费合规自查 · " + r.Verdict,
            Title = $"第 {r.LineNo} 行 {r.Name}" + (string.IsNullOrEmpty(r.Code) ? "" : $"（{r.Code}）"),
            Text = $"判定：{r.Verdict}\n结论：{r.Title}\n依据：{(string.IsNullOrWhiteSpace(r.Basis) ? "—" : r.Basis)}\n"
                 + $"处理建议：{(string.IsNullOrWhiteSpace(r.Note) ? "—" : r.Note)}"
                 + (r.Over > 0 ? $"\n涉嫌多收金额：¥{ComplianceChecker.Num(r.Over)}" : ""),
        }).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("你是医院收费合规整改助手。下面是一次「收费合规自查」的结果，用户希望得到一份可直接下发科室的整改说明。");
        sb.AppendLine("严格依据 [C#] 证据写整改说明，不得编造证据之外的金额、条款、科室或责任人；没有问题行就如实说明未发现问题。");
        sb.AppendLine("回答要求：简体中文、条目式、简洁可操作；每条结论后用 [C#] 标注引用编号；");
        sb.AppendLine("按「总体情况 / 需立即整改 / 需核对与确认 / 改进建议」分层；");
        sb.AppendLine("严禁输出英文思考、思维链、自我说明、「Evidence:」或把证据原文重新列一遍；只输出最终回答。");
        sb.AppendLine();
        sb.AppendLine("=== 证据 ===");
        foreach (var e in all)
        {
            sb.AppendLine($"[{e.Tag}] {e.Source} · {e.Title}");
            sb.AppendLine(e.Text);
            sb.AppendLine();
        }

        return new PriceAiAsk
        {
            Question = $"根据收费合规自查结果写整改说明（{rep.LevelName} · 共 {rep.Total} 条）",
            Region = cfg.Region,
            Evidences = all,
            HasLocalPrice = false,
            SystemPrompt = sb.ToString(),
            UserPrompt =
                $"自查口径：{rep.LevelName}，共 {rep.Total} 条明细；违规 {rep.Bad} 条、应减收 {rep.Deduct} 条、"
                + $"需核对 {rep.Check} 条、提示 {rep.Info} 条、通过 {rep.Ok} 条，涉嫌多收合计 ¥{ComplianceChecker.Num(rep.Overcharge)}。\n"
                + "请写一份可直接下发科室的整改说明，按「总体情况 / 需立即整改 / 需核对与确认 / 改进建议」分层，"
                + "每条结论标注 [C#]，不得臆造证据之外的政策或金额；直接给最终中文回答，不要输出思考过程或英文自我说明。",
            Status = $"自查问题 {problems.Count} 条 · 地区 {cfg.Region}",
        };
    }
}
