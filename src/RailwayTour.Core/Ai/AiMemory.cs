using System.Text;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 每个 AI 独立的「临时笔记 + 对话上下文」。
///
/// 设计目标（用户要求）：
///   · 每个 AI 单独存上下文，互不干扰
///   · 笔记是临时的，最多 512 KiB
///   · 上下文用到 80% 就压缩（把早期对话压成笔记，腾出空间）
///
/// 为什么不用纯滑动窗口：
/// 直接丢弃早期对话会让 AI 忘掉自己的计划（「我要攒 6 张蓝修长路」），
/// 压缩进笔记才能保留跨回合的策略记忆。
///
/// 每条 AI 实例一份，不是共享的。
/// </summary>
public sealed class AiMemory
{
    /// <summary>笔记上限：512 KiB（用户指定）。</summary>
    public const int MaxNotesBytes = 512 * 1024;

    /// <summary>上下文占用达到这个比例就压缩。</summary>
    public const double CompactThreshold = 0.80;

    /// <summary>估算 token 用的近似系数：中文约 1.5 字节/token，英文约 4 字符/token。</summary>
    private const double BytesPerToken = 3.0;

    private readonly List<ChatTurn> _turns = new();
    private readonly StringBuilder _notes = new();
    private readonly object _lock = new();

    /// <summary>这个 AI 的名字（日志/调试用）。</summary>
    public string Owner { get; }

    /// <summary>模型上下文窗口（token）。0 表示未知，用保守默认值。</summary>
    public int ContextWindow { get; }

    /// <summary>已经压缩过几次。</summary>
    public int CompactCount { get; private set; }

    public AiMemory(string owner, int contextWindow)
    {
        Owner = owner;
        // 未知时按 32K 保守估：宁可早压缩，也别超窗口被截断
        ContextWindow = contextWindow > 0 ? contextWindow : 32_000;
    }

    /// <summary>当前保留的对话轮数。</summary>
    public int TurnCount { get { lock (_lock) return _turns.Count; } }

    /// <summary>笔记当前字节数。</summary>
    public int NotesBytes { get { lock (_lock) return Encoding.UTF8.GetByteCount(_notes.ToString()); } }

    /// <summary>笔记全文（给 prompt 用）。</summary>
    public string Notes { get { lock (_lock) return _notes.ToString(); } }

    /// <summary>最近的对话轮（只读快照）。</summary>
    public IReadOnlyList<ChatTurn> Turns { get { lock (_lock) return _turns.ToList(); } }

    /// <summary>
    /// 估算当前上下文占窗口的多少（0～1）。
    ///
    /// 只估「我这边产生的」部分：system + 笔记 + 对话。
    /// 用户 prompt 每轮都会重新拼，不计入这里。
    /// </summary>
    public double UsageRatio(int systemPromptChars, int userPromptChars)
    {
        lock (_lock)
        {
            var bytes = Encoding.UTF8.GetByteCount(_notes.ToString())
                        + systemPromptChars
                        + userPromptChars;

            foreach (var t in _turns)
                bytes += Encoding.UTF8.GetByteCount(t.Text) + t.Speaker.Length + 8;

            var tokens = bytes / BytesPerToken;
            return Math.Clamp(tokens / ContextWindow, 0, 1);
        }
    }

    /// <summary>记一轮对话（AI 自己的动作 + 结果）。</summary>
    public void AddTurn(string speaker, string text)
    {
        lock (_lock)
        {
            _turns.Add(new ChatTurn(speaker, text));
        }
    }

    /// <summary>
    /// 把一条结论写进笔记（长期保留）。
    /// 超出 512 KiB 时丢最早的条目。
    /// </summary>
    public void AddNote(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        lock (_lock)
        {
            _notes.AppendLine($"- {line.Trim()}");
            TrimNotes();
        }
    }

    /// <summary>
    /// 压缩上下文：把早期对话折叠成简短摘要，只留最近几轮。
    ///
    /// 注意：压缩**不碰笔记**。笔记是 AI 自己记重点用的草稿本，
    /// 这里只是把过长的对话历史截短，两者是独立的两件事。
    /// </summary>
    public CompactResult Compact(int keepRecent = 6)
    {
        lock (_lock)
        {
            if (_turns.Count <= keepRecent)
                return new CompactResult(false, 0, NotesBytes, "对话太少，无需压缩");

            var dropCount = _turns.Count - keepRecent;

            // 把被丢弃的对话压成一行摘要，塞回对话区最前面。
            // 不写进笔记——笔记由 AI 自己决定记什么。
            var summary = Summarize(_turns.Take(dropCount).ToList());
            _turns.RemoveRange(0, dropCount);

            if (!string.IsNullOrWhiteSpace(summary))
                _turns.Insert(0, new ChatTurn("摘要", summary));

            CompactCount++;

            return new CompactResult(true, dropCount, NotesBytes,
                $"压缩 {dropCount} 轮早期对话");
        }
    }

    /// <summary>把多轮对话压成一行摘要（插回对话区，避免上下文无限增长）。</summary>
    private static string Summarize(IReadOnlyList<ChatTurn> turns)
    {
        if (turns.Count == 0) return string.Empty;

        // 同类动作合并计数，别逐条抄
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in turns)
        {
            var key = ExtractAction(t.Text);
            counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
        }

        var parts = counts
            .OrderByDescending(k => k.Value)
            .Take(6)
            .Select(k => $"{k.Key}×{k.Value}");

        return $"前 {turns.Count} 步：{string.Join("；", parts)}";
    }

    /// <summary>从一轮文本里抽出「做了什么」，用于摘要归类。</summary>
    private static string ExtractAction(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "无动作";

        // 取第一行、去掉时间戳和昵称前缀
        var first = text.Split('\n')[0].Trim();
        if (first.Length > 40) first = first[..40];
        return first;
    }

    /// <summary>笔记超过 512 KiB 时丢最早的条目。</summary>
    private void TrimNotes()
    {
        while (Encoding.UTF8.GetByteCount(_notes.ToString()) > MaxNotesBytes && _notes.Length > 0)
        {
            var s = _notes.ToString();
            var idx = s.IndexOf('\n');
            if (idx < 0) { _notes.Clear(); break; }
            _notes.Clear();
            _notes.Append(s[(idx + 1)..]);
        }
    }

    /// <summary>清空（新对局开始时）。</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _turns.Clear();
            _notes.Clear();
            CompactCount = 0;
        }
    }

    public readonly record struct CompactResult(
        bool Compacted, int DroppedTurns, int NotesBytes, string Message);
}
