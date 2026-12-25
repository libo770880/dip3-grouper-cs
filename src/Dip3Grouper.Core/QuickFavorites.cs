using System.Text.Json.Serialization;

namespace Dip3Grouper;

/// <summary>全局速查 · 一条「我的常用」收藏（字段与 <see cref="QuickHit"/> 对齐，可一键还原跳转）。</summary>
public sealed class QuickFavorite
{
    public string Lib { get; set; } = "";
    public string Title { get; set; } = "";
    public string Code { get; set; } = "";
    public string Sub { get; set; } = "";
    public string Tab { get; set; } = "";
    public string Query { get; set; } = "";
    public string CodeKey { get; set; } = "";
    public string Extra { get; set; } = "";
    public string AddedAt { get; set; } = "";

    /// <summary>去重键：库 + 编码（无编码用名称）+ 区段。</summary>
    [JsonIgnore]
    public string Key => (Lib ?? "") + "|" + (string.IsNullOrWhiteSpace(Code) ? (Title ?? "") : Code) + "|" + (Tab ?? "");

    public static QuickFavorite From(QuickHit h) => new()
    {
        Lib = h.Lib, Title = h.Title, Code = h.Code, Sub = h.Sub,
        Tab = h.Tab, Query = h.Query, CodeKey = h.CodeKey, Extra = h.Extra,
        AddedAt = Js.Iso(),
    };

    public QuickHit ToHit() => new()
    {
        Lib = Lib, LibLabel = QuickSearch.LibLabelOf(Lib), Icon = QuickSearch.IconOf(Lib),
        Title = Title, Code = Code, Sub = Sub,
        Tab = Tab, Query = Query, CodeKey = CodeKey, Extra = Extra,
    };
}

public sealed class QuickFavoritesFile
{
    public string UpdatedAt { get; set; } = "";
    public List<QuickFavorite> Items { get; set; } = new();
}

/// <summary>
/// 全局速查「我的常用」收藏（data/quick-favorites.json，本机私有，不参与数据分发）。
/// 跨五库统一收藏：点结果行右侧 ☆ 收藏，空搜索时直接列出，点一下即跳到对应页定位。
/// </summary>
public sealed class QuickFavoritesStore
{
    public const int MaxItems = 60;
    private readonly object _gate = new();
    private string _filePath = AppPaths.QuickFavoritesFile;

    public List<QuickFavorite> Items { get; private set; } = new();
    public QuickFavoritesStore() => Load();

    public int Count { get { lock (_gate) return Items.Count; } }

    public void UseFile(string path)
    {
        lock (_gate)
        {
            _filePath = string.IsNullOrEmpty(path) ? AppPaths.QuickFavoritesFile : path;
            Load();
        }
    }

    public void Load()
    {
        try
        {
            var f = Js.ReadJsonFile<QuickFavoritesFile>(_filePath);
            Items = f?.Items ?? new List<QuickFavorite>();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[quickfav] quick-favorites.json 解析失败，按空收藏处理: {e.Message}");
            Items = new List<QuickFavorite>();
        }
        Items = Items.Where(i => i != null && !string.IsNullOrWhiteSpace(i.Title)
                                 && QuickSearch.LibLabelOf(i.Lib).Length > 0)
                     .GroupBy(i => i.Key).Select(g => g.First()).Take(MaxItems).ToList();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? AppPaths.DataDir);
        Js.WriteJsonFile(_filePath, new QuickFavoritesFile { UpdatedAt = Js.Iso(), Items = Items });
    }

    public bool Has(QuickHit h) => h != null && Items.Any(i => i.Key == QuickFavorite.From(h).Key);
    public bool Has(string key) => Items.Any(i => i.Key == key);

    /// <summary>切换收藏，返回切换后是否已收藏。</summary>
    public bool Toggle(QuickHit h)
    {
        if (h == null || string.IsNullOrWhiteSpace(h.Title)) return false;
        var fav = QuickFavorite.From(h);
        lock (_gate)
        {
            var old = Items.FirstOrDefault(i => i.Key == fav.Key);
            if (old != null)
            {
                Items.Remove(old);
                Save();
                return false;
            }
            Items.Insert(0, fav);
            if (Items.Count > MaxItems) Items.RemoveRange(MaxItems, Items.Count - MaxItems);
            Save();
            return true;
        }
    }

    /// <summary>按收藏键取消收藏（空搜索展示的「我的常用」行用），返回是否删到。</summary>
    public bool Remove(string key)
    {
        lock (_gate)
        {
            var n = Items.RemoveAll(i => i.Key == key);
            if (n > 0) Save();
            return n > 0;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Items.Clear();
            Save();
        }
    }
}

public sealed class QuickHistoryFile
{
    public string UpdatedAt { get; set; } = "";
    public List<string> Queries { get; set; } = new();
}

/// <summary>全局速查「最近搜索」关键词（data/quick-history.json，本机私有，去重、最多 20 条）。</summary>
public sealed class QuickHistoryStore
{
    public const int MaxItems = 20;
    private readonly object _gate = new();
    private string _filePath = AppPaths.QuickHistoryFile;

    public List<string> Queries { get; private set; } = new();
    public QuickHistoryStore() => Load();

    public int Count { get { lock (_gate) return Queries.Count; } }

    public void UseFile(string path)
    {
        lock (_gate)
        {
            _filePath = string.IsNullOrEmpty(path) ? AppPaths.QuickHistoryFile : path;
            Load();
        }
    }

    public void Load()
    {
        try
        {
            var f = Js.ReadJsonFile<QuickHistoryFile>(_filePath);
            Queries = f?.Queries ?? new List<string>();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[quickhist] quick-history.json 解析失败，按空历史处理: {e.Message}");
            Queries = new List<string>();
        }
        Queries = Queries.Where(q => !string.IsNullOrWhiteSpace(q)).Select(q => q.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxItems).ToList();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? AppPaths.DataDir);
        Js.WriteJsonFile(_filePath, new QuickHistoryFile { UpdatedAt = Js.Iso(), Queries = Queries });
    }

    /// <summary>记录一次实际查询（跳转时调用；空串或单字不记）。</summary>
    public int Add(string query)
    {
        var q = (query ?? "").Trim();
        if (q.Length < 2) return Count;
        lock (_gate)
        {
            Queries.RemoveAll(x => string.Equals(x, q, StringComparison.OrdinalIgnoreCase));
            Queries.Insert(0, q);
            if (Queries.Count > MaxItems) Queries.RemoveRange(MaxItems, Queries.Count - MaxItems);
            try { Save(); }
            catch (Exception e) { Console.Error.WriteLine($"[quickhist] 写 quick-history.json 失败: {e.Message}"); }
            return Queries.Count;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Queries.Clear();
            try { Save(); } catch { }
        }
    }
}
