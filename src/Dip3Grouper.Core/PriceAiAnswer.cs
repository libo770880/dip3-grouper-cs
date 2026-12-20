using System.Text.RegularExpressions;

namespace Dip3Grouper;

/// <summary>回答渲染的一块：标题 / 要点 / 正文。</summary>
public sealed class PriceAiBlock
{
    public string Kind { get; set; } = "paragraph";   // heading / bullet / paragraph
    public string Text { get; set; } = "";
}

/// <summary>
/// 模型回答的纯文本后处理：去掉泄漏出来的思考过程，再切成适合界面显示的块。
///
/// <para>DeepSeek V4 等模型默认开启思考模式，思维链放在 reasoning_content 里；
/// 但部分兼容服务会把「The user wants... / Evidence: ...」当作 content 回传。
/// 这里做第二道防线：即使客户端关闭思考模式失败，也不把思维链与证据复述摆到回答气泡里。</para>
/// </summary>
public static class PriceAiAnswer
{
    private static readonly Regex ThinkBlock = new(@"(?is)<think\b[^>]*>.*?</think\s*>", RegexOptions.Compiled);

    // 明显的英文思考开头：只要是回答开头的连续几行，一律不展示。
    private static readonly Regex ThinkingLine = new(
        @"(?i)^\s*(the user wants|user wants|let me\b|i need to\b|i should\b|i'll\b|i will\b|first[, ]|so[, ]|ok[, ]|we need\b|evidence\s*:|reasoning\s*:|thought\s*(process)?\s*:)",
        RegexOptions.Compiled);

    // 「Evidence:」这类分界行，以及其后列出来的证据复述行。
    private static readonly Regex EvidenceHeader = new(
        @"(?i)^\s*(evidence|reasoning|thoughts?|thought process|思考过程|思维链)\s*[:：]\s*$",
        RegexOptions.Compiled);

    private static readonly Regex EvidenceItem = new(
        @"^\s*(-\s|[•·]\s|\[[GJP]\d+\]|\d+[.)、]\s)",
        RegexOptions.Compiled);

    private static readonly Regex Heading = new(
        @"^\s*(结论|总结|总览|整体结论|核心结论|解读|依据|证据依据|依据与引用|需要注意|注意事项|注意|收费与临床注意事项|收费与临床提示|收费提醒|临床提示|使用建议)\s*[:：]?\s*(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex Circled = new(@"^\s*([①②③④⑤⑥⑦⑧⑨⑩])\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex MdHeading = new(@"^\s*#{1,6}\s*(.+?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex Dashed = new(@"^\s*[-*•·]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"^\s*\d+[.)、]\s*(.+)$", RegexOptions.Compiled);

    /// <summary>
    /// 清洗回答：剥掉 &lt;think&gt; 标签、开头的英文思维链、Evidence 证据复述块。
    /// 只做保守删除；拿不准的内容原样保留，避免把正式结论洗掉。
    /// </summary>
    public static string Clean(string raw)
    {
        var s = (raw ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (s.Length == 0) return "";

        s = ThinkBlock.Replace(s, "").Trim();
        var open = s.IndexOf("<think", StringComparison.OrdinalIgnoreCase);
        if (open >= 0) s = s[..open].Trim();
        if (s.Length == 0) return "";

        // 模型爱把小标题写成 **总览** / __依据__；气泡是纯文本渲染，必须先剥掉强调标记，
        // 否则用户看到的是星号而不是标题（截图中「**① 项目性质…**」即此问题）。
        s = Regex.Replace(s, @"\*\*(.+?)\*\*", "$1");
        s = Regex.Replace(s, @"__(.+?)__", "$1");
        s = s.Replace("**", "").Replace("__", "");
        // 同理剥掉行首的 Markdown 标题井号（## 需要注意 → 需要注意）。
        s = Regex.Replace(s, @"(?m)^[ \t]*#{1,6}[ \t]*", "");

        var lines = s.Split('\n').ToList();

        // 找到 Evidence: 这类分界行：它前面像思考过程的行 + 它自身 + 紧随其后的证据复述行都不展示。
        var ev = lines.FindIndex(l => EvidenceHeader.IsMatch(l));
        if (ev >= 0)
        {
            var kept = new List<string>();
            for (var k = 0; k < ev; k++)
                if (!ThinkingLine.IsMatch(lines[k])) kept.Add(lines[k]);
            var j = ev + 1;
            while (j < lines.Count && EvidenceItem.IsMatch(lines[j])) j++;
            kept.AddRange(lines.Skip(j));
            lines = kept;
        }

        // 没有 Evidence 分界行时，也剥掉开头的英文思考句，直到第一行中文/正式标题。
        while (lines.Count > 0 && ThinkingLine.IsMatch(lines[0])) lines.RemoveAt(0);

        var result = string.Join("\n", lines).Trim();
        if (result.Length == 0)
            return "模型只复述了证据，未给出正式结论。请点「查看引用」逐条核对原文，或换个模型重试。";
        return result;
    }

    /// <summary>把清洗后的回答切成标题 / 要点 / 正文块，供界面逐块渲染。</summary>
    public static List<PriceAiBlock> ParseBlocks(string text)
    {
        var blocks = new List<PriceAiBlock>();
        var s = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        var paragraph = new List<string>();

        void Flush()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new PriceAiBlock { Kind = "paragraph", Text = string.Join("\n", paragraph).Trim() });
            paragraph.Clear();
        }

        foreach (var raw in s.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { Flush(); continue; }

            var mh = MdHeading.Match(line);
            if (mh.Success)
            {
                Flush();
                blocks.Add(new PriceAiBlock { Kind = "heading", Text = mh.Groups[1].Value.Trim() });
                continue;
            }

            var h = Heading.Match(line);
            if (h.Success)
            {
                Flush();
                blocks.Add(new PriceAiBlock { Kind = "heading", Text = h.Groups[1].Value });
                var rest = h.Groups[2].Value.Trim();
                if (rest.Length > 0) paragraph.Add(rest);
                continue;
            }

            var c = Circled.Match(line);
            if (c.Success)
            {
                Flush();
                // 「① 项目性质…」整行就是一个小标题，不要把序号和标题拆成两行。
                var rest = c.Groups[2].Value.Trim();
                blocks.Add(new PriceAiBlock
                {
                    Kind = "heading",
                    Text = rest.Length > 0 ? c.Groups[1].Value + " " + rest : c.Groups[1].Value,
                });
                continue;
            }

            var d = Dashed.Match(line);
            if (d.Success) { Flush(); blocks.Add(new PriceAiBlock { Kind = "bullet", Text = d.Groups[1].Value.Trim() }); continue; }

            var n = Numbered.Match(line);
            if (n.Success) { Flush(); blocks.Add(new PriceAiBlock { Kind = "bullet", Text = n.Groups[1].Value.Trim() }); continue; }

            paragraph.Add(line);
        }
        Flush();
        return blocks;
    }
}
