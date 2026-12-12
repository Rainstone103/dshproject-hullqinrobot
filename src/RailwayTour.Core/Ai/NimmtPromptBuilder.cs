using System.Text;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>给大模型看的牛头王提示词。</summary>
public static class NimmtPromptBuilder
{
    public const string SystemPrompt = """
        你在玩桌游「牛头王」（6 nimmt! / Take 5）。你的目标是**让自己的牛头总数最少**。

        规则：
        1. 桌面有 4 行牌，每行最多 5 张。
        2. 每人暗选一张手牌，所有人同时翻开。
        3. 按牌面数字从小到大依次放置：
           - 放到「行尾小于这张牌」且行尾最大的那一行（紧贴着的那一行）。
           - 如果这张牌比所有行尾都小，必须选择吃下任意一整行，然后把它放到那一行。
           - 如果那一行已经有 5 张，就把整行吃下（计入你的牛头），这张牌成为该行新的第一张。
        4. 牌面牛头数：55 = 7 个；个位是 5 = 2 个；个位是 0 = 3 个；十位个位相同（11/22/…）= 5 个；其余 = 1 个。
        5. 一局结束后牛头最少的人赢。

        策略要点：
        - 优先把牌接到差值最小的行，不给自己留下被插队的空间。
        - 尽量别当第 6 张（吃下整行）。
        - 实在要吃，挑牛头最少的那一行。
        - 注意哪一行快满了：你放第 5 张不吃，但下一个接的人会吃。

        ⚠️ 极其重要：
        - **不要写任何推理过程、解释或思考文字。**
        - 你的整条回复必须只有一行 JSON，别的什么都不能有。
        - 正确示范：{"op":"ChooseCard","card":42,"reasoning":"差值最小"}
        - 需要吃行时：{"op":"TakeRow","row":0,"reasoning":"牛头最少"}
        """;

    public static string BuildUserPrompt(NimmtSnapshot snap, IReadOnlyList<string>? history = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"第 {snap.Round} 轮 · 你的牛头 {snap.MyBulls} 🐮");
        sb.AppendLine();

        sb.AppendLine("【桌面 4 行】");
        foreach (var r in snap.Rows.OrderBy(r => r.Index))
        {
            var cards = r.Cards.Count > 0 ? string.Join(" ", r.Cards) : "（空）";
            sb.AppendLine($"  行{r.Index + 1}：{cards}   行尾={r.Last}  牛头={r.Bulls}🐮  已放 {r.Cards.Count}/5");
        }
        sb.AppendLine();

        sb.AppendLine($"【你的手牌 {snap.Hand.Count} 张】");
        foreach (var c in snap.Hand)
        {
            var bulls = NimmtCard.Bulls(c);
            sb.AppendLine($"  {c}（{bulls}🐮）");
        }
        sb.AppendLine();

        sb.AppendLine("【每张手牌会落到哪】");
        foreach (var c in snap.Hand)
        {
            sb.AppendLine("  " + DescribeCard(snap, c));
        }
        sb.AppendLine();

        if (snap.MustTakeRow)
            sb.AppendLine("⚠ 你手里所有牌都比最小行尾还小，必须吃一行。请用 TakeRow。");
        else
            sb.AppendLine("请选一张牌打出。");

        if (history is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("【最近几步】");
            foreach (var h in history.TakeLast(6)) sb.AppendLine("  " + h);
        }

        return sb.ToString();
    }

    private static string DescribeCard(NimmtSnapshot snap, int card)
    {
        var rows = snap.Rows.Where(r => r.Last > 0).ToList();
        if (rows.Count == 0) return $"{card}：桌面还没有行";

        NimmtRow? target = null;
        foreach (var r in rows)
        {
            if (r.Last >= card) continue;
            if (target == null || r.Last > target.Last) target = r;
        }

        if (target == null)
        {
            var cheapest = rows.OrderBy(r => r.Bulls).First();
            return $"{card}：接不上任何行 → 必须吃一行（建议吃第 {cheapest.Index + 1} 行，{cheapest.Bulls}🐮）";
        }

        if (target.Cards.Count >= 5)
            return $"{card}：接到第 {target.Index + 1} 行（已满 5 张）→ 会吃下 {target.Bulls}🐮";

        var gap = card - target.Last;
        return $"{card}：接第 {target.Index + 1} 行（行尾 {target.Last}，差 {gap}，放后 {target.Cards.Count + 1}/5）";
    }

    /// <summary>
    /// 把模型返回的内容解析成动作。
    ///
    /// 现实情况：即使提示词说了「只输出 JSON」，推理模型仍会先写一大段思考，
    /// 有时 JSON 出现在思考中间，有时末尾才出现。
    /// 所以这里要**扫描全文找第一个合法 JSON 对象**，而不是要求整条回复就是 JSON。
    /// </summary>
    public static NimmtAction? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // 从每个 '{' 起尝试解析，返回第一个能解析出动作的
        for (var start = raw.IndexOf('{'); start >= 0; start = raw.IndexOf('{', start + 1))
        {
            var action = TryParseFrom(raw, start);
            if (action != null) return action;
        }

        return null;
    }

    private static NimmtAction? TryParseFrom(string raw, int start)
    {
        // 逐个 '}' 回退尝试，找到最短的合法 JSON 片段
        for (var end = raw.IndexOf('}', start); end > start; end = raw.IndexOf('}', end + 1))
        {
            var slice = raw[start..(end + 1)];
            var act = TryParseObject(slice);
            if (act != null) return act;
        }
        return null;
    }

    private static NimmtAction? TryParseObject(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;

            var op = root.TryGetProperty("op", out var o) ? (o.GetString() ?? "") : "";
            var reasoning = root.TryGetProperty("reasoning", out var rr) ? (rr.GetString() ?? "") : "";

            // 容错：中文/别名
            if (op.Contains("吃") || op.Equals("TakeRow", StringComparison.OrdinalIgnoreCase))
            {
                var row = 0;
                if (root.TryGetProperty("row", out var re) && re.TryGetInt32(out var rv)) row = rv;
                else if (root.TryGetProperty("rowIndex", out var r2) && r2.TryGetInt32(out var rv2)) row = rv2;
                return new NimmtAction { Op = "TakeRow", RowIndex = row, Reasoning = reasoning };
            }

            var card = 0;
            if (root.TryGetProperty("card", out var ce) && ce.TryGetInt32(out var cv)) card = cv;
            else if (root.TryGetProperty("number", out var ne) && ne.TryGetInt32(out var nv)) card = nv;

            if (card >= NimmtCard.Min && card <= NimmtCard.Max)
                return new NimmtAction { Op = "ChooseCard", Card = card, Reasoning = reasoning };

            return null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
