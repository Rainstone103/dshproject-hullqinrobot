using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 修路付款的颜色选择：哪些颜色该留着，哪些可以花。
///
/// 为什么需要这个：
///   页面有「推荐支付」，点它游戏会自己填一套**合法**方案——但只保证合法，
///   不保证划算。用户要攒 6 张蓝修一条长路，推荐方案却吃掉 2 张蓝，
///   攒了半天的计划就废了。所以要在合法前提下，优先花「用不上的颜色」。
///
/// 判断依据：
///   1. 某颜色数量越多越「富余」→ 越舍得花（6 张蓝花 2 张还剩 4 张，
///      而 1 张红的唯一一张花掉就没了）
///   2. 火车头是万能牌，最珍贵，能不用就不用
///   3. 颜色越接近「即将能修一条路」越该留（有长路需求时）
/// </summary>
public static class PaymentPlanner
{
    /// <summary>一条路的支付方案：每种颜色各几张。</summary>
    public sealed record Plan(Dictionary<TrainColor, int> Use, string Reason)
    {
        public int Total => Use.Values.Sum();

        public string Describe() =>
            Use.Count == 0
                ? "（空）"
                : string.Join(" + ", Use.Select(kv => $"{kv.Key.ToChinese()}{kv.Value}"));
    }

    /// <summary>
    /// 从手牌里挑一套付款方案。
    ///
    /// <paramref name="need"/> 需要几张；<paramref name="requiredColor"/> 非空表示
    /// 这条路只能用该颜色（普通路线），为空表示「任意同色」可混色。
    /// <paramref name="reserve"/> 是需要保底留下的颜色（比如你正在攒的蓝色）。
    /// </summary>
    public static Plan? Choose(
        IReadOnlyDictionary<TrainColor, int> hand,
        int need,
        TrainColor? requiredColor,
        IReadOnlyDictionary<TrainColor, int>? reserve = null)
    {
        if (need <= 0) return null;

        var pool = new Dictionary<TrainColor, int>();
        foreach (var kv in hand)
        {
            if (kv.Key == TrainColor.Unknown || kv.Value <= 0) continue;
            // 指定颜色时，只有该颜色和火车头可用
            if (requiredColor is { } rc && kv.Key != rc && kv.Key != TrainColor.Locomotive) continue;
            pool[kv.Key] = kv.Value;
        }

        if (pool.Values.Sum() < need) return null;

        var use = new Dictionary<TrainColor, int>();
        var left = need;

        // 1) 指定颜色优先用本色，不够再补火车头（火车头最珍贵，放最后）
        if (requiredColor is { } color)
        {
            var avail = pool.TryGetValue(color, out var c) ? c : 0;
            var take = Math.Min(avail, left);
            if (take > 0) { use[color] = take; left -= take; }

            if (left > 0 && pool.TryGetValue(TrainColor.Locomotive, out var loco) && loco >= left)
            {
                use[TrainColor.Locomotive] = left;
                left = 0;
            }

            if (left > 0) return null;
            return new Plan(use, $"用本色{ColorName(color)}{use[color]}张");
        }

        // 2) 任意同色：按「富余程度」从高到低花，避开要留的颜色
        //    富余度 = 持有量 - 想留的量
        var ranked = pool
            .Where(kv => kv.Key != TrainColor.Locomotive)
            .Select(kv => new
            {
                Color = kv.Key,
                Have = kv.Value,
                Keep = reserve != null && reserve.TryGetValue(kv.Key, out var r) ? r : 0
            })
            .Select(x => new { x.Color, x.Have, Spare = x.Have - x.Keep })
            .Where(x => x.Spare > 0)
            .OrderByDescending(x => x.Spare)   // 富余多的先花
            .ThenByDescending(x => x.Have)
            .ToList();

        foreach (var cand in ranked)
        {
            if (left <= 0) break;
            var take = Math.Min(cand.Spare, left);
            use[cand.Color] = take;
            left -= take;
        }

        // 2b) 富余的花完了还不够，就得动用「想留的」颜色。
        //     预留只是优先级，不是硬限制——留颜色的目的是以后能修路，
        //     如果现在这条路都修不成，死守预留毫无意义。
        if (left > 0)
        {
            foreach (var kv in pool.Where(kv => kv.Key != TrainColor.Locomotive)
                                   .OrderByDescending(kv => kv.Value))
            {
                if (left <= 0) break;
                var already = use.TryGetValue(kv.Key, out var a) ? a : 0;
                var canTake = kv.Value - already;
                if (canTake <= 0) continue;
                var take = Math.Min(canTake, left);
                use[kv.Key] = already + take;
                left -= take;
            }
        }

        // 3) 还不够才动火车头
        if (left > 0 && pool.TryGetValue(TrainColor.Locomotive, out var locoLeft) && locoLeft >= left)
        {
            use[TrainColor.Locomotive] = left;
            left = 0;
        }

        if (left > 0) return null;

        var spent = use.Where(kv => kv.Key != TrainColor.Locomotive).Select(kv => ColorName(kv.Key)).ToList();
        var reason = spent.Count > 0
            ? $"优先花富余颜色（{string.Join("、", spent)}），避开要留的"
            : "只能用火车头";
        return new Plan(use, reason);
    }

    /// <summary>
    /// 从「推荐支付」的结果里判断有没有吃掉该留的颜色。
    /// 返回被吃掉的颜色（空表示没问题）。
    /// </summary>
    public static List<(TrainColor Color, int Wasted)> FindConflicts(
        IReadOnlyDictionary<TrainColor, int> recommended,
        IReadOnlyDictionary<TrainColor, int> reserve)
    {
        var conflicts = new List<(TrainColor, int)>();
        foreach (var kv in recommended)
        {
            if (kv.Key == TrainColor.Locomotive || kv.Value <= 0) continue;
            if (reserve.TryGetValue(kv.Key, out var want) && want > 0)
                conflicts.Add((kv.Key, kv.Value));
        }
        return conflicts;
    }

    private static string ColorName(TrainColor c) => c.ToChinese();
}
