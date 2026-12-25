namespace Dip3Grouper;

/// <summary>一条「医疗服务项目支付目录」（德医保发〔2026〕32号）记录，按 15 位项目编码与物价库对齐。</summary>
public sealed class PayCatalogItem
{
    /// <summary>原表主项序号（同一主项的加收/扩展子项为空）</summary>
    public string Seq { get; set; } = "";
    public string Category { get; set; } = "";
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>是否医保支付：是 / 否</summary>
    public string Insured { get; set; } = "";
    /// <summary>支付类别：甲 / 乙 / *（最高支付限额）</summary>
    public string PayClass { get; set; } = "";
    /// <summary>自付比例原文，如「职工5%，居民20%」「100%」</summary>
    public string SelfPay { get; set; } = "";
    /// <summary>备注（限定支付范围 / 过渡期 / 最高支付限额说明）</summary>
    public string Note { get; set; } = "";

    public bool Covered => Insured == "是";
    public bool Transition => Note.Contains("过渡期");
    public bool Capped => PayClass == "*";
    public bool Limited => !string.IsNullOrEmpty(Note) && !Transition;

    public string PayClassText => !Covered ? "不予支付"
        : PayClass == "甲" ? "甲类"
        : PayClass == "乙" ? "乙类"
        : PayClass == "*" ? "限额支付"
        : "—";

    /// <summary>一句话支付结论（列表/详情/解释单共用）</summary>
    public string Summary => !Covered
        ? (Transition ? "医保不予支付 · 过渡期至 2027-12-31" : "医保不予支付")
        : (Capped ? $"最高支付限额（自付 {SelfPay}）"
            : PayClass == "甲" ? "甲类 · 不设个人先自付"
            : PayClass == "乙" ? $"乙类 · 个人先自付 {SelfPay}"
            : $"自付 {SelfPay}");

    public string SearchText => $"{Code} {Name} {Category} {Note}";
}

public sealed class PayCatalogMeta
{
    public string Doc { get; set; } = "";
    public string Exec { get; set; } = "";
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public int Total { get; set; }
}

public sealed class PayCatalogFile
{
    public PayCatalogMeta Meta { get; set; } = new();
    public List<PayCatalogItem> Items { get; set; } = new();
}

/// <summary>支付目录统计（页面顶部与差异清单用）。</summary>
public sealed class PayStat
{
    public int Total { get; set; }
    public int Covered { get; set; }
    public int NotCovered { get; set; }
    public int Jia { get; set; }
    public int Yi { get; set; }
    public int Capped { get; set; }
    public int Transition { get; set; }
    public int Limited { get; set; }
    public int Categories { get; set; }
}

/// <summary>支付目录 × 物价库的比对结果。</summary>
public sealed class PayPriceDiff
{
    public int PriceTotal { get; set; }
    public int PayTotal { get; set; }
    public int Matched { get; set; }
    public List<PayCatalogItem> PayOnly { get; set; } = new();
    public List<DezhouPriceItem> PriceOnly { get; set; } = new();
    /// <summary>同一编码在两边「是否医保支付」口径不一致的条目</summary>
    public List<(DezhouPriceItem Price, PayCatalogItem Pay)> Conflicts { get; set; } = new();
}

/// <summary>
/// 德州市基本医疗保险、生育保险医疗服务项目支付目录（第一批）查询库。
///
/// <para>数据文件 <c>data/dezhou-pay.json</c>（德医保发〔2026〕32号，2027-01-01 执行）。
/// 与 <see cref="DezhouPriceStore"/> 是**双轨**：物价库管「收多少」，本库管「医保付不付、
/// 甲乙类、先自付、限定支付范围、过渡期、最高支付限额」，两边按 15 位项目编码精确 join，
/// 互不覆盖。文件不存在时静默空库，不影响其它页面。</para>
/// </summary>
public class PayCatalogStore
{
    public PayCatalogMeta Meta { get; private set; } = new();
    public List<PayCatalogItem> Items { get; private set; } = new();
    public bool HasData => Items.Count > 0;

