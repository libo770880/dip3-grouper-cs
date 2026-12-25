namespace Dip3Grouper;

public sealed class FirstRunGuideFile
{
    public bool Shown { get; set; }
    public string ShownAt { get; set; } = "";
}

/// <summary>
/// 首次启动轻量引导（data/first-run-guide.json，本机私有，不参与数据分发）。
/// 只显示一次；自检 / 诊断分支可 <see cref="Suppress"/> 只内存关闭、不写盘。
/// </summary>
public sealed class FirstRunGuideStore
{
    private readonly object _gate = new();
    private string _filePath = AppPaths.FirstRunGuideFile;
    private bool _suppressed;

    public static FirstRunGuideStore Shared { get; } = new();

    public void Suppress() { lock (_gate) _suppressed = true; }

    public void UseFile(string path)
    {
        lock (_gate)
        {
            _filePath = string.IsNullOrEmpty(path) ? AppPaths.FirstRunGuideFile : path;
            _suppressed = false;
        }
    }

    public bool Shown
    {
        get
        {
            lock (_gate)
            {
                if (_suppressed) return true;
                try
                {
                    var f = Js.ReadJsonFile<FirstRunGuideFile>(_filePath);
                    return f?.Shown == true;
                }
                catch { return false; }
            }
        }
    }

    public bool ShouldShow() => !Shown;

    public void MarkShown()
    {
        lock (_gate)
        {
            if (_suppressed) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath) ?? AppPaths.DataDir);
                Js.WriteJsonFile(_filePath, new FirstRunGuideFile
                {
                    Shown = true,
                    ShownAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                });
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[firstguide] 写 first-run-guide.json 失败: {e.Message}");
            }
        }
    }
}
