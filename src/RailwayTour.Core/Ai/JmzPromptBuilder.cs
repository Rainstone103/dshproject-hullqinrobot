using System.Text;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 截码战的提示词构造。
///
/// 这个游戏的特殊之处：**线索是公开的**，对手全都听得到。
/// 所以 AI 的核心不是「猜」，而是「拿捏分寸」：
///   · 太直白 → 对手也能解出来 → 被拦截
///   · 太隐晦 → 队友也解不出 → 误传
/// 而且历史上给过的所有线索都会累积成对手的推理材料，
/// 所以还要保持「同一关键词的多次提示不能都太像」。
/// </summary>
public static class JmzPromptBuilder
{
    /// <summary>系统提示：只讲规则和策略，不含具体局面。</summary>
    public const string SystemPrompt = """
        你在玩桌游「截码战」（Decrypto）。两队对抗，每队有 4 个固定关键词。

        核心机制：
        - 每队 4 个关键词，编号 1~4，整场不变。
        - 每轮由队内一人当「加密员」，抽一张三位密码（每位 1~4，对应本队关键词编号）。
        - 加密员按密码顺序，为三位各给一条线索，公开说出来（对手也能听到）。
        - 队友（答题代表）要根据线索解出本队密码；对手也会尝试拦截。
        - 拦截对手成功 2 次获胜；本队误传 2 次落败。

        你的目标（作为加密员）：
        给出「队友能解、对手解不出」的线索。这是本游戏唯一的技巧。

        好线索的做法：
        - 抓关键词的**次要特征**，而不是最显眼的那个。比如关键词是「电视」，
          说「遥控器」太直白（对手也能想到），说「客厅」就更好——
          它和电视有稳定关联，但不是唯一答案。
        - 避开和**其他关键词**也能联想的词。如果线索同时像两个关键词，
          队友也会解错。
        - 参考历史上你给同一关键词用过的线索，**不要重复同一路子**，
          否则对手一看就知道这个位置老是同一类提示。
        - 线索要短，2~4 个汉字最好。不要写解释、不要用标点。
        - 绝对不要直接写出关键词本身或它的同义词。

        你作为答题代表时：
        - 结合本队 4 个关键词和线索，推断每位数字。
        - 结合**历史线索记录**：对手前面几轮给过什么提示，能反推他们的关键词。
        - 三位必须是 1~4 且互不相同（密码不会有重复数字）。

        只输出 JSON，不要别的话。
        """;

    /// <summary>把当前局面渲染成用户提示。</summary>
    public static string BuildUserPrompt(JmzSnapshot snap, IReadOnlyList<string>? history = null)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"第 {snap.Round} 轮（最多 {snap.MaxRound} 轮）");
        sb.AppendLine($"我是 {(snap.MyTeam == "red" ? "🔴红队" : "🔵蓝队")} {snap.MySeat} 号");
        sb.AppendLine();

        // 比分
        var mine = snap.MyTeam == "red" ? snap.Score.Red : snap.Score.Blue;
        var theirs = snap.MyTeam == "red" ? snap.Score.Blue : snap.Score.Red;
        sb.AppendLine("【比分】");
        sb.AppendLine($"- 我方：截码成功 {mine.Intercepts}/2 · 误传 {mine.Mistakes}/2");
        sb.AppendLine($"- 对手：截码成功 {theirs.Intercepts}/2 · 误传 {theirs.Mistakes}/2");
        if (mine.Mistakes >= 1)
            sb.AppendLine("⚠ 我方已误传 1 次，再错一次就输了，线索必须让队友能懂。");
        if (theirs.Intercepts >= 1)
            sb.AppendLine("⚠ 对手已拦截 1 次，他们的推理很准，线索要更隐蔽。");
        sb.AppendLine();

        // 关键词
        sb.AppendLine("【我方关键词（整场不变）】");
        foreach (var k in snap.Keywords.OrderBy(x => x.Index))
            sb.AppendLine($"{k.Index} = {k.Word}");
        sb.AppendLine();

        // 加密员视角：有密码
        if (snap.IsEncryptor && snap.Code.Count == 3)
        {
            sb.AppendLine("【本轮密码（仅你可见）】");
            sb.AppendLine(string.Join(" - ", snap.Code));
            sb.AppendLine();
            sb.AppendLine("按顺序三位分别要暗示：");
            for (var i = 0; i < 3; i++)
            {
                var w = snap.WordOf(snap.Code[i]);
                sb.AppendLine($"  第 {i + 1} 条 → 第 {snap.Code[i]} 号关键词「{w}」");
            }
            sb.AppendLine();
        }

        // 已填的线索（可能是队友填的？不，是本轮自己填到一半）
        var filled = snap.ClueInputs.Where(c => !string.IsNullOrWhiteSpace(c.Value)).ToList();
        if (filled.Count > 0 && snap.IsEncryptor)
        {
            sb.AppendLine("【我已经填了一部分】");
            foreach (var c in filled)
                sb.AppendLine($"  第 {c.Index + 1} 条：{c.Value}");
            sb.AppendLine();
        }

        // 本轮双方线索（解码阶段用）
        if (snap.MyClues.Count > 0 || snap.OpponentClues.Count > 0)
        {
            sb.AppendLine("【本轮线索】");
            if (snap.MyClues.Count > 0)
                sb.AppendLine($"我方：{string.Join(" / ", snap.MyClues)}");
            if (snap.OpponentClues.Count > 0)
                sb.AppendLine($"对手：{string.Join(" / ", snap.OpponentClues)}");
            sb.AppendLine();
        }

        // 历史记录
        if (history is { Count: > 0 })
        {
            sb.AppendLine("【历史线索记录（重要推理材料）】");
            foreach (var h in history)
                sb.AppendLine(h);
            sb.AppendLine();
        }

        // 任务
        if (snap.Phase == "WriteClues" && snap.IsEncryptor)
        {
            sb.AppendLine("【现在要做】你是加密员，给三条线索。");
            sb.AppendLine("要求：队友能解出、对手解不出；短（2~4 字）；不要直接说关键词。");
            sb.AppendLine("""
                {"clues": ["线索1", "线索2", "线索3"], "reasoning": "为什么这三条既能传达到、又不容易被拦截"}
                """);
        }
        else if (snap.Phase == "Decode" && snap.IsDecoder)
        {
            sb.AppendLine("【现在要做】你是答题代表，解出我方密码。");
            sb.AppendLine("按线索顺序给出三位数字（1~4，互不相同）。");
            sb.AppendLine("""
                {"code": [4, 3, 2], "reasoning": "每条线索对应哪个关键词的判断依据"}
                """);
        }

        return sb.ToString();
    }

    /// <summary>把一轮的线索整理成历史记录行。</summary>
    public static string FormatHistoryLine(JmzSnapshot snap)
    {
        var parts = new List<string>();
        if (snap.MyClues.Count > 0)
            parts.Add($"我方[{(snap.MyTeam == "red" ? "红" : "蓝")}]{string.Join(" / ", snap.MyClues)}");
        if (snap.OpponentClues.Count > 0)
            parts.Add($"对手[{(snap.MyTeam == "red" ? "蓝" : "红")}]{string.Join(" / ", snap.OpponentClues)}");
        return $"第{snap.Round}轮 " + string.Join("  ", parts);
    }
}
