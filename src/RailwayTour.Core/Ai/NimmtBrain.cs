using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 牛头王的本地启发式算法（不联网、不花钱）。
///
/// 核心策略：
///   · 尽量把牌接到「差值最小」的行上，减少以后被别人插队的空间
///   · 优先接「快满的行」（4 张 → 我放第 5 张不吃，但下一个人来就吃）
///   · 尽量别当第 6 张；实在要吃，挑牛头最少的那一行
///   · 手里牌都接不上（小于所有行尾）→ 必须吃一行，挑牛头最少的
/// </summary>
public static class NimmtBrain
{
    public static NimmtAction? Decide(NimmtSnapshot snap)
    {
        if (snap.Phase == "Home") return null;

        if (snap.Phase == "Playing")
        {
            if (snap.Hand.Count == 0) return null;

            // 必须吃行：挑牛头最少的一行
            if (snap.MustTakeRow || snap.Rows.Count == 0)
            {
                var row = PickCheapestRow(snap);
                if (row == null) return null;
                return new NimmtAction
                {
                    Op = "TakeRow",
                    RowIndex = row.Index,
                    Reasoning = $"本地算法：接不上任何行，吃牛头最少的第 {row.Index + 1} 行（{row.Bulls}🐮）"
                };
            }

            var pick = PickCard(snap);
            if (pick == null) return null;

            // 最后一道保险：选出来的牌必须在手里，且是合法牌面。
            // （曾经出现过 Card=0 被送到页面上点「手牌里没有 0」）
            if (!snap.Hand.Contains(pick.Value.Card) ||
                pick.Value.Card < NimmtCard.Min ||
                pick.Value.Card > NimmtCard.Max)
            {
                var safe = snap.Hand
                    .Where(c => c >= NimmtCard.Min && c <= NimmtCard.Max)
                    .OrderBy(c => c)
                    .Cast<int?>()
                    .FirstOrDefault();
                if (safe == null) return null;

                return new NimmtAction
                {
                    Op = "ChooseCard",
                    Card = safe.Value,
                    Reasoning = $"本地算法：兜底出最小牌 {safe.Value}"
                };
            }

            return new NimmtAction
            {
                Op = "ChooseCard",
                Card = pick.Value.Card,
                Reasoning = pick.Value.Why
            };
        }

        if (snap.Phase == "Waiting" && snap.IsOwner)
        {
            return new NimmtAction { Op = "StartGame", Reasoning = "本地算法：人齐了，开始游戏" };
        }

        return null;
    }

    /// <summary>
    /// 选一张最安全的牌。
    ///
    /// 对每张手牌、每一行，算：
    ///   · 能不能接（牌 > 行尾）
    ///   · 差值（越小越好，说明紧贴）
    ///   · 接上去之后这行离满还有几张
    ///   · 会不会吃（行已满 5 张，或牌比所有行尾都小）
    /// 选「不吃 + 差值最小 + 行快满」的那张。
    /// </summary>
    public static (int Card, string Why)? PickCard(NimmtSnapshot snap)
    {
        var rows = snap.Rows.Where(r => r.Last > 0).ToList();
        if (rows.Count == 0) return null;

        (int Card, string Why)? best = null;
        var bestScore = double.MaxValue;

        foreach (var card in snap.Hand)
        {
            // 找这张牌会落到哪一行：行尾 < 牌 里最大的那个行尾
            NimmtRow? target = null;
            foreach (var r in rows)
            {
                if (r.Last >= card) continue;
                if (target == null || r.Last > target.Last) target = r;
            }

            double score;
            string why;

            if (target == null)
            {
                // 比所有行尾都小 → 必须吃一行
                var cheapest = rows.OrderBy(r => r.Bulls).First();
                score = 1000 + cheapest.Bulls * 10;
                why = $"本地算法：出 {card} 接不上，会吃第 {cheapest.Index + 1} 行（{cheapest.Bulls}🐮）";
            }
            else if (target.Cards.Count >= 5)
            {
                // 这行已满 5 张，放上去要吃
                score = 800 + target.Bulls * 10;
                why = $"本地算法：出 {card} 会吃满行的第 {target.Index + 1} 行（{target.Bulls}🐮）";
            }
            else
            {
                var gap = card - target.Last;
                // 差值小 = 好（不给别人留空间）
                // 行快满 = 好（下一个接的人要吃亏）
                var room = target.Room;
                score = gap * 1.0 - (5 - room) * 1.5;

                // 放到第 5 张要谨慎：下一个人来了就吃，但那不是我
                if (room == 1) score -= 3;

                // 牛头少的行更适合占
                score += target.Bulls * 0.2;

                why = $"本地算法：出 {card} 接第 {target.Index + 1} 行（差 {gap}，这行 {target.Cards.Count}/5）";
            }

            if (score < bestScore)
            {
                bestScore = score;
                best = (card, why);
            }
        }

        return best;
    }

    /// <summary>
    /// 手里最小的合法牌。用于「必须吃行、但页面还没给收行按钮」时先出一张。
    /// 返回 null 表示手里没有合法牌。
    /// </summary>
    public static int? SmallestLegalCard(NimmtSnapshot snap)
    {
        foreach (var c in snap.Hand.OrderBy(c => c))
            if (NimmtCard.IsValid(c)) return c;
        return null;
    }

    /// <summary>
    /// 挑牛头最少的一行收走。行数不够时夹到 [0, optCount)。
    /// 收行下标必须落在页面实际给出的按钮数量内，否则点不到。
    /// </summary>
    public static int CheapestRowIndex(NimmtSnapshot snap, int optCount)
    {
        if (optCount <= 0) return 0;

        var rows = snap.Rows.Where(r => r.Last > 0).ToList();
        if (rows.Count == 0) return 0;

        var best = rows.OrderBy(r => r.Bulls).ThenBy(r => r.Cards.Count).First();
        return best.Index >= 0 && best.Index < optCount ? best.Index : 0;
    }

    private static NimmtRow? PickCheapestRow(NimmtSnapshot snap)
    {
        if (snap.Rows.Count == 0) return null;
        return snap.Rows
            .Where(r => r.Last > 0)
            .OrderBy(r => r.Bulls)
            .ThenBy(r => r.Cards.Count)
            .FirstOrDefault();
    }
}