    private Dictionary<string, PayCatalogItem> _byCode;
    private readonly object _gate = new();

    public PayCatalogStore() => Load();

    public void Load()
    {
        lock (_gate)
        {
            try
            {
                var d = Js.ReadJsonFile<PayCatalogFile>(AppPaths.DezhouPayFile);
                Meta = d?.Meta ?? new PayCatalogMeta();
                Items = d?.Items ?? new List<PayCatalogItem>();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[pay] dezhou-pay.json 解析失败，使用空库: {e.Message}");
                Items = new List<PayCatalogItem>();
            }
            _byCode = null;
        }
    }

    public PayCatalogItem Find(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var map = _byCode;
        if (map == null)
        {
            map = new Dictionary<string, PayCatalogItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in Items)
                if (!string.IsNullOrEmpty(it.Code)) map[it.Code] = it;
            _byCode = map;
        }
        return map.TryGetValue(code.Trim(), out var hit) ? hit : null;
    }

    public PayStat Stat()
    {
        var s = new PayStat { Total = Items.Count };
        var cats = new HashSet<string>();
        foreach (var it in Items)
        {
            if (it.Covered) s.Covered++; else s.NotCovered++;
            if (it.PayClass == "甲") s.Jia++;
            else if (it.PayClass == "乙") s.Yi++;
            else if (it.PayClass == "*") s.Capped++;
            if (it.Transition) s.Transition++;
            if (it.Limited) s.Limited++;
            if (!string.IsNullOrEmpty(it.Category)) cats.Add(it.Category);
        }
        s.Categories = cats.Count;
        return s;
    }

    /// <summary>按编码 / 名称 / 类别 / 备注检索（编码完全命中排最前）。</summary>
    public List<PayCatalogItem> Search(string q, int max = 80)
    {
        var kw = (q ?? "").Trim();
        if (kw.Length == 0) return new List<PayCatalogItem>();
        var exact = new List<PayCatalogItem>();
        var name = new List<PayCatalogItem>();
        var other = new List<PayCatalogItem>();
        foreach (var it in Items)
        {
            if (it.Code.Equals(kw, StringComparison.OrdinalIgnoreCase)) exact.Add(it);
            else if (it.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)) name.Add(it);
            else if (it.Category.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || it.Note.Contains(kw, StringComparison.OrdinalIgnoreCase)
                     || PinyinHelper.PyMatch(it.Name, kw)) other.Add(it);
        }
        var all = new List<PayCatalogItem>(exact.Count + name.Count + other.Count);
        all.AddRange(exact); all.AddRange(name); all.AddRange(other);
        return all.Count > max ? all.GetRange(0, max) : all;
    }

    /// <summary>与物价库按编码比对：能对上多少、各自独有的、以及「是否医保支付」口径冲突的。</summary>
    public PayPriceDiff Compare(IReadOnlyList<DezhouPriceItem> prices)
    {
        var diff = new PayPriceDiff { PriceTotal = prices?.Count ?? 0, PayTotal = Items.Count };
        var priceByCode = new Dictionary<string, DezhouPriceItem>(StringComparer.OrdinalIgnoreCase);
        if (prices != null)
            foreach (var p in prices)
                if (!string.IsNullOrEmpty(p.Code)) priceByCode[p.Code.Trim()] = p;
        var payCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in Items)
        {
            if (priceByCode.TryGetValue(it.Code, out var p))
            {
                diff.Matched++;
                payCodes.Add(it.Code);
                var priceInsured = (p.Insurance ?? "").Trim();
                if ((priceInsured == "是" || priceInsured == "否") && priceInsured != it.Insured)
                    diff.Conflicts.Add((p, it));
            }
            else diff.PayOnly.Add(it);
        }
        if (prices != null)
            foreach (var p in prices)
                if (!string.IsNullOrEmpty(p.Code) && !payCodes.Contains(p.Code)) diff.PriceOnly.Add(p);
        return diff;
    }
}
