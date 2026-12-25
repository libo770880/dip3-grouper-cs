using System.Globalization;
using System.Text.RegularExpressions;

namespace Dip3Grouper;

/// <summary>收费合规自查 · 一条被解析出来的收费明细。</summary>
public sealed class ComplianceLine
{
    /// <summary>原文本中的物理行号（从 1 起）</summary>
    public int LineNo { get; set; }
    public string Raw { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Qty { get; set; } = 1;
    /// <summary>该行合计金额；未填写时为 null（只判项目合规、不核价）</summary>
    public decimal? Amount { get; set; }
}

/// <summary>收费合规自查 · 一行对应的结论。</summary>
public sealed class ComplianceRow
{
    public int LineNo { get; set; }
    public string Raw { get; set; } = "";
    /// <summary>对上的目录名称；未识别时是输入原文</summary>
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public decimal? Qty { get; set; }
    /// <summary>填写的合计金额</summary>
    public decimal? Amount { get; set; }
    /// <summary>标准单价（物价项目为该级别价，病理明细为单价）</summary>
    public decimal? StdUnit { get; set; }
    /// <summary>标准合计 / 标准明细金额</summary>
    public decimal? StdTotal { get; set; }
    /// <summary>涉嫌多收金额（超标准差额 / 基本物耗已收费金额）</summary>
    public decimal Over { get; set; }

    /// <summary>bad=违规 · deduct=可另收但须减收 · check=需核对 · info=提示 · ok=通过</summary>
    public string Tone { get; set; } = ComplianceChecker.ToneInfo;
    /// <summary>短标签（表格里的小徽章）</summary>
    public string Verdict { get; set; } = "";
    /// <summary>一句话结论</summary>
    public string Title { get; set; } = "";
    /// <summary>依据原文（条款 / 目录字段）</summary>
    public string Basis { get; set; } = "";
    /// <summary>补充说明与建议</summary>
    public string Note { get; set; } = "";
    /// <summary>分类：基本物耗 / 边界耗材 / 物价项目 / 加收项 / 扩展项 / 未识别 / 病理 / 药品</summary>
    public string Category { get; set; } = "";

    /// <summary>
    /// 医保口径摘要（列表「项目」名下第二行的小字）：
    /// 32 号支付目录「甲类 / 乙类 · 先自付 … / 不予支付」，33 号药品目录「乙类 职工5% 居民20% · 双通道」。
    /// </summary>
    public string PayText { get; set; } = "";
    public bool HasPayText => !string.IsNullOrEmpty(PayText);

    // ---- 表格展示文本（DataGrid 直接绑定） ----
    public string QtyText => Qty.HasValue ? ComplianceChecker.Num(Qty.Value) : "";
    public string AmountText => Amount.HasValue ? ComplianceChecker.Num(Amount.Value) : "—";
    public string StdText => StdTotal.HasValue ? "¥" + ComplianceChecker.Num(StdTotal.Value)
                           : StdUnit.HasValue ? "¥" + ComplianceChecker.Num(StdUnit.Value) : "—";
    public bool HasCode => !string.IsNullOrEmpty(Code);
    public bool IsBad => Tone == ComplianceChecker.ToneBad;
    public bool IsDeduct => Tone == ComplianceChecker.ToneDeduct;
    public bool IsCheck => Tone == ComplianceChecker.ToneCheck;
    public bool IsOk => Tone == ComplianceChecker.ToneOk;
    public bool IsInfo => Tone == ComplianceChecker.ToneInfo;
}

/// <summary>收费合规自查 · 一次自查的汇总结果。</summary>
public sealed class ComplianceReport
{
    public List<ComplianceRow> Rows { get; set; } = new();
    public string Level { get; set; } = "3";
    public string LevelName { get; set; } = "三级";

    public int Total => Rows.Count;
    public int Bad => Rows.Count(r => r.Tone == ComplianceChecker.ToneBad);
    public int Deduct => Rows.Count(r => r.Tone == ComplianceChecker.ToneDeduct);
    public int Check => Rows.Count(r => r.Tone == ComplianceChecker.ToneCheck);
    public int Info => Rows.Count(r => r.Tone == ComplianceChecker.ToneInfo);
    public int Ok => Rows.Count(r => r.Tone == ComplianceChecker.ToneOk);
    /// <summary>涉嫌多收合计（仅统计违规行）</summary>
    public decimal Overcharge => Rows.Where(r => r.Tone == ComplianceChecker.ToneBad).Sum(r => r.Over);
}

/// <summary>病理计费核对 · 结果。</summary>
public sealed class PathologyCheck
{
    public int Wax { get; set; }
    public string Mode { get; set; } = "常规";
    public string LevelName { get; set; } = "二级";
    /// <summary>按蜡块数算出的标准合计</summary>
    public decimal Expected { get; set; }
    public decimal? Charged { get; set; }
    /// <summary>实收 − 标准（正数 = 多收）</summary>
    public decimal Diff { get; set; }
    /// <summary>bad=高于标准 · info=低于标准/仅测算 · ok=与标准一致</summary>
    public string Tone { get; set; } = ComplianceChecker.ToneInfo;
    public string Verdict { get; set; } = "";
    public string Title { get; set; } = "";
    public string Basis { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>标准明细行（诊断费 / 处理费 / 染色费…）</summary>
    public List<ComplianceRow> Lines { get; set; } = new();
}

/// <summary>
/// 收费合规自查引擎 —— 把一屏收费明细按德州现行物价与基本物耗口径过一遍：
/// ① 物价项目：标准价 × 数量 vs 实际金额（超标准收费、少收、本级未设价）；
/// ② 基本物耗 / 边界耗材：直接复用 <see cref="WuhaoStore.Judge"/> 的结论
///    （不可另收 = 违规；可另收（减收）= 应减收；可另收 = 零差率；需核对 = 人工核）；
/// ③ 加收项：核对主项是否同时列出、计价说明里的加收比例；
/// ④ 重复项：同一项目出现多次时提醒核对；
/// ⑤ 病理计费：按蜡块数复用 <see cref="ZhijianStore.Quote"/> 核对阶梯价（诊断费 10 块上限、
///    第 11~30 块每块加收 5%、染色费前 3 块减收）。
/// 纯逻辑、不碰界面，桌面端与网页端共用同一份实现。
/// </summary>
public static class ComplianceChecker
{
    public const string ToneBad = "bad";
    public const string ToneDeduct = "deduct";
    public const string ToneCheck = "check";
    public const string ToneInfo = "info";
    public const string ToneOk = "ok";

