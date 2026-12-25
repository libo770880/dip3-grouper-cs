namespace Dip3Grouper;

/// <summary>同品种的 ★ 剂型变体（只列剂型，自付比例随主品种）。</summary>
public sealed class DrugVariant
{
    public string PayClass { get; set; } = "";
    public string RefSeq { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>医保药品目录（德医保发〔2026〕33号）一条品种记录。</summary>
public sealed class DrugItem
{
    /// <summary>west=西药 / tcm=中成药 / negotiated=协议期内谈判药品 / bidding=竞价药品</summary>
    public string Section { get; set; } = "";
    public string Seq { get; set; } = "";
    /// <summary>甲 / 乙</summary>
    public string PayClass { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>剂型（西药部分单列；中成药/谈判药并入名称）</summary>
    public string Dosage { get; set; } = "";
    /// <summary>医保支付标准；<c>*</c> 表示按政策不得公开</summary>
    public string Std { get; set; } = "";
    /// <summary>职工自付比例（%，德州本地口径）</summary>
    public string Staff { get; set; } = "";
    /// <summary>居民自付比例（%，德州本地口径）</summary>
    public string Resident { get; set; } = "";
    /// <summary>备注 / 限定支付范围</summary>
    public string Note { get; set; } = "";
    /// <summary>协议有效期 / 支付标准有效期</summary>
    public string Valid { get; set; } = "";
    public List<DrugVariant> Variants { get; set; } = new();
    public bool DualChannel { get; set; }
    public bool Restricted { get; set; }

    public string SectionLabel => Section switch
    {
        "west" => "西药",
        "tcm" => "中成药",
        "negotiated" => "谈判药品",
        "bidding" => "竞价药品",
        _ => "",
    };

    public string DisplayName => string.IsNullOrEmpty(Dosage) ? Name : $"{Name}（{Dosage}）";
    public string PayClassText => PayClass == "甲" ? "甲类" : PayClass == "乙" ? "乙类" : "—";
    public string SelfPayText => $"职工{Staff}% · 居民{Resident}%";

    /// <summary>支付标准展示（* 不公开原值，只提示需查正式文件）</summary>
    public string StdText => Std == "*" ? "支付标准未公开（*）"
        : string.IsNullOrEmpty(Std) ? "—" : Std;

    public string DualChannelText => DualChannel ? "双通道" : "";
    public string RestrictText => Restricted ? "限定支付范围" : "";

    public string SearchText => $"{Name} {Dosage} {SectionLabel} {Note}";

    /// <summary>一句给患者/临床看的支付提示</summary>
    public string Summary
        => $"{PayClassText} · 职工先自付{Staff}% · 居民先自付{Resident}%"
           + (DualChannel ? " · 双通道" : "")
           + (Restricted ? " · 有限定支付范围" : "");
}

/// <summary>基金予以支付的中药饮片（885 个）。</summary>
public sealed class DrugDecoction
{
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    /// <summary>□ = 单独使用统筹基金不予支付，且全部由这些饮片组成的处方也不予支付</summary>
    public string Mark { get; set; } = "";
    public bool SingleNoPay => Mark == "□";
}

/// <summary>商保创新药目录（2026年）品种：基本医保/生育/工伤保险基金不予支付。</summary>
public sealed class DrugCommercial
{
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Indication { get; set; } = "";
    public string Valid { get; set; } = "";
    public bool Insured { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>过渡期药品（2027-06-30 前可按原支付标准继续支付）。</summary>
public sealed class DrugTransition
{
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    public string Std { get; set; } = "";
    public string Staff { get; set; } = "";
    public string Resident { get; set; } = "";
    public string Note { get; set; } = "";
    public string Until { get; set; } = "2027-06-30";
    public string StdText => Std == "*" ? "支付标准未公开（*）" : Std;
}

public sealed class DrugPolicyMeta
{
    public string Doc { get; set; } = "";
    public string Exec { get; set; } = "";
    public string Province { get; set; } = "";
    public string Source { get; set; } = "";
    public List<string> Repeals { get; set; } = new();
}

public sealed class DrugPolicyRule
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class DrugPolicyCounts
{
    public int Western { get; set; }
    public int Tcm { get; set; }
    public int Negotiated { get; set; }
    public int Bidding { get; set; }
    public int TotalVarieties { get; set; }
    public int Decoctions { get; set; }
    public int Commercial { get; set; }
}

public sealed class DrugPolicyFile
{
    public DrugPolicyMeta Meta { get; set; } = new();
    public List<DrugPolicyRule> Rules { get; set; } = new();
    public List<DrugTransition> TransitionDrugs { get; set; } = new();
    public DrugPolicyCounts Counts { get; set; } = new();
}

public sealed class DrugCatalogFile
{
    public DrugCatalogMeta Meta { get; set; } = new();
    public List<DrugItem> Items { get; set; } = new();
    public List<DrugDecoction> Decoctions { get; set; } = new();
    public List<string> ExcludedDecoctions { get; set; } = new();
    public List<DrugCommercial> Commercial { get; set; } = new();
    public List<DrugTransition> Transition { get; set; } = new();
}

public sealed class DrugCatalogMeta
{
    public string Doc { get; set; } = "";
    public string Exec { get; set; } = "";
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public int Total { get; set; }
    public int Variants { get; set; }
    public int Decoctions { get; set; }
    public int Commercial { get; set; }
    public int Transition { get; set; }
}

/// <summary>药品目录检索命中（品种 / 剂型变体 / 饮片 / 商保创新药 / 过渡期）。</summary>
public sealed class DrugHit
{
    /// <summary>variety / variant / commercial / decoction / transition</summary>
    public string Kind { get; set; } = "variety";
    public string KindLabel { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public string Badge { get; set; } = "";
    public DrugItem Drug { get; set; }
    public DrugCommercial Commercial { get; set; }
    public DrugTransition TransitionDrug { get; set; }
}

public sealed class DrugStat
{
    public int Total { get; set; }
    public int West { get; set; }
    public int Tcm { get; set; }
    public int Negotiated { get; set; }
    public int Bidding { get; set; }
    public int Jia { get; set; }
    public int Yi { get; set; }
    public int Variants { get; set; }
    public int DualChannel { get; set; }
    public int Restricted { get; set; }
    public int Decoctions { get; set; }
    public int DecoctionExcluded { get; set; }
    public int Commercial { get; set; }
    public int Transition { get; set; }
}

/// <summary>
/// 「德州市医保药品目录（2026年）」查询库。
///
/// <para>数据来自 <c>data/drug-catalog.json</c>（3331 个品种 + 667 个 ★ 剂型变体 + 885 个饮片
/// + 28 个商保创新药 + 4 个过渡期药）与 <c>data/drug-policy.json</c>（德医保发〔2026〕33号
/// 通知要点、凡例口径）。药品目录**不定价**，与物价库独立；德州本地的职工/居民先自付比例
/// 已直接写入每条药品记录。</para>
/// </summary>
public class DrugCatalogStore
{
    public DrugCatalogMeta Meta { get; private set; } = new();
    public List<DrugItem> Items { get; private set; } = new();
    public List<DrugDecoction> Decoctions { get; private set; } = new();
    public List<string> ExcludedDecoctions { get; private set; } = new();
    public List<DrugCommercial> Commercial { get; private set; } = new();
    public List<DrugTransition> Transition { get; private set; } = new();
    public DrugPolicyFile Policy { get; private set; } = new();

    public bool HasData => Items.Count > 0 || Commercial.Count > 0;

    private readonly object _gate = new();

    public DrugCatalogStore() => Load();

    public void Load()
    {
        lock (_gate)
        {
            try
            {
                var d = Js.ReadJsonFile<DrugCatalogFile>(AppPaths.DrugCatalogFile);
                Meta = d?.Meta ?? new DrugCatalogMeta();
                Items = d?.Items ?? new List<DrugItem>();
                Decoctions = d?.Decoctions ?? new List<DrugDecoction>();
                ExcludedDecoctions = d?.ExcludedDecoctions ?? new List<string>();
                Commercial = d?.Commercial ?? new List<DrugCommercial>();
                Transition = d?.Transition ?? new List<DrugTransition>();
                var p = Js.ReadJsonFile<DrugPolicyFile>(AppPaths.DrugPolicyFile);
                Policy = p ?? new DrugPolicyFile();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[drug] 药品目录解析失败，使用空库: {e.Message}");
                Items = new List<DrugItem>();
            }
        }
    }

    public DrugStat Stat()
    {
        var s = new DrugStat
        {
            Total = Items.Count,
            Decoctions = Decoctions.Count,
            DecoctionExcluded = ExcludedDecoctions.Count,
            Commercial = Commercial.Count,
            Transition = Transition.Count,
        };
        foreach (var it in Items)
        {
            switch (it.Section)
            {
                case "west": s.West++; break;
                case "tcm": s.Tcm++; break;
                case "negotiated": s.Negotiated++; break;
                case "bidding": s.Bidding++; break;
            }
            if (it.PayClass == "甲") s.Jia++; else if (it.PayClass == "乙") s.Yi++;
            s.Variants += it.Variants?.Count ?? 0;
            if (it.DualChannel) s.DualChannel++;
            if (it.Restricted) s.Restricted++;
        }
        return s;
    }

    /// <summary>检索：品种名/剂型/备注、商保创新药、饮片、过渡期药，一次返回并标注类型。</summary>
    public List<DrugHit> Search(string q, string section = "", int max = 120)
    {
        var kw = (q ?? "").Trim();
        var hits = new List<DrugHit>();
        if (kw.Length == 0) return hits;
        foreach (var it in Items)
        {
            if (!string.IsNullOrEmpty(section) && it.Section != section) continue;
            if (!Hit(it, kw)) continue;
            hits.Add(new DrugHit
            {
                Kind = "variety", KindLabel = "目录品种", Name = it.DisplayName,
                Sub = $"{it.SectionLabel} · {it.SelfPayText}" + (it.DualChannel ? " · 双通道" : ""),
                Badge = it.PayClassText + (it.DualChannel ? "·双" : ""), Drug = it,
            });
        }
        // 变体（只列名称，命中后带出主品种）
        foreach (var it in Items)
        {
            if (!string.IsNullOrEmpty(section) && it.Section != section) continue;
            if (it.Variants == null) continue;
            foreach (var v in it.Variants)
            {
                if (kw.Length < 2 ? v.Name.Equals(kw, StringComparison.OrdinalIgnoreCase)
                                  : v.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                                    || PinyinHelper.PyMatch(v.Name, kw))
                {
                    hits.Add(new DrugHit
                    {
                        Kind = "variant", KindLabel = "剂型变体", Name = v.Name,
                        Sub = $"同品种 {it.DisplayName} · {it.SelfPayText}（自付比例随主品种）",
                        Badge = (v.PayClass == "甲" ? "甲类" : "乙类") + "·变体", Drug = it,
                    });
                }
            }
        }
        foreach (var c in Commercial)
        {
            if (kw.Length >= 1 && (c.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                                   || c.Brand.Contains(kw, StringComparison.OrdinalIgnoreCase)
                                   || c.Indication.Contains(kw, StringComparison.OrdinalIgnoreCase)
                                   || PinyinHelper.PyMatch(c.Name, kw)))
            {
                hits.Add(new DrugHit
                {
                    Kind = "commercial", KindLabel = "商保创新药", Name = c.Name + (c.Brand.Length > 0 && c.Brand != "无" ? $"（{c.Brand}）" : ""),
                    Sub = "基本医保/生育/工伤基金不予支付 · 纳入双通道 · 可不纳入按病种付费",
                    Badge = "商保不付", Commercial = c,
                });
            }
        }
        foreach (var d in Decoctions)
        {
            if (kw.Length >= 1 && d.Name.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                hits.Add(new DrugHit
                {
                    Kind = "decoction", KindLabel = "中药饮片", Name = d.Name,
                    Sub = d.SingleNoPay ? "标注 □：单独使用统筹基金不予支付，且全由这类饮片组成的处方也不予支付" : "基金予以支付",
                    Badge = d.SingleNoPay ? "□" : "饮片",
                });
            }
        }
        foreach (var t in Transition)
        {
            if (kw.Length >= 1 && t.Name.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                hits.Add(new DrugHit
                {
                    Kind = "transition", KindLabel = "过渡期药品", Name = t.Name,
                    Sub = $"过渡期至 {t.Until}：医保基金可按原支付标准继续支付",
                    Badge = "过渡期", TransitionDrug = t,
                });
            }
        }
        return hits.Count > max ? hits.GetRange(0, max) : hits;
    }

    private static bool Hit(DrugItem it, string kw)
        => it.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
           || it.Dosage.Contains(kw, StringComparison.OrdinalIgnoreCase)
           || it.Note.Contains(kw, StringComparison.OrdinalIgnoreCase)
           || it.Valid.Contains(kw, StringComparison.OrdinalIgnoreCase)
           || it.Seq.Equals(kw, StringComparison.OrdinalIgnoreCase)
           || PinyinHelper.PyMatch(it.Name, kw);

    /// <summary>
    /// 按名称「精确」查品种：通用名或「通用名（剂型）」完全相等（括号全/半角归一），不做包含匹配。
    /// <para>为什么单独拆出来：饮片名常被成药名包含（「丁香」⊂「六味丁香片」），合规自查要
    /// 先精确命中成药、再认单味饮片，最后才做包含匹配，否则单味饮片会被成药抢走。</para>
    /// </summary>
    public DrugItem FindExact(string name)
    {
        var kw = (name ?? "").Trim();
        if (kw.Length == 0) return null;
        var norm = kw.Replace('（', '(').Replace('）', ')');
        foreach (var it in Items)
        {
            if (it.Name == kw || it.DisplayName == kw) return it;
            if (it.DisplayName.Replace('（', '(').Replace('）', ')') == norm) return it;
        }
        return null;
    }

    /// <summary>
    /// 按名称精确 / 包含查品种（合规自查、解释单用）。先比通用名与「通用名（剂型）」，
    /// 名字太短（&lt;2 字）不做包含匹配，避免「片」「胶囊」这类词把整库扫出来。
    /// </summary>
    public DrugItem FindByName(string name)
    {
        var exact = FindExact(name);
        if (exact != null) return exact;
        var kw = (name ?? "").Trim();
        if (kw.Length == 0) return null;
        var norm = kw.Replace('（', '(').Replace('）', ')');
        if (kw.Length < 2) return null;
        DrugItem best = null;
        foreach (var it in Items)
        {
            var hit = it.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                      || it.Name.Replace('（', '(').Replace('）', ')').Contains(norm, StringComparison.OrdinalIgnoreCase);
            if (!hit) continue;
            // 多条命中取名称最短的（最贴近输入的那一条）
            if (best == null || it.Name.Length < best.Name.Length) best = it;
        }
        return best;
    }

    /// <summary>按名称查中药饮片（885 个基金予以支付的饮片；□ = 单味不予支付）。</summary>
    public DrugDecoction FindDecoction(string name)
    {
        var kw = (name ?? "").Trim();
        if (kw.Length == 0) return null;
        foreach (var d in Decoctions)
            if (d.Name == kw) return d;
        if (kw.Length < 2) return null;
        DrugDecoction best = null;
        foreach (var d in Decoctions)
        {
            var at = kw.IndexOf(d.Name, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            // 只认「黄芪（饮片）」这类纯修饰写法：去掉饮片名后只剩括号 / 空白 /「饮片」；
            // 「黄芪注射液」是成药，留给品种匹配，不能因为含「黄芪」两字就判成饮片
            var rest = kw[..at] + kw[(at + d.Name.Length)..];
            foreach (var t in new[] { "饮片", "(", ")", "（", "）", " ", "\t", "·" })
                rest = rest.Replace(t, "");
            if (rest.Length > 0) continue;
            // 同「炙甘草」vs「甘草」：被输入包含的最长饮片名优先
            if (best == null || d.Name.Length > best.Name.Length) best = d;
        }
        return best;
    }

    public DrugTransition FindTransition(string name)
    {
        foreach (var t in Transition)
            if (name.Contains(t.Name, StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    public DrugCommercial FindCommercial(string name)
    {
        foreach (var c in Commercial)
            if (name.Contains(c.Name, StringComparison.OrdinalIgnoreCase)
                || (c.Brand.Length > 1 && c.Brand != "无" && name.Contains(c.Brand, StringComparison.OrdinalIgnoreCase)))
                return c;
        return null;
    }

    /// <summary>某药品是否为商保创新药（基本医保不予支付）——合规自查与解释单用。</summary>
    public bool IsCommercialOnly(string name) => FindCommercial(name) != null;

    /// <summary>某药品是否属于 4 个过渡期药品。</summary>
    public bool IsTransition(string name) => FindTransition(name) != null;

    /// <summary>名称能否在药品目录里找到归属（品种 / 饮片 / 商保创新药 / 过渡期，含包含匹配）。</summary>
    public bool Matches(string name)
    {
        var kw = (name ?? "").Trim();
        if (kw.Length == 0) return false;
        return FindCommercial(kw) != null || FindExact(kw) != null || FindDecoction(kw) != null
               || FindTransition(kw) != null || FindByName(kw) != null;
    }
}
