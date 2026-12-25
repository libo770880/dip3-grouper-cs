namespace Dip3Grouper;

/// <summary>全局速查 · 一条命中结果（按「库 → 名称 / 摘要 / 跳转定位」描述，界面直接展示与跳转）。</summary>
public sealed class QuickHit
{
    /// <summary>所属库的 id：disease / lixiang / dezhou / guifan / wuhao</summary>
    public string Lib { get; set; } = "";
    /// <summary>所属库中文名：病种库 / 立项指南 / 德州物价 / 项目技术规范 / 基本物耗</summary>
    public string LibLabel { get; set; } = "";
    /// <summary>图标字（单字）</summary>
    public string Icon { get; set; } = "";
    /// <summary>主文本：名称 / 项目名</summary>
    public string Title { get; set; } = "";
    /// <summary>编码或短标识（列表右侧 mono 小字）</summary>
    public string Code { get; set; } = "";
    /// <summary>补充说明（类别 / 区段 / 价格）</summary>
    public string Sub { get; set; } = "";

    // ---- 跳转定位所需的原始键（不展示） ----
    /// <summary>病种库：区段 tab；规范：空</summary>
    public string Tab { get; set; } = "";
    /// <summary>跳转时填进对应页检索框的关键词（病种库 / 物价 / 规范 / 立项指南）</summary>
    public string Query { get; set; } = "";
    /// <summary>物价：项目编码（精确）；规范：编码</summary>
    public string CodeKey { get; set; } = "";
    /// <summary>病种库：主诊断编码；立项指南：区段（用于 Locate）</summary>
    public string Extra { get; set; } = "";

    public string SearchText { get; set; } = "";
}

/// <summary>全局速查 · 一次查询结果。</summary>
public sealed class QuickSearchResult
{
    public string Query { get; set; } = "";
    public List<QuickHit> Hits { get; set; } = new();
    public int Total { get; set; }
    /// <summary>各库命中计数（诊断用：保证每个库的命中数可控可断言）</summary>
    public Dictionary<string, int> Counts { get; set; } = new();
}

/// <summary>
/// 全局速查引擎（Ctrl+K）：一个搜索框同时搜五个本地库，按「编码完全命中 &gt; 名称包含 &gt; 拼音」排序。
///
/// <para>纯函数式、只读：不依赖任何界面状态，桌面端与自检共用同一实现。各库的检索与呈现口径
/// 尽量与各自页面一致（病种库走 <see cref="Diseases.ListRows"/> 的扁平字段与拼音匹配，
/// 立项指南 / 物价 / 规范复用各自存储的既有字段；基本物耗走 <see cref="WuhaoStore.Search"/> 与边界清单）。</para>
/// </summary>
public static class QuickSearch
{
    /// <summary>每个库最多返回的条数（够看、不拖慢）</summary>
    public const int PerLibMax = 5;

    public const string LibDisease = "disease";
    public const string LibLixiang = "lixiang";
    public const string LibDezhou = "dezhou";
    public const string LibGuifan = "guifan";
    public const string LibWuhao = "wuhao";
    /// <summary>32 号医疗服务项目支付目录（医保付不付 / 甲乙类）</summary>
    public const string LibPay = "pay";
    /// <summary>33 号医保药品目录（3331 品种 / 饮片 / 商保创新药 / 过渡期）</summary>
    public const string LibDrug = "drug";

    public static string LibLabelOf(string lib) => lib switch
    {
        LibDisease => "病种库",
        LibLixiang => "立项指南",
        LibDezhou => "德州物价",
        LibGuifan => "项目技术规范",
        LibWuhao => "基本物耗",
        LibPay => "医保支付目录",
        LibDrug => "医保药品目录",
        _ => "",
    };

    public static string IconOf(string lib) => lib switch
    {
        LibDisease => "病",
        LibLixiang => "项",
        LibDezhou => "价",
        LibGuifan => "规",
        LibWuhao => "耗",
        LibPay => "付",
        LibDrug => "药",
        _ => "?",
    };