    public static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ==================================================================
    // 一、解析明细文本
    // ==================================================================

    private static readonly Regex SpacesRx = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex BracketRx = new(@"[（(][^）)]*[）)]", RegexOptions.Compiled);
    private static readonly Regex PunctRx = new(@"[\s\u3000·•,，。;；:：/\-—_+*＊'""“”‘’]", RegexOptions.Compiled);

    /// <summary>
    /// 解析收费明细：每行一条，支持从 Excel 直接粘贴（Tab 分隔）、逗号/分号分隔或空格分隔。
    /// 列格式：<c>项目名称或编码 [数量] [金额]</c>。
    /// 末尾带「元」或 ¥ 的单元格按金额识别；只给一个纯数字时按数量识别。
    /// 空行、# 注释行与表头（含「项目/名称」+「数量/金额」）自动跳过。
    /// </summary>
    public static List<ComplianceLine> ParseLines(string text)
    {
        var list = new List<ComplianceLine>();
        if (string.IsNullOrWhiteSpace(text)) return list;

        var rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < rawLines.Length; i++)
        {
            var raw = (rawLines[i] ?? "").Trim();
            if (raw.Length == 0 || raw.StartsWith("#") || raw.StartsWith("//")) continue;
            if (IsHeader(raw)) continue;

            var cells = SplitCells(raw);
            if (cells.Count == 0) continue;
            var name = cells[0].Trim().Trim('"', '“', '”', '\'');
            if (name.Length == 0) continue;

            var qty = 1m;
            decimal? amount = null;
            if (cells.Count >= 3)
            {
                if (TryNum(cells[1], out var q) && TryMoney(cells[2], out var a)) { qty = q; amount = a; }
                else if (TryNum(cells[1], out q)) qty = q;
            }
            else if (cells.Count == 2)
            {
                var c = cells[1].Trim();
                var looksMoney = c.Contains('元') || c.Contains('¥') || c.Contains('￥');
                if (looksMoney && TryMoney(c, out var a)) amount = a;
                else if (TryNum(c, out var q)) qty = q;
            }
            if (qty <= 0) qty = 1;

            list.Add(new ComplianceLine
            {
                LineNo = i + 1,
                Raw = raw,
                Name = name,
                Qty = qty,
                Amount = amount,
            });
        }
        return list;
    }

    /// <summary>识别表头行：含「项目/名称」且含「数量/金额/单价」，供文本与 Excel 导入共用。</summary>
    public static bool IsHeaderLike(string raw)
    {
        var s = (raw ?? "").Replace(" ", "").Replace("\t", "").Replace("\u3000", "");
        var hasName = s.Contains("项目名称") || s.Contains("收费项目") || s.StartsWith("项目") || s.StartsWith("名称");
        var hasCol = s.Contains("数量") || s.Contains("金额") || s.Contains("单价");
        return hasName && hasCol;
    }

    private static bool IsHeader(string raw) => IsHeaderLike(raw);

    private static List<string> SplitCells(string raw)
    {
        List<string> cells;
        if (raw.Contains('\t'))
            cells = raw.Split('\t').Select(c => c.Trim()).ToList();
        else if (raw.Contains(',') || raw.Contains('，') || raw.Contains(';') || raw.Contains('；'))
            cells = raw.Split(new[] { ',', '，', ';', '；' }).Select(c => c.Trim()).ToList();
        else
            cells = SpacesRx.Split(raw).Select(c => c.Trim()).ToList();
        return cells.Where(c => c.Length > 0).ToList();
    }

    private static readonly Regex MoneyTailRx = new(@"^\s*[¥￥$]?\s*([0-9][0-9,]*(?:\.[0-9]+)?)\s*(?:元|块)?\s*$", RegexOptions.Compiled);
    private static readonly Regex NumRx = new(@"^\s*([0-9][0-9,]*(?:\.[0-9]+)?)\s*$", RegexOptions.Compiled);

