namespace Dip3Grouper;

/// <summary>一次数据更新差异里的一条明细。</summary>
public sealed class UpdateDiffLine
{
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Change { get; set; } = "更新";
}

/// <summary>一次增量落库的差异摘要（本机私有，不参与数据分发）。</summary>
public sealed class UpdateDiffEntry
{
    public string Time { get; set; } = "";
    public string Source { get; set; } = "data";
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<UpdateDiffLine> Lines { get; set; } = new();

    /// <summary>通知栏/体检页展示的一行摘要。</summary>
    public string OneLine => $"{Time} · {Title}";

    public string FormatText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Title);
        sb.AppendLine(Time + " · " + Summary);
        foreach (var l in Lines.Take(30))
            sb.AppendLine($"  [{l.Change}] {l.Name}" + (string.IsNullOrWhiteSpace(l.Detail) ? "" : " — " + l.Detail));
        return sb.ToString().Trim();
    }
}

public sealed class UpdateDiffFile
{
    public string UpdatedAt { get; set; } = "";
    public List<UpdateDiffEntry> Entries { get; set; } = new();
}

/// <summary>
/// 数据更新差异摘要（data/update-diff.json）：每次增量落库后自动记录「本次改了哪几条」。
/// 覆盖两条真实落库路径：① 后台数据文件更新 / 包导入（<see cref="DataUpdateClient"/> 的 Install）；
/// ② 解读辅导官方增量（<see cref="LixiangUpdate.Apply"/>）。
/// 最近一次摘要在前台通知区提示，完整列表在后台「数据体检」页查看。
/// </summary>
public sealed class UpdateDiffDigestStore
{
    public const int MaxEntries = 20;
    public const int MaxLines = 40;
    private readonly object _gate = new();
    private string _filePath = AppPaths.UpdateDiffFile;
    private string _rootAtLoad = AppPaths.Root;

    public List<UpdateDiffEntry> Entries { get; private set; } = new();
    public UpdateDiffDigestStore() => Load();

    public void UseFile(string path)
    {
        lock (_gate)
        {
            _rootAtLoad = AppPaths.Root;
            _filePath = string.IsNullOrEmpty(path) ? AppPaths.UpdateDiffFile : path;
            Load();
        }
    }

    public UpdateDiffEntry Latest => Entries.Count > 0 ? Entries[0] : null;
    public int Count { get { lock (_gate) return Entries.Count; } }

    public void Load()
    {
        try
        {
            var f = Js.ReadJsonFile<UpdateDiffFile>(_filePath);
            Entries = f?.Entries ?? new List<UpdateDiffEntry>();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[diffdigest] update-diff.json 解析失败，按空记录处理: {e.Message}");
            Entries = new List<UpdateDiffEntry>();
        }
        Entries = Entries.Where(e => e != null && !string.IsNullOrWhiteSpace(e.Title))
                         .Take(MaxEntries).ToList();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? AppPaths.DataDir);
        Js.WriteJsonFile(_filePath, new UpdateDiffFile { UpdatedAt = Js.Iso(), Entries = Entries });
    }

    /// <summary>绿色版换目录时，单例路径跟着 AppPaths.Root 走，避免写到旧目录；不覆盖显式 UseFile 的隔离路径。</summary>
    public void EnsureCurrentRoot()
    {
        if (!string.Equals(_rootAtLoad, AppPaths.Root, StringComparison.OrdinalIgnoreCase)) UseFile(null);
    }

    public void Add(UpdateDiffEntry entry)
    {
        if (entry == null) return;
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(entry.Time)) entry.Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            if (entry.Lines.Count > MaxLines) entry.Lines = entry.Lines.Take(MaxLines).ToList();
            Entries.Insert(0, entry);
            if (Entries.Count > MaxEntries) Entries.RemoveRange(MaxEntries, Entries.Count - MaxEntries);
            try { Save(); }
            catch (Exception e) { Console.Error.WriteLine($"[diffdigest] 写 update-diff.json 失败: {e.Message}"); }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Entries.Clear();
            try { Save(); } catch { }
        }
    }

    /// <summary>全局单例（落库时直接调用，不依赖界面）。</summary>
    public static UpdateDiffDigestStore Shared { get; } = new();

    /// <summary>记录一次数据文件安装结果（由 DataUpdateClient.Install 调用）。</summary>
    public static UpdateDiffEntry RecordData(IEnumerable<(string RelPath, string Label)> staged,
        IReadOnlyList<string> applied, IReadOnlyList<string> failed, string backupDir)
    {
        var appliedSet = new HashSet<string>(applied ?? Array.Empty<string>(), StringComparer.Ordinal);
        var lines = new List<UpdateDiffLine>();
        foreach (var (rel, label) in staged ?? Array.Empty<(string, string)>())
        {
            if (appliedSet.Contains(label))
                lines.Add(new UpdateDiffLine { Name = label, Detail = rel, Change = "更新" });
        }
        foreach (var f in failed ?? Array.Empty<string>())
            lines.Add(new UpdateDiffLine { Name = f, Change = "失败" });

        var entry = new UpdateDiffEntry
        {
            Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            Source = "data",
            Title = $"数据更新 · 成功 {appliedSet.Count} 项" + (failed != null && failed.Count > 0 ? $" · 失败 {failed.Count} 项" : ""),
            Summary = $"共 {lines.Count} 条明细" + (string.IsNullOrEmpty(backupDir) ? "" : $" · 旧文件备份在 _backup/{Path.GetFileName(backupDir)}"),
            Lines = lines,
        };
        Shared.EnsureCurrentRoot();
        Shared.Add(entry);
        return entry;
    }

    /// <summary>记录一次解读辅导官方增量（由 LixiangUpdate.Apply 调用）。</summary>
    public static UpdateDiffEntry RecordJiedu(JieduCheckResult r)
    {
        if (r == null) return null;
        var lines = new List<UpdateDiffLine>();
        foreach (var it in r.Added ?? new List<JieduItem>())
            lines.Add(new UpdateDiffLine { Name = $"第 {it.Issue} 期 · 第 {it.No} 条 {it.Q}", Change = "新增" });
        foreach (var it in r.Updated ?? new List<JieduItem>())
            lines.Add(new UpdateDiffLine { Name = $"第 {it.Issue} 期 · 第 {it.No} 条 {it.Q}", Change = "修订" });
        foreach (var it in r.Removed ?? new List<JieduItem>())
            lines.Add(new UpdateDiffLine { Name = $"第 {it.Issue} 期 · 第 {it.No} 条 {it.Q}", Change = "官方已删·本机保留" });

        var entry = new UpdateDiffEntry
        {
            Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            Source = "jiedu",
            Title = $"解读辅导更新 · 新增 {r.Added?.Count ?? 0} / 修订 {r.Updated?.Count ?? 0}",
            Summary = $"官方原文 {r.RemoteIssues} 期 · 本地 {r.LocalTotal} 条 → 远端 {r.RemoteTotal} 条"
                    + (r.Removed != null && r.Removed.Count > 0 ? $" · 官方删除 {r.Removed.Count} 条（本机未删）" : ""),
            Lines = lines,
        };
        Shared.EnsureCurrentRoot();
        Shared.Add(entry);
        return entry;
    }
}