    private static string Str(object v) => JsonText.Str(v).Trim();

    /// <summary>像编码的串：只含字母数字与 . - x 且长度 ≥ 3（排除「心脏移植状态」这类纯中文名）</summary>
    private static bool LooksLikeCode(string s)
    {
        var t = (s ?? "").Trim();
        if (t.Length < 3) return false;
        var hasDigit = false;
        foreach (var ch in t)
        {
            if (char.IsDigit(ch)) { hasDigit = true; continue; }
            if (char.IsLetter(ch) && ch < 128) continue;
            if (ch is '.' or '-' or 'x' or 'X' or '_' or '/' or ';' or '|' or '+') continue;
            return false;   // 含中文 / 空格 / 顿号 → 不是编码
        }
        return hasDigit;
    }

    /// <summary>关键词是否命中候选词（包含或拼音全拼 / 首字母）</summary>
    private static bool Hit(string text, string kw)
        => !string.IsNullOrEmpty(text)
           && (text.Contains(kw, StringComparison.OrdinalIgnoreCase) || PinyinHelper.PyMatch(text, kw));

    /// <summary>打分：完全相等 100，前缀 70，包含 50，拼音 30；未命中 0。用于排序与截断。</summary>
    private static int Score(string text, string kw)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var t = text.ToUpperInvariant();
        var k = kw.ToUpperInvariant();
        if (t == k) return 100;
        if (t.StartsWith(k, StringComparison.Ordinal)) return 70;
        if (t.Contains(k, StringComparison.Ordinal)) return 50;
        return PinyinHelper.PyMatch(text, kw) ? 30 : 0;
    }

    /// <summary>
    /// 五库联合速查。<paramref name="state"/> 必须已初始化（App.State）；各库未载入时会按需载入。
    /// </summary>
    public static QuickSearchResult Search(AppState state, string query, bool includeWuhao = true)
    {
        var res = new QuickSearchResult { Query = (query ?? "").Trim() };
        if (state == null || res.Query.Length == 0) return res;
        var kw = res.Query;

        SearchDiseases(state, kw, res);
        SearchLixiang(state, kw, res);
        SearchDezhou(state, kw, res);
        SearchGuifan(state, kw, res);
        if (includeWuhao) SearchWuhao(state, kw, res);
        SearchPay(state, kw, res);
        SearchDrug(state, kw, res);

        res.Total = res.Hits.Count;
        return res;
    }

    // ==================================================================
    // 一、病种库：全部区段走 Diseases.ListRows(…, q, 1, PerLibMax) 的同一套过滤
    // ==================================================================
    private static void SearchDiseases(AppState state, string kw, QuickSearchResult res)
    {
        if (state.Config == null) return;
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var sec in Diseases.Sections)
        {
            List<Dictionary<string, object>> rows;
            try
            {
                rows = Diseases.ListRows(state.Config, sec.Tab, kw, 1, 12).Rows;
            }
            catch (Exception) { continue; }
            if (rows.Count == 0) continue;

            foreach (var f in rows)
            {
                // 取「像名称」的字段与「像编码」的字段：各区段命名不完全一致（diag/diagName/procs/…）
                string diag = Str(f.GetValueOrDefault("diag"));
                string diagName = Str(f.GetValueOrDefault("diagName"));
                string procName = Str(f.GetValueOrDefault("procName"));
                string procs = Str(f.GetValueOrDefault("procs"));
                string seq = Str(f.GetValueOrDefault("seq"));
                string firstName = Str(f.GetValueOrDefault("name"));
                string otherName = Str(f.GetValueOrDefault("diagName2"));
                // 名称列优先级：diagName / procName / 通用 name
                var nameParts = new List<string>();
                if (diagName.Length > 0) nameParts.Add(diagName);
                if (procName.Length > 0 && procName != diagName) nameParts.Add(procName);
                if (firstName.Length > 0) nameParts.Add(firstName);
                if (otherName.Length > 0) nameParts.Add(otherName);
                var title = nameParts.Count > 0
                    ? string.Join("／", nameParts.Take(2))
                    : string.Join(" ", new[] { diag, procs }.Where(s => s.Length > 0));
                if (title.Length == 0) title = $"{sec.Label} 第 {seq} 条";

                // 编码列只放「纯编码型」字段（diag / procs）；别区段可能用 code/name，别拼进英文名
                var code = string.Join(" ", new[] { diag, procs }.Where(s => s.Length > 0 && LooksLikeCode(s)));
                var s = Math.Max(
                    Score(diagName, kw), Math.Max(Score(procName, kw),
                    Math.Max(Score(diag, kw), Math.Max(Score(procs, kw), Math.Max(Score(firstName, kw), Score(title, kw))))));
                if (s == 0)
                {
                    // ListRows 已判命中（可能在 rel / 值列），给一个低分保底展示
                    s = 10;
                }
                if (!nameParts.Any(p => Hit(p, kw)) && !code.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    && s < 50) continue;   // 只在值列命中的（如备选手术组合）不进速查，避免噪声

                best.Add((s, new QuickHit
                {
                    Lib = LibDisease, LibLabel = LibOf(LibDisease), Icon = IconOf(LibDisease),
                    Title = title, Code = code, Sub = $"{sec.Label} · 第 {seq} 条",
                    Tab = sec.Tab, Query = diag.Length > 0 ? diag : kw,
                    Extra = diag,
                    SearchText = kw,
                }));
                if (best.Count >= 300) break;
            }
            if (best.Count >= 300) break;
        }

        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Tab + "|" + h.Title).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibDisease] = top.Count;
    }

    // ==================================================================
    // 二、立项指南（全部区段；按名称 / 类别 / 服务产出命中，精确命中优先）
    // ==================================================================
    private static void SearchLixiang(AppState state, string kw, QuickSearchResult res)
    {
        var lx = state.Lixiang;
        if (lx.State?.Sections == null || lx.State.Sections.Count == 0) return;
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var (tab, sec) in lx.State.Sections)
        {
            foreach (var r in sec.Rows)
            {
                var s = Math.Max(Score(r.Name, kw), 0);
                if (s == 0) continue;   // 名称不含关键词的（只在内涵命中等）不进速查
                var name = (r.Name ?? "").Trim();
                if (name.Length == 0) continue;
                best.Add((s, new QuickHit
                {
                    Lib = LibLixiang, LibLabel = LibOf(LibLixiang), Icon = IconOf(LibLixiang),
                    Title = name,
                    Code = (r.Seq ?? "").Trim(),
                    Sub = string.IsNullOrEmpty(r.Category) ? sec.Label : $"{r.Category} · {sec.Label}",
                    Tab = tab, Query = name, Extra = tab,
                    SearchText = kw,
                }));
                if (best.Count >= 200) break;
            }
        }
        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Title).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibLixiang] = top.Count;
    }

    // ==================================================================
    // 三、德州物价（编码 / 名称 / 拼音；含加收项与扩展项，主项目优先）
    // ==================================================================
    private static void SearchDezhou(AppState state, string kw, QuickSearchResult res)
    {
        var dz = state.Dezhou;
        if (dz?.Items == null || dz.Items.Count == 0) return;
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var it in dz.Items)
        {
            var name = (it.Name ?? "").Trim();
            if (name.Length == 0) continue;
            var code = (it.Code ?? "").Trim();
            // 编码：前缀命中优先（填全 15 位时精确命中）
            int s;
            var k = kw.ToUpperInvariant();
            if (code == k) s = 100;
            else if (code.StartsWith(k, StringComparison.Ordinal)) s = 70 + (k.Length >= 4 ? 10 : 0);
            else s = Score(name, kw);
            if (s == 0) continue;
            // 主项目优先（加收/扩展项同分排后）
            if (it.Kind != "main") s -= 5;
            var p3 = (it.Price3 ?? "").Trim();
            var sub = string.Join(" · ", new[]
            {
                it.Category, it.Doc, (it.Price3 ?? "").Trim().Length > 0 ? $"三级 ¥{(p3 == "" ? "—" : p3)}" : "",
                it.Kind == "add" ? "加收" : it.Kind == "ext" ? "扩展" : "",
            }.Where(x => !string.IsNullOrEmpty(x)));
            best.Add((s, new QuickHit
            {
                Lib = LibDezhou, LibLabel = LibOf(LibDezhou), Icon = IconOf(LibDezhou),
                Title = name, Code = code, Sub = sub,
                CodeKey = code, Query = code.Length > 0 ? code : name,
                SearchText = kw,
            }));
            if (best.Count >= 400) break;
        }
        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Code).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibDezhou] = top.Count;
    }

    // ==================================================================
    // 四、项目技术规范（编码前缀 / 名称 / 拼音）
    // ==================================================================
    private static void SearchGuifan(AppState state, string kw, QuickSearchResult res)
    {
        var gf = state.Guifan;
        if (gf?.Items == null || gf.Items.Count == 0) return;
        var k = kw.ToUpperInvariant();
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var it in gf.Items)
        {
            var code = (it.Code ?? "").Trim();
            var name = (it.Name ?? "").Trim();
            int s;
            if (code == k) s = 100;
            else if (code.StartsWith(k, StringComparison.Ordinal)) s = 75;
            else s = Score(name, kw);
            if (s == 0) continue;
            best.Add((s, new QuickHit
            {
                Lib = LibGuifan, LibLabel = LibOf(LibGuifan), Icon = IconOf(LibGuifan),
                Title = name.Length > 0 ? name : code, Code = code,
                Sub = string.Join(" · ", new[] { it.Category, it.Chapter }.Where(x => !string.IsNullOrEmpty(x))),
                CodeKey = code, Query = code.Length > 0 ? code : name,
                SearchText = kw,
            }));
            if (best.Count >= 300) break;
        }
        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Code).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibGuifan] = top.Count;
    }

    // ==================================================================
    // 五、基本物耗（可另收 / 不可另收 / 需核对；边界清单优先，与 WuhaoStore.Judge 同一口径）
    // ==================================================================
    private static void SearchWuhao(AppState state, string kw, QuickSearchResult res)
    {
        var w = state.Wuhao;
        if (w == null) { res.Counts[LibWuhao] = 0; return; }
        w.EnsureLoaded();
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var e in w.Edges)
        {
            var s = Score(e.Name, kw);
            if (s == 0 && e.Cat != null && e.Cat.Contains(kw, StringComparison.OrdinalIgnoreCase)) s = 20;
            if (s == 0) continue;
            best.Add((s, new QuickHit
            {
                Lib = LibWuhao, LibLabel = LibOf(LibWuhao), Icon = IconOf(LibWuhao),
                Title = e.Name, Code = "", Sub = $"{e.Verdict} · {e.Cat}",
                Query = e.Name, SearchText = kw,
            }));
        }
        foreach (var it in w.Items)
        {
            var s = Score(it.Name, kw);
            foreach (var a in it.Alias ?? new List<string>())
            {
                var sa = Score(a, kw);
                if (sa > s) s = sa - 1;   // 别名命中略低于名称命中
            }
            if (s == 0) continue;
            best.Add((s, new QuickHit
            {
                Lib = LibWuhao, LibLabel = LibOf(LibWuhao), Icon = IconOf(LibWuhao),
                Title = it.Name, Code = "", Sub = $"不可另收 · {it.Count}/36 类",
                Query = it.Name, SearchText = kw,
            }));
            if (best.Count >= 200) break;
        }
        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Title).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibWuhao] = top.Count;
    }

    // ==================================================================
    // 六、医保支付目录（32号）：编码 / 项目名称；副标题直接给「甲类 / 乙类 · 先自付 / 不予支付」
    // ==================================================================
    private static void SearchPay(AppState state, string kw, QuickSearchResult res)
    {
        var pay = state.Pay;
        if (pay?.Items == null || pay.Items.Count == 0) { res.Counts[LibPay] = 0; return; }
        var k = kw.ToUpperInvariant();
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var it in pay.Items)
        {
            var code = (it.Code ?? "").Trim();
            int s;
            if (code == k) s = 100;
            else if (k.Length >= 4 && code.StartsWith(k, StringComparison.Ordinal)) s = 72;
            else s = Score(it.Name, kw);
            if (s == 0) continue;
            var sub = string.Join(" · ", new[]
            {
                it.Covered ? it.PayClassText : it.Summary,
                it.Covered && !string.IsNullOrWhiteSpace(it.SelfPay) ? "先自付 " + it.SelfPay : "",
                it.Transition ? "过渡期至 2027-12-31" : it.Limited ? "限定支付范围" : "",
            }.Where(x => !string.IsNullOrEmpty(x)));
            best.Add((s, new QuickHit
            {
                Lib = LibPay, LibLabel = LibOf(LibPay), Icon = IconOf(LibPay),
                Title = it.Name, Code = code, Sub = sub,
                CodeKey = code, Query = code.Length > 0 ? code : it.Name,
                SearchText = kw,
            }));
        }
        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Code).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibPay] = top.Count;
    }

    // ==================================================================
    // 七、医保药品目录（33号）：品种 / 剂型变体 / 饮片 / 商保创新药 / 过渡期，统一走 DrugCatalogStore.Search
    // ==================================================================
    private static void SearchDrug(AppState state, string kw, QuickSearchResult res)
    {
        var drug = state.Drug;
        if (drug?.Items == null || drug.Items.Count == 0) { res.Counts[LibDrug] = 0; return; }
        List<DrugHit> hits;
        try { hits = drug.Search(kw, "", 400); }
        catch (Exception) { res.Counts[LibDrug] = 0; return; }
        if (hits.Count == 0) { res.Counts[LibDrug] = 0; return; }
        var best = new List<(int Score, QuickHit Hit)>();
        foreach (var h in hits)
        {
            var name = h.Name ?? "";
            var s = Score(name, kw);
            if (s == 0)
            {
                var raw = h.Drug?.Name ?? h.Commercial?.Name ?? h.TransitionDrug?.Name ?? name;
                s = Math.Max(Score(raw, kw), 20);
            }
            // 品种优先于变体 / 饮片 / 商保 / 过渡期：同分时排在前面
            if (h.Kind != "variety") s -= 4;
            if (h.Kind == "variant") s -= 4;
            var code = h.Drug != null ? h.Drug.Seq : "";
            best.Add((s, new QuickHit
            {
                Lib = LibDrug, LibLabel = LibOf(LibDrug), Icon = IconOf(LibDrug),
                Title = name, Code = code,
                // 副标题带支付类别徽标（甲类 / 乙类 / □ / 商保不付 / 过渡期），一眼能看出付不付
                Sub = h.KindLabel + " · " + (string.IsNullOrEmpty(h.Badge) ? "" : h.Badge + " · ") + h.Sub,
                // 定位关键词：品种 / 饮片用展示名，商保用通用名（名称带品牌后缀，直接搜对不上）
                Query = h.Kind switch
                {
                    "variety" => h.Drug?.Name ?? name,
                    "commercial" => h.Commercial?.Name ?? name,
                    "transition" => h.TransitionDrug?.Name ?? name,
                    _ => name,
                },
                Extra = h.Kind, Tab = h.Drug?.Section ?? "",
                SearchText = kw,
            }));
        }
        var top = best.OrderByDescending(x => x.Score).Select(x => x.Hit)
            .GroupBy(h => h.Title).Select(g => g.First()).Take(PerLibMax).ToList();
        res.Hits.AddRange(top);
        res.Counts[LibDrug] = top.Count;
    }

    // ==================================================================
    // 分组展示：按库分组的显示顺序
    // ==================================================================
    public static string LibOf(string lib) => LibLabelOf(lib);
}