    /// <summary>金额解析：允许 ¥ 前缀、「元」后缀与千分位逗号。</summary>
    public static bool TryMoney(string s, out decimal v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var m = MoneyTailRx.Match(s);
        if (!m.Success) return false;
        return decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number,
            CultureInfo.InvariantCulture, out v);
    }

    private static bool TryNum(string s, out decimal v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var m = NumRx.Match(s);
        if (!m.Success) return false;
        return decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number,
            CultureInfo.InvariantCulture, out v);
    }

    // ==================================================================
    // 二、名称归一与目录匹配
    // ==================================================================

    /// <summary>严格归一：去空白、全角括号转半角、转小写；用于名称精确比对。</summary>
    public static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Replace('（', '(').Replace('）', ')').Replace(" ", "").Replace("\u3000", "")
                 .Replace("－", "-").Replace("—", "-").Trim().ToLowerInvariant();
        return t;
    }

    /// <summary>宽松归一：先去掉括号注释（「磁共振（MR）平扫」→「磁共振平扫」），再去空白与标点。</summary>
    public static string Loose(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Replace('（', '(').Replace('）', ')');
        t = BracketRx.Replace(t, "");
        t = PunctRx.Replace(t, "");
        return t.ToLowerInvariant();
    }

    private sealed class MatchResult
    {
        public DezhouPriceItem Item;
        public bool Fuzzy;
        public int Ambiguous;
    }

    private static MatchResult MatchCatalog(string rawName, DezhouPriceStore dz,
        Dictionary<string, DezhouPriceItem> exact, List<KeyValuePair<DezhouPriceItem, string>> mains,
        List<KeyValuePair<DezhouPriceItem, string>> allLoose)
    {
        var res = new MatchResult();
        var raw = (rawName ?? "").Trim();
        if (raw.Length == 0 || dz == null) return res;

        // ① 编码直查（15 位新码；也兼容带空格的写法）
        var code = SpacesRx.Replace(raw, "");
        if (code.Length >= 6 && code.All(char.IsDigit))
        {
            var byCode = dz.ByCode(code);
            if (byCode != null) { res.Item = byCode; return res; }
        }

        // ② 名称严格归一后精确命中
        var n = Norm(raw);
        if (exact.TryGetValue(n, out var hit)) { res.Item = hit; return res; }

        // ③ 宽松归一：去括号注释后比对（输入短于 4 字不做包含匹配，避免「导尿」误配一串目录）
        var l = Loose(raw);
        if (l.Length < 2) return res;

        var exactLoose = allLoose.Where(kv => kv.Value == l).Select(kv => kv.Key).ToList();
        if (exactLoose.Count > 0)
        {
            var distinct = exactLoose.GroupBy(x => x.Code).Select(g => g.First()).ToList();
            if (distinct.Count == 1) { res.Item = distinct[0]; res.Fuzzy = true; return res; }
            res.Ambiguous = distinct.Count;
            return res;
        }

        if (l.Length < 4) return res;
        DezhouPriceItem best = null;
        var bestScore = 0;
        var ties = new HashSet<string>();
        foreach (var kv in mains)
        {
            var cn = kv.Value;
            if (cn.Length < 4) continue;
            int score;
            if (l.Contains(cn)) score = cn.Length;
            else if (cn.Contains(l)) score = l.Length;
            else continue;
            if (score > bestScore) { bestScore = score; best = kv.Key; ties.Clear(); ties.Add(kv.Key.Code); }
            else if (score == bestScore && best != null && kv.Key.Code != best.Code) ties.Add(kv.Key.Code);
        }
        if (best != null && ties.Count > 1) { res.Ambiguous = ties.Count; return res; }
        if (best != null) { res.Item = best; res.Fuzzy = true; }
        return res;
    }

    // ==================================================================
    // 三、清单自查主入口
    // ==================================================================

    /// <summary>
    /// 清单自查主入口。
    /// <paramref name="pay"/> / <paramref name="drug"/> 为可选注入（32 号支付目录 / 33 号药品目录）：
    /// 传了就叠加医保口径（甲乙类、先自付、限定支付、过渡期、最高限额；药品按目录判甲乙类 / 商保不付 / 饮片单味不付），
    /// 不传则行为与旧版完全一致（供只核价的调用方使用）。
    /// </summary>
    public static ComplianceReport Check(string text, string level, WuhaoStore wuhao, DezhouPriceStore dz,
        PayCatalogStore pay = null, DrugCatalogStore drug = null)
    {
        level = string.IsNullOrWhiteSpace(level) ? "3" : level.Trim();
        var report = new ComplianceReport { Level = level, LevelName = DezhouPriceStore.LevelName(level) };
        wuhao?.EnsureLoaded();

        var lines = ParseLines(text);
        if (lines.Count == 0) return report;

        // 目录索引（每次自查现建，3880 条毫秒级；目录在后台被改后立即生效）
        var exact = new Dictionary<string, DezhouPriceItem>();
        var mains = new List<KeyValuePair<DezhouPriceItem, string>>();
        var looseAll = new List<KeyValuePair<DezhouPriceItem, string>>();
        if (dz?.Items != null)
        {
            // 同名多档时优先主项目（main > add > ext），保证「病理诊断费」不会先撞上加收项
            foreach (var it in dz.Items.OrderBy(KindRank))
            {
                if (string.IsNullOrWhiteSpace(it.Name)) continue;
                var k = Norm(it.Name);
                if (k.Length > 0 && !exact.ContainsKey(k)) exact[k] = it;
                var lk = Loose(it.Name);
                if (lk.Length > 0) looseAll.Add(new KeyValuePair<DezhouPriceItem, string>(it, lk));
                if (it.Kind == "main") mains.Add(new KeyValuePair<DezhouPriceItem, string>(it, lk));
            }
        }

        // 第一遍：匹配每一行的归属（物价项目 / 基本物耗 / 未识别）
        var matches = new List<(ComplianceLine Line, MatchResult Cat, WuhaoVerdict W)>();
        foreach (var ln in lines)
        {
            var cat = MatchCatalog(ln.Name, dz, exact, mains, looseAll);
            WuhaoVerdict w = null;
            if (cat.Item == null && cat.Ambiguous <= 1 && wuhao != null)
            {
                var v = wuhao.Judge(ln.Name);
                if (v != null && v.Tone != WuhaoStore.ToneMiss)
                {
                    w = v;
                    // 物耗的「短词补全 / 未收录」只是提醒、不是命中（既没对上基本物耗条目，也没对上边界条目）。
                    // 「丁香」「黄芪」这类 ≤3 字的饮片名会落进这一格 —— 名字其实在 33 号药品目录里，让药品目录说话。
                    if (v.Item == null && v.Edge == null && drug != null && drug.Matches(ln.Name)) w = null;
                }
            }
            matches.Add((ln, cat, w));
        }

        // 已出现的物价项目编码（加收项判断主项是否同时列出）
        var present = new HashSet<string>(matches.Where(m => m.Cat.Item != null).Select(m => m.Cat.Item.Code));

        // 第二遍：逐行给结论
        var firstSeen = new Dictionary<string, int>();
        foreach (var m in matches)
        {
            ComplianceRow row;
            if (m.Cat.Item != null)
            {
                row = BuildCatalogRow(m.Line, m.Cat.Item, level, report.LevelName, dz, present);
                if (pay != null) AttachPay(row, pay.Find(m.Cat.Item.Code));
            }
            else if (m.W != null)
                row = BuildWuhaoRow(m.Line, m.W);
            else
                row = BuildDrugOrUnknown(m.Line, m.Cat.Ambiguous, drug);

            // 重复项提醒：同一编码 / 同一耗材名称出现多次
            if (row.Category != "未识别" && row.Category != "匹配到多项")
            {
                var key = row.Code.Length > 0 ? "c:" + row.Code : "n:" + Loose(row.Name);
                if (firstSeen.TryGetValue(key, out var first))
                {
                    if (row.Tone == ToneOk)
                    {
                        row.Tone = ToneCheck;
                        row.Verdict = "疑似重复";
                        row.Title = $"与第 {first} 行项目相同，核对是否重复收费";
                    }
                    row.Note = Combine(row.Note, $"本行与第 {first} 行相同（第 {first} 行已判断过）；如不是不同日期 / 部位 / 次数，请合并数量或删除重复行。");
                }
                else
                {
                    firstSeen[key] = row.LineNo;
                }
            }
            report.Rows.Add(row);
        }
        return report;
    }

    private static int KindRank(DezhouPriceItem it) => it.Kind switch { "main" => 0, "add" => 1, _ => 2 };

    private static string Combine(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return b ?? "";
        if (string.IsNullOrWhiteSpace(b)) return a;
        return a.TrimEnd() + "\n" + b;
    }

    // ---------- 物价项目结论 ----------

    private static ComplianceRow BuildCatalogRow(ComplianceLine ln, DezhouPriceItem it, string level,
        string levelName, DezhouPriceStore dz, HashSet<string> present)
    {
        var row = new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = it.Name,
            Code = it.Code,
            Qty = ln.Qty,
            Amount = ln.Amount,
            Category = it.Kind switch { "add" => "加收项", "ext" => "扩展项", _ => "物价项目" },
        };

        var priceStr = (dz.PriceAtLevel(it, level) ?? "").Trim();
        decimal? price = TryMoney(priceStr, out var p) && p >= 0 ? p : (decimal?)null;
        var unit = string.IsNullOrWhiteSpace(it.Unit) ? "" : "/" + it.Unit.Trim();
        var usage = (it.Usage ?? "").Trim();
        var deduct = (it.Deduct ?? "").Trim();

        row.Basis = $"德州市物价 · {it.Doc} · 编码 {it.Code} · {it.Category} · {KindLabel(it.Kind)}";
        if (usage.Length > 0) row.Basis += "\n计价说明：" + UsageExcerpt(usage);

        var qty = ln.Qty <= 0 ? 1m : ln.Qty;

        if (price.HasValue)
        {
            row.StdUnit = price.Value;
            row.StdTotal = Math.Round(price.Value * qty, 2);
            if (ln.Amount.HasValue)
            {
                var diff = ln.Amount.Value - row.StdTotal.Value;
                if (diff > 0.005m)
                {
                    row.Tone = ToneBad;
                    row.Verdict = "超标准收费";
                    row.Over = Math.Round(diff, 2);
                    row.Title = $"高于{levelName}标准价 ¥{Num(diff)}（标准 ¥{Num(row.StdTotal.Value)} = ¥{Num(price.Value)}{unit} × {Num(qty)}）";
                    row.Note = $"{levelName}标准价应收 ¥{Num(row.StdTotal.Value)}，本行实收 ¥{Num(ln.Amount.Value)}，多收 ¥{Num(diff)}；建议核对收费金额，多收部分冲销或退还。";
                }
                else if (diff < -0.005m)
                {
                    row.Tone = ToneInfo;
                    row.Verdict = "低于标准价";
                    row.Title = $"低于{levelName}标准价 ¥{Num(-diff)}（标准 ¥{Num(row.StdTotal.Value)} = ¥{Num(price.Value)}{unit} × {Num(qty)}）";
                    row.Note = "实收低于标准价：核对是否减免、优惠或部分收费，避免结算对账差异。";
                }
                else
                {
                    row.Tone = ToneOk;
                    row.Verdict = "通过";
                    row.Title = $"金额与{levelName}标准价一致（¥{Num(price.Value)}{unit} × {Num(qty)} = ¥{Num(row.StdTotal.Value)}）";
                }
            }
            else
            {
                row.Tone = ToneOk;
                row.Verdict = "通过";
                row.Title = $"{levelName}标准价 ¥{Num(price.Value)}{unit}（未填金额，仅核对项目）";
                row.Note = $"按此价与数量应为 ¥{Num(Math.Round(price.Value * qty, 2))}。";
            }
        }
        else
        {
            // 价格列取不到数字：加收项待主项 / 本级未设价 / 自主定价 / 价格待定
            if (priceStr == "—" || it.Kind == "add")
            {
                row.Tone = ToneCheck;
                row.Verdict = "标准价待核";
                row.Title = string.IsNullOrEmpty(priceStr) || priceStr == "—"
                    ? "加收项标准价依赖主项价格，未能自动换算"
                    : $"{levelName}标准价：{priceStr}";
                row.Note = "加收项按主项价格 × 计价说明比例计算：请确认主项是否在本院目录内并核对加收金额。";
                if (priceStr.Length > 0 && priceStr != "—") row.Note = $"{levelName}价显示「{priceStr}」，请人工核对金额。";
            }
            else if (priceStr.Length == 0)
            {
                row.Tone = ToneInfo;
                row.Verdict = "本级未设价";
                row.Title = $"{levelName}未设价（该级别可能不开展此项目）";
                row.Note = "核对院级价格与收费依据；若确需收费，请确认是否应按其他级别或备案价执行。";
            }
            else
            {
                row.Tone = ToneInfo;
                row.Verdict = "价格待核";
                row.Title = $"{levelName}价：{priceStr}，未自动核价";
                row.Note = $"价格不是固定金额（{priceStr}），按本院备案价核对本行金额。";
            }
        }

        // 加收项：主项是否同时列出
        if (it.Kind == "add")
        {
            var baseItem = BaseOf(it, dz);
            if (baseItem != null)
            {
                if (!present.Contains(baseItem.Code))
                {
                    if (row.Tone == ToneOk || row.Tone == ToneInfo)
                    {
                        row.Tone = ToneCheck;
                        row.Verdict = "加收·缺主项";
                    }
                    row.Title = $"加收项须随主项收取：清单中未见主项「{baseItem.Name}」";
                    row.Note = Combine(row.Note, $"主项：{baseItem.Name}（{baseItem.Code}）。请确认主项是否漏列或本行不应单独收费。");
                }
                else
                {
                    row.Note = Combine(row.Note, $"主项「{baseItem.Name}」已在本清单中。");
                }
            }
        }
        else if (it.Kind == "ext")
        {
            row.Note = Combine(row.Note, "扩展项：仅在符合计价说明所述扩展条件时收取。");
        }

        // 「扣减基本物耗」列：一般治疗类项目价内含可另行收费的基本物耗，收费时须扣减
        if (deduct.Length > 0)
            row.Note = Combine(row.Note, $"本项目价格含可另行收费的基本物耗，收费时按 ¥{deduct} 扣减项目价。");

        return row;
    }

    private static string UsageExcerpt(string usage)
    {
        var u = usage.Trim();
        return u.Length <= 160 ? u : u[..160] + "…";
    }

    private static string KindLabel(string kind) => kind switch
    {
        "add" => "加收项", "ext" => "扩展项", _ => "主项目",
    };

    /// <summary>加收项对应的主项：编码前 12 位 + 000。</summary>
    public static DezhouPriceItem BaseOf(DezhouPriceItem it, DezhouPriceStore dz)
    {
        if (it == null || dz == null || string.IsNullOrEmpty(it.Code) || it.Code.Length != 15) return null;
        if (it.Kind != "add") return null;
        var baseCode = it.Code[..12] + "000";
        if (baseCode == it.Code) return null;
        return dz.ByCode(baseCode);
    }

    // ---------- 基本物耗 / 边界耗材结论 ----------

    private static ComplianceRow BuildWuhaoRow(ComplianceLine ln, WuhaoVerdict v)
    {
        var row = new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = FirstNonEmpty(v.Item?.Name, v.Edge?.Name, v.Sub, ln.Name),
            Qty = ln.Qty,
            Amount = ln.Amount,
            Basis = v.Basis ?? "",
        };

        switch (v.Tone)
        {
            case WuhaoStore.ToneNo:
                row.Category = "基本物耗";
                row.Tone = ToneBad;
                row.Verdict = "不可另收";
                row.Title = "属基本物耗，已含在项目价内，不得另行收费";
                row.Note = v.Note ?? "";
                if (ln.Amount.HasValue) row.Over = Math.Round(ln.Amount.Value, 2);
                else if (v.Item != null) row.Note = Combine(row.Note, "本行未填金额，违规金额按实际收费金额计。");
                break;
            case WuhaoStore.ToneDeduct:
                row.Category = "边界耗材";
                row.Tone = ToneDeduct;
                row.Verdict = "可另收·减收";
                row.Title = "可另收，但对应项目价须同步减收";
                row.Note = Combine(v.Note ?? "", "核对是否已按本地减收标准同步扣减项目价格。");
                break;
            case WuhaoStore.ToneYes:
                row.Category = "边界耗材";
                row.Tone = ToneOk;
                row.Verdict = "可另收";
                row.Title = "可另收：按实际采购价零差率收费";
                row.Note = v.Note ?? "";
                break;
            default:   // ToneCheck
                row.Category = "边界耗材";
                row.Tone = ToneCheck;
                row.Verdict = "需核对";
                row.Title = string.IsNullOrWhiteSpace(v.Head) ? "需人工核对能否另收" : v.Head;
                row.Note = v.Note ?? "";
                break;
        }
        return row;
    }

    // ---------- 医保支付目录（32号）叠加口径 ----------

    /// <summary>
    /// 把 32 号支付目录的结论叠到一条物价项目结论上：医保支付类别 / 先自付 / 限定支付范围 /
    /// 过渡期 / 最高支付限额。只补充医保口径，不改动价格合规结论（金额超收与否仍按物价库算）。
    /// </summary>
    private static void AttachPay(ComplianceRow row, PayCatalogItem p)
    {
        if (row == null || p == null) return;
        var head = p.Covered
            ? $"医保支付目录（32号）：{p.PayClassText}" + (string.IsNullOrWhiteSpace(p.SelfPay) ? "" : $" · 先自付 {p.SelfPay}")
            : (p.Transition ? "医保支付目录（32号）：过渡期内支付，过渡期至 2027-12-31" : "医保支付目录（32号）：医保基金不予支付");
        row.PayText = p.Covered
            ? (p.Capped ? $"限额支付 · 自付 {p.SelfPay}" : p.PayClassText)
            : (p.Transition ? "过渡期后不予支付" : "医保不予支付");
        row.Basis = Combine(row.Basis, head + (string.IsNullOrWhiteSpace(p.Note) ? "" : "\n支付目录备注：" + p.Note));

        if (!p.Covered)
        {
            row.Note = Combine(row.Note, p.Transition
                ? "支付目录（32号）：本项目过渡期内可按原规定支付，2027-12-31 过渡期结束后医保基金不予支付，请核对收费日期与告知记录。"
                : "支付目录（32号）：本项目医保基金不予支付（全自费），收费前须履行告知义务并由患者（或家属）签字确认。");
            // 价格合规结论仍保留；只把「通过」降为「提示」，让全自费项目在汇总里能看见
            if (row.Tone == ToneOk)
            {
                row.Tone = ToneInfo;
                row.Title += "；医保基金不予支付（全自费）";
            }
            return;
        }
        if (p.Capped)
            row.Note = Combine(row.Note, $"支付目录（32号）：本项目按最高支付限额支付，超出限额部分由个人自付（{p.SelfPay}）。");
        else if (p.Limited)
            row.Note = Combine(row.Note, "支付目录（32号）限定支付范围：" + p.Note);
    }

    // ---------- 药品目录（33号）结论 ----------

    /// <summary>
    /// 物价库 / 物耗清单都没命中时，再按 33 号药品目录找：目录品种（甲乙类 + 自付比例）→
    /// 商保创新药（基本医保不予支付）→ 中药饮片（□ 单味不付）→ 过渡期药品。
    /// 都没命中才落到「未识别」。
    /// </summary>
    private static ComplianceRow BuildDrugOrUnknown(ComplianceLine ln, int ambiguous, DrugCatalogStore drug)
    {
        if (ambiguous > 1 || drug == null) return BuildUnknown(ln, ambiguous);
        var name = (ln.Name ?? "").Trim();
        if (name.Length == 0) return BuildUnknown(ln, ambiguous);

        var com = drug.FindCommercial(name);
        if (com != null) return BuildCommercialRow(ln, com);

        // 顺序有讲究：① 通用名精确相等（「六味丁香片」）→ ② 单味饮片（「丁香」）→
        // ③ 过渡期药 → ④ 才做品种名的包含匹配。否则「丁香」「黄芪」这类饮片名会被
        // 含同样字的成药（六味丁香片 / 黄芪注射液）先抢走，判成甲乙类药品。
        var exact = drug.FindExact(name);
        if (exact != null) return BuildDrugRow(ln, exact);

        var dec = drug.FindDecoction(name);
        if (dec != null) return BuildDecoctionRow(ln, dec);

        var tr = drug.FindTransition(name);
        if (tr != null) return BuildTransitionRow(ln, tr);

        var d = drug.FindByName(name);
        if (d != null) return BuildDrugRow(ln, d);

        var unknown = BuildUnknown(ln, ambiguous);
        unknown.Note = "也未在医保药品目录（33号，3331 个品种）中检索到；核对名称写法，或确属目录外自费药品 / 耗材。";
        unknown.Basis = Combine(unknown.Basis, $"已核对：物价项目、基本物耗 / 边界清单、医保药品目录（33号，{drug.Items.Count} 个品种 / {drug.Commercial.Count} 个商保创新药）");
        return unknown;
    }

    private static ComplianceRow BuildDrugRow(ComplianceLine ln, DrugItem d)
    {
        var row = new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = d.DisplayName,
            Qty = ln.Qty,
            Amount = ln.Amount,
            Category = "药品",
            Tone = ToneOk,
            PayText = $"{(d.PayClass == "甲" ? "甲类" : "乙类")} · 职工{d.Staff}% 居民{d.Resident}%",
            Basis = $"医保药品目录（33号）· {d.SectionLabel} 第 {d.Seq} 号 · {d.PayClassText} · 支付标准 {d.StdText}"
                    + (d.DualChannel ? " · 双通道" : "")
                    + (string.IsNullOrWhiteSpace(d.Valid) ? "" : "\n协议 / 支付标准有效期：" + d.Valid)
                    + (string.IsNullOrWhiteSpace(d.Note) ? "" : "\n限定支付范围：" + d.Note),
        };
        if (d.PayClass == "甲")
        {
            row.Verdict = "甲类";
            row.Title = "医保甲类药品：全额纳入支付范围，不设个人先自付";
        }
        else
        {
            row.Verdict = "乙类";
            row.Title = $"医保乙类药品：个人先自付 职工 {d.Staff}% · 居民 {d.Resident}%";
            if (d.DualChannel) row.Note = Combine(row.Note, "双通道药品：可在定点零售药店购买，按同等待遇支付。");
            if (d.Staff == "0" && d.Resident == "0") { /* 个别乙类先自付为 0，照实显示 */ }
            // 33 号：乙类先自付原则上不超过 20%，超出即提示核对本地口径
            if (int.TryParse(d.Staff, out var sf) && sf > 20 || int.TryParse(d.Resident, out var rs) && rs > 20)
            {
                row.Tone = ToneCheck;
                row.Verdict = "乙类·自付偏高";
                row.Note = Combine(row.Note, $"33 号规定乙类药品个人先自付比例原则上不超过 20%，本条为 职工 {d.Staff}% / 居民 {d.Resident}%，请核对本地执行口径。");
            }
        }
        if (d.Restricted)
            row.Note = Combine(row.Note, "限支付范围用药：须符合备注所述限定条件方可纳入医保支付。");
        if (d.Std == "*")
            row.Note = Combine(row.Note, "支付标准为「*」：按政策不得公开，以医保结算系统为准。");
        else if (!string.IsNullOrWhiteSpace(d.Std))
            row.Note = Combine(row.Note, $"医保支付标准：{d.Std}");
        if (row.Tone == ToneOk) row.Note = Combine(row.Note, "未填金额：仅核对药品目录归属与医保口径。");
        return row;
    }

    private static ComplianceRow BuildCommercialRow(ComplianceLine ln, DrugCommercial c)
    {
        return new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = c.Name + (c.Brand.Length > 0 && c.Brand != "无" ? $"（{c.Brand}）" : ""),
            Qty = ln.Qty,
            Amount = ln.Amount,
            Category = "药品",
            Tone = ToneCheck,
            Verdict = "商保创新药",
            PayText = "基本医保不予支付",
            Title = "商保创新药：基本医保 / 生育 / 工伤保险基金不予支付",
            Note = "属《商业健康保险创新药品目录》品种，需由患者自费或由商业健康保险支付，收费前须告知并签字确认；可纳入双通道管理，可不纳入按病种付费。",
            Basis = $"医保药品目录（33号）· 商保创新药目录 第 {c.Seq} 号 · 有效期 {c.Valid}",
        };
    }

    private static ComplianceRow BuildDecoctionRow(ComplianceLine ln, DrugDecoction d)
    {
        var row = new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = d.Name,
            Qty = ln.Qty,
            Amount = ln.Amount,
            Category = "中药饮片",
            Basis = $"医保药品目录（33号）· 基金予以支付的中药饮片 第 {d.Seq} 号" + (d.SingleNoPay ? " · 标注 □" : ""),
            PayText = d.SingleNoPay ? "单味不支付" : "饮片（基金支付）",
        };
        if (d.SingleNoPay)
        {
            row.Tone = ToneCheck;
            row.Verdict = "饮片·单味不付";
            row.Title = "标注 □ 的饮片：单独使用统筹基金不予支付，全部由这类饮片组成的处方也不予支付";
            row.Note = "核对处方组成：与其他饮片组成复方且非全部由 □ 类饮片组成时可按政策支付。";
        }
        else
        {
            row.Tone = ToneOk;
            row.Verdict = "饮片";
            row.Title = "属基金予以支付的中药饮片";
        }
        return row;
    }

    private static ComplianceRow BuildTransitionRow(ComplianceLine ln, DrugTransition t)
    {
        return new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = t.Name,
            Qty = ln.Qty,
            Amount = ln.Amount,
            Category = "药品",
            Tone = ToneInfo,
            Verdict = "过渡期药",
            PayText = $"过渡期至 {t.Until}",
            Title = $"过渡期药品：{t.Until} 前医保基金可按原支付标准继续支付",
            Note = "过渡期结束后按新版目录口径执行（可能转为自费或调减支付标准），请核对收费日期。"
                   + (string.IsNullOrWhiteSpace(t.Note) ? "" : "限定支付范围：" + t.Note),
            Basis = $"医保药品目录（33号）· 过渡期药品 · 支付标准 {t.StdText}",
        };
    }

    private static ComplianceRow BuildUnknown(ComplianceLine ln, int ambiguous)
    {
        var row = new ComplianceRow
        {
            LineNo = ln.LineNo,
            Raw = ln.Raw,
            Name = ln.Name,
            Qty = ln.Qty,
            Amount = ln.Amount,
            Tone = ToneInfo,
        };
        if (ambiguous > 1)
        {
            row.Category = "匹配到多项";
            row.Verdict = "匹配到多项";
            row.Title = $"匹配到 {ambiguous} 个物价项目，无法确定是哪一条";
            row.Note = "请写项目全称或填 15 位项目编码；也可到「德州物价」页先搜一下确认。";
        }
        else
        {
            row.Category = "未识别";
            row.Verdict = "未识别";
            row.Title = "未匹配到物价目录或基本物耗清单";
            row.Note = "可能是耗材 / 药品（不在医疗服务价表内）、名称写法与目录不同或编码有误；可填 15 位项目编码，或到「德州物价」页检索确认。";
        }
        row.Basis = "自查范围：德州市现行物价项目与基本物耗 / 边界清单。";
        return row;
    }

    private static string FirstNonEmpty(params string[] xs)
        => xs.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";

    // ==================================================================
    // 四、病理计费核对
    // ==================================================================

    /// <summary>按蜡块数核对病理计费：标准明细来自 <see cref="ZhijianStore.Quote"/>，与病理开具指引同一口径。</summary>
    public static PathologyCheck CheckPathology(int wax, string mode, string levelId, string chargedText,
        ZhijianStore zj)
    {
        var check = new PathologyCheck { Wax = Math.Max(0, wax), Mode = string.IsNullOrWhiteSpace(mode) ? ZhijianStore.ModeNormal : mode };
        if (zj == null) return check;
        zj.EnsureLoaded();

        var q = zj.Quote(check.Wax, check.Mode, levelId);
        check.LevelName = q.LevelName;
        check.Expected = q.Total;

        decimal? charged = null;
        if (TryMoney(chargedText, out var ch)) charged = ch;
        check.Charged = charged;

        check.Lines = q.Lines.Select((l, i) => new ComplianceRow
        {
            LineNo = i + 1,
            Name = l.Name,
            Qty = l.Qty,
            StdUnit = l.Unit,
            Amount = l.Amount,
            StdTotal = l.Amount,
            Tone = ToneOk,
            Verdict = "标准",
            Title = l.Note ?? "",
            Category = "病理",
        }).ToList();

        check.Basis = "病理计价明细：" + string.Join("；",
            q.Lines.Select(l => $"{l.Name} ¥{Num(l.Unit)} × {Num(l.Qty)} = ¥{Num(l.Amount)}"));

        if (!charged.HasValue)
        {
            check.Tone = ToneInfo;
            check.Verdict = "标准测算";
            check.Title = $"{check.Wax} 蜡块 · {check.Mode} · {check.LevelName}：标准合计 ¥{Num(check.Expected)}";
            check.Note = "未填实收金额，仅按蜡块数测算标准收费；填上实收金额即可自动比对多收 / 少收。";
        }
        else
        {
            check.Diff = Math.Round(charged.Value - check.Expected, 2);
            if (check.Diff > 0.005m)
            {
                check.Tone = ToneBad;
                check.Verdict = "高于标准";
                check.Title = $"实收比标准高 ¥{Num(check.Diff)}（标准 ¥{Num(check.Expected)}，实收 ¥{Num(charged.Value)}）";
                check.Note = $"按 {check.Wax} 蜡块（{check.Mode}·{check.LevelName}）标准合计 ¥{Num(check.Expected)}；核对蜡块数是否正确，以及是否把已减收项按原价收取、或第 30 块以后仍继续加收诊断费。";
            }
            else if (check.Diff < -0.005m)
            {
                check.Tone = ToneInfo;
                check.Verdict = "低于标准";
                check.Title = $"实收比标准低 ¥{Num(-check.Diff)}（标准 ¥{Num(check.Expected)}，实收 ¥{Num(charged.Value)}）";
                check.Note = "核对是否减免、少收项目或蜡块统计口径不同（最终以病理科实际取材、包埋制作的蜡块数为准）。";
            }
            else
            {
                check.Tone = ToneOk;
                check.Verdict = "与标准一致";
                check.Title = $"实收与标准一致（¥{Num(check.Expected)}）";
                check.Note = "收费金额与按蜡块数计算的标准一致。";
            }
        }
        return check;
    }
}
