using System.Text.Json.Serialization;

namespace Dip3Grouper;

/// <summary>单条分组历史的一条记录（最近的在最前）。</summary>
public sealed class GroupHistoryItem
{
    /// <summary>时间戳，如 2026-12-20 11:52</summary>
    public string Time { get; set; } = "";
    public string MainDiag { get; set; } = "";
    public string OtherDiags { get; set; } = "";
    public string MainProc { get; set; } = "";
    public string OtherProcs { get; set; } = "";
    public string Age { get; set; } = "";
    public string AgeUnit { get; set; } = "岁";
    public string BirthWeight { get; set; } = "";
    public bool UseMapping { get; set; }

    // 当次分组结果（只存展示用的少量字段，便于列表一眼看清分到哪）
    public bool Matched { get; set; }
    public string GroupType { get; set; } = "";
    public string GroupTypeCode { get; set; } = "";
    public int? Seq { get; set; }
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";

    /// <summary>去重键：一次病案录入（含全部选项）唯一，用于同一病案重复分组只保留最新一条。</summary>
    [JsonIgnore]
    public string Key => string.Join("|", new[]
    {
        (MainDiag ?? "").Trim(), (OtherDiags ?? "").Trim(), (MainProc ?? "").Trim(), (OtherProcs ?? "").Trim(),
        (Age ?? "").Trim(), (AgeUnit ?? "").Trim(), (BirthWeight ?? "").Trim(), UseMapping ? "1" : "0",
    }).ToUpperInvariant();

    /// <summary>列表主行：诊断 + 手术（空位省略）</summary>
    [JsonIgnore]
    public string Headline
    {
        get
        {
            var d = (MainDiag ?? "").Trim();
            var p = (MainProc ?? "").Trim();
            if (d.Length > 0 && p.Length > 0) return $"{d} · {p}";
            if (d.Length > 0) return d;
            if (p.Length > 0) return p;
            return "（空）";
        }
    }

    /// <summary>列表次行：分到的病种 / 未入组原因</summary>
    [JsonIgnore]
    public string ResultText => Matched
        ? $"{(string.IsNullOrEmpty(GroupType) ? "入组" : GroupType)} · #{Seq} {Name}".Trim()
        : string.IsNullOrEmpty(Reason) ? "未入组" : $"未入组 · {Reason}";

    [JsonIgnore] public bool IsMatched => Matched;
    [JsonIgnore] public bool IsMiss => !Matched;
    /// <summary>列表里结果文字的色键（命中=主色，未入组=警示色）</summary>
    [JsonIgnore] public string ResultTone => Matched ? "Accent" : "Warn";
}

public sealed class GroupHistoryFile
{
    public string UpdatedAt { get; set; } = "";
    public List<GroupHistoryItem> Items { get; set; } = new();
}

/// <summary>
/// 单条分组历史（data/group-history.json，本机私有、不进数据分发白名单）。
///
/// <para>最多保留 <see cref="MaxItems"/> 条，最近的在最前；同一病案（诊断 / 手术 / 年龄 / 映射选项完全一致）
/// 再次分组时把旧记录提到最前并更新，不会刷屏。存取沿用 <see cref="DezhouFavoritesStore"/> 的失败兜底：
/// 文件损坏时按空历史处理并保留原文件（下次写入前由调用方决定是否覆盖）。</para>
/// </summary>
public sealed class GroupHistoryStore
{
    public const int MaxItems = 50;

    private readonly object _gate = new();
    private string _filePath = AppPaths.GroupHistoryFile;

    public List<GroupHistoryItem> Items { get; private set; } = new();

    public GroupHistoryStore() => Load();

    /// <summary>自检 / 隔离目录用：换一个存储文件并重新载入（不传则回到默认路径）</summary>
    public void UseFile(string path)
    {
        lock (_gate)
        {
            _filePath = string.IsNullOrEmpty(path) ? AppPaths.GroupHistoryFile : path;
            Load();
        }
    }

    public int Count
    {
        get { lock (_gate) return Items.Count; }
    }

    public void Load()
    {
        try
        {
            var f = Js.ReadJsonFile<GroupHistoryFile>(_filePath);
            Items = f?.Items ?? new List<GroupHistoryItem>();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[history] group-history.json 解析失败，按空历史处理: {e.Message}");
            Items = new List<GroupHistoryItem>();
        }
        Items = Items.Where(i => i != null && ((i.MainDiag ?? "").Trim().Length > 0
                                              || (i.MainProc ?? "").Trim().Length > 0
                                              || (i.OtherDiags ?? "").Trim().Length > 0)).ToList();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? AppPaths.DataDir);
        Js.WriteJsonFile(_filePath, new GroupHistoryFile { UpdatedAt = Js.Iso(), Items = Items });
    }

    /// <summary>
    /// 记录一次分组：同一病案去重并提到最前，超出 <see cref="MaxItems"/> 截断，立即落盘。
    /// 返回落盘后的条数。
    /// </summary>
    public int Add(GroupHistoryItem item)
    {
        if (item == null) return Count;
        // 空诊断也允许（只填了手术时）
        if ((item.MainDiag ?? "").Trim().Length == 0 && (item.MainProc ?? "").Trim().Length == 0
            && (item.OtherDiags ?? "").Trim().Length == 0 && (item.OtherProcs ?? "").Trim().Length == 0)
            return Count;
        lock (_gate)
        {
            var key = item.Key;
            Items.RemoveAll(x => x.Key == key);
            Items.Insert(0, item);
            if (Items.Count > MaxItems) Items.RemoveRange(MaxItems, Items.Count - MaxItems);
            try { Save(); }
            catch (Exception e) { Console.Error.WriteLine($"[history] 写 group-history.json 失败: {e.Message}"); }
            return Items.Count;
        }
    }

    /// <summary>删除一条（按去重键或引用），返回是否删到。</summary>
    public bool Remove(GroupHistoryItem item)
    {
        if (item == null) return false;
        lock (_gate)
        {
            var n = Items.Remove(item);
            if (n) { try { Save(); } catch { } }
            return n;
        }
    }

    /// <summary>清空历史并落盘。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            Items.Clear();
            try { Save(); } catch { }
        }
    }
}
