using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 卡坦岛的本地算法（不联网、不花钱）。
///
/// 卡坦岛的策略和铁路完全不同，核心是「资源引擎」：
///   1. 开局免费放村庄 → 选资源多样性最好的位置（这个信息探测拿不到，
///      所以退化为「轮流点不同顶点」，避免全挤在一角）；
///   2. 有资源就升级城市（产出翻倍，最划算）；
///   3. 其次修村庄（+1 分且开新资源）；
///   4. 再修道路（扩张 + 最长道路奖励）；
///   5. 资源不足就掷骰子/结束回合等产出。
/// </summary>
public static class CatanBrain
{
    /// <summary>卡坦岛里没有「本地算法」以外的特殊模型，这里只做决策。</summary>
    public static CatanAction? Decide(CatanSnapshot snap, IReadOnlyCollection<int>? recentFailures = null)
    {
        if (snap.Phase == "Home") return null;

        // ---------- 弃牌（优先级最高）----------
        // 掷出 7 且手牌超 7 张时必须弃掉一半才能移强盗。
        // 这一步不做完页面什么都不让点，之前完全没实现，
        // AI 就卡在「移动强盗」上死循环。
        if (snap.MustDiscard)
        {
            var plan = PickDiscard(snap);
            if (plan != null)
            {
                return new CatanAction
                {
                    Op = CatanOp.DiscardResource,
                    DiscardCounts = plan,
                    Reasoning = $"本地算法：弃牌，丢最富余的资源（共 {plan.Sum()} 张）"
                };
            }
        }

        // ---------- 开局放村庄 ----------
        if (snap.Phase == "SetupHouse")
        {
            var idx = PickTarget(snap, recentFailures, preferEdge: false);
            if (idx == null) return null;
            return new CatanAction
            {
                Op = CatanOp.PutHouse,
                TargetIndex = idx,
                Reasoning = "本地算法：开局放村庄，选一个空顶点"
            };
        }

        // ---------- 开局放道路 ----------
        if (snap.Phase == "SetupRoad")
        {
            var idx = PickTarget(snap, recentFailures, preferEdge: true);
            if (idx == null) return null;
            return new CatanAction
            {
                Op = CatanOp.PutRoad,
                TargetIndex = idx,
                Reasoning = "本地算法：开局放道路，接在村庄旁边"
            };
        }

        if (!snap.IsMyTurn) return null;

        // ---------- 正常回合 ----------

        // 1) 还没掷骰子 → 先掷
        if (snap.CanRoll)
        {
            return new CatanAction
            {
                Op = CatanOp.RollDice,
                Reasoning = "本地算法：先掷骰子拿资源"
            };
        }

        var res = snap.Resources;

        // 2) 城市最划算（相邻 3 格资源双倍，只对该城市生效），资源够就修。
        //    注意城市是村庄升级来的：没有自己的村庄就建不出来（CanPlaceMoreCities 已判）。
        if (snap.CanBuildCity && snap.CanPlaceMoreCities
            && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyCity)))
        {
            var idx = PickTarget(snap, recentFailures, preferEdge: false);
            if (idx != null)
            {
                return new CatanAction
                {
                    Op = CatanOp.BuyCity,
                    TargetIndex = idx,
                    Reasoning = $"本地算法：升级城市（麦2矿3），周围3格产出翻倍，+1 分"
                };
            }
        }

        // 3) 修村庄（每人上限 5 个，名额用完按钮会置灰，别再点）
        if (snap.CanBuildHouse && snap.CanPlaceMoreVillages
            && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyHouse)))
        {
            var idx = PickTarget(snap, recentFailures, preferEdge: false);
            if (idx != null)
            {
                return new CatanAction
                {
                    Op = CatanOp.BuyHouse,
                    TargetIndex = idx,
                    Reasoning = $"本地算法：修村庄（木砖羊麦各1），+1 分"
                };
            }
        }

        // 4) 修道路（每人上限 15 条）
        //
        // 「最长道路」+2 分：用户提醒过这个也要规划。
        // 所以挑目标时不只看资源收益，还要看「这条路能不能延长最长链」。
        if (snap.CanBuildRoad && snap.CanPlaceMoreRoads
            && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyRoad)))
        {
            var idx = PickRoadTarget(snap, recentFailures);
            if (idx != null)
            {
                var gain = CatanLongestRoad.GainFrom(snap, snap.PlaceTargets[idx.Value].X,
                                                          snap.PlaceTargets[idx.Value].Y);
                var need = CatanLongestRoad.MissingForBonus(snap);
                var why = gain > 0
                    ? (need > 0 ? $"修道路扩张，延长最长路（还差 {need} 条拿 +2 分）" : "修道路扩张，巩固最长路")
                    : "修道路扩张";
                return new CatanAction
                {
                    Op = CatanOp.BuyRoad,
                    TargetIndex = idx,
                    Reasoning = "本地算法：" + why
                };
            }
        }

        // 5) 资源攒够 3 张就买发展卡（骑士能抢资源，分数卡直接加分）
        if (snap.CanBuyDev && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyDevCard))
            && res.Total >= 3)
        {
            return new CatanAction
            {
                Op = CatanOp.BuyDevCard,
                Reasoning = "本地算法：买发展卡（羊麦矿各1）"
            };
        }

        // 6) 手里某种资源攒够交易比例（基础 4:1）就去换缺的。
        //
        // 踩过的坑：不知道交易比例，AI 拿 3 张木头也去点「交易」，
        // 页面毫无反应（不足 4 张换不了），于是空转。
        // 现在只有真的够比例才尝试，并且优先换「最缺的那一种」。
        if (snap.CanTradeNow && snap.TradableResources.Count > 0)
        {
            var give = PickTradeGive(snap);
            var want = PickTradeWant(snap);
            if (give != null && want != null)
            {
                return new CatanAction
                {
                    Op = CatanOp.Trade,
                    Reasoning = $"本地算法：用 {snap.TradeRatio} 张{give} 换 {want}"
                };
            }
        }

        // 7) 什么都做不了 → 结束回合
        if (snap.CanEnd)
        {
            return new CatanAction
            {
                Op = CatanOp.EndTurn,
                Reasoning = "本地算法：没资源可建，结束回合等产出"
            };
        }

        return null;
    }

    /// <summary>挑一种「多到能换」的资源给出：优先最多的那种。</summary>
    private static string? PickTradeGive(CatanSnapshot snap)
    {
        var res = snap.Resources;
        var candidates = new List<(string Name, int Count)>
        {
            ("lumber", res.Lumber), ("brick", res.Brick), ("wool", res.Wool),
            ("grain", res.Grain), ("ore", res.Ore)
        };

        var tradable = snap.TradableResources.ToHashSet();
        return candidates
            .Where(c => tradable.Contains(c.Name) && c.Count >= snap.TradeRatio)
            .OrderByDescending(c => c.Count)
            .Select(c => c.Name)
            .FirstOrDefault();
    }

    /// <summary>挑一种最缺的资源去换：优先 0 张的，其次最少的。</summary>
    private static string? PickTradeWant(CatanSnapshot snap)
    {
        var res = snap.Resources;
        var candidates = new List<(string Name, int Count)>
        {
            ("lumber", res.Lumber), ("brick", res.Brick), ("wool", res.Wool),
            ("grain", res.Grain), ("ore", res.Ore)
        };

        return candidates
            .OrderBy(c => c.Count)
            .Select(c => c.Name)
            .FirstOrDefault();
    }

    /// <summary>
    /// 挑一个放置目标。卡坦岛的正确选址需要看每块地的产出概率，
    /// 但探测脚本没把地块数字暴露出来，所以这里用「优先视口内 + 跳过失败项」
    /// 的策略，至少保证不会死循环、不会一直选同一个点、也不会选到屏幕外。
    /// </summary>
    /// <summary>
    /// 决定弃掉哪些资源（AI 自己选，不是无脑丢前几张）。
    ///
    /// 原则：丢「最不缺的」——
    ///   1. 数量越多的越舍得多丢（丢完还剩不少，不影响后续建造）
    ///   2. 建造刚需是 木+砖（路）、木+砖+羊+麦（村）、麦+矿（城），
    ///      所以单张的稀缺资源尽量保住
    ///   3. 必须正好丢够 <see cref="CatanSnapshot.DiscardNeed"/> 张
    /// </summary>
    private static int[]? PickDiscard(CatanSnapshot snap)
    {
        var need = snap.DiscardNeed;
        if (need <= 0) return null;

        // 各资源当前张数（下标 0木 1砖 2羊 3麦 4矿）
        var have = new[]
        {
            snap.Resources.Lumber,
            snap.Resources.Brick,
            snap.Resources.Wool,
            snap.Resources.Grain,
            snap.Resources.Ore
        };

        var total = have.Sum();
        if (total < need) need = total;
        if (need <= 0) return null;

        var take = new int[5];

        // 按「持有量从多到少」轮流丢，模拟「丢最不缺的」
        for (var round = 0; round < need; round++)
        {
            var best = -1;
            var bestLeft = -1;
            for (var i = 0; i < 5; i++)
            {
                var left = have[i] - take[i];
                if (left <= 0) continue;
                if (left > bestLeft)
                {
                    bestLeft = left;
                    best = i;
                }
            }
            if (best < 0) break;
            take[best]++;
        }

        return take.Sum() > 0 ? take : null;
    }

    /// <summary>
    /// 挑一个修路目标，优先「能延长最长道路」的。
    ///
    /// 最长道路 +2 分，所以同样是修一条路，
    /// 接在已有链上比单独开一段值钱得多。
    /// 已有链越接近 5 条（拿奖门槛），这个优先级越高。
    /// </summary>
    private static int? PickRoadTarget(CatanSnapshot snap, IReadOnlyCollection<int>? skip)
    {
        var targets = snap.PlaceTargets;
        if (targets.Count == 0) return null;

        var cur = CatanLongestRoad.Length(snap);
        var need = CatanLongestRoad.MissingForBonus(snap);

        var scored = new List<(int Idx, double Score)>();

        for (var i = 0; i < targets.Count; i++)
        {
            if (skip != null && skip.Contains(i)) continue;

            var t = targets[i];
            var gain = CatanLongestRoad.GainFrom(snap, t.X, t.Y);

            var score = 0.0;

            // 能延长最长链 → 大加分（越接近拿奖门槛越值钱）
            if (gain > 0)
                score += need > 0 ? 60 + (5 - need) * 5 : 40;

            // 接在村庄/城市旁边（扩张价值）
            score += EdgeBonus(snap, t) * 0.5;

            scored.Add((i, score));
        }

        if (scored.Count == 0) return null;

        return scored.OrderByDescending(s => s.Score).Select(s => (int?)s.Idx).FirstOrDefault();
    }

    /// <summary>
    /// 目标点附近有没有我的道路/村庄/城市（接上去就是扩张）。
    /// 距离判定用 CatanLongestRoad 的动态格距，避免写死像素值。
    /// </summary>
    private static int EdgeBonus(CatanSnapshot snap, CatanTarget t)
    {
        var n = 0;

        foreach (var b in snap.Villages.Concat(snap.Cities))
        {
            if (!b.IsMine) continue;
            if (CatanLongestRoad.Distance(b, new CatanBuilding { X = t.X, Y = t.Y }) <= CatanLongestRoad.NearDistance(snap))
                n++;
        }

        return n;
    }

    private static int? PickTarget(
        CatanSnapshot snap,
        IReadOnlyCollection<int>? skip,
        bool preferEdge)
    {
        var targets = snap.PlaceTargets;
        if (targets.Count == 0) return null;

        var blocked = skip?.ToHashSet() ?? new HashSet<int>();

        // 按「这个点值不值得占」排序：
        //   资源种类多 > 期望产出高 > 视口内
        // 之前只取第一个空顶点，结果两个 AI 挤在同一片资源上，
        // 木头顶到 3 张却缺砖缺矿，永远造不出东西。
        var scored = new List<(int Index, int Res, int Exp, bool InView)>();
        for (var i = 0; i < targets.Count; i++)
        {
            if (blocked.Contains(i)) continue;
            var t = targets[i];
            scored.Add((i, t.ResCount, t.Expected, t.InView));
        }

        if (scored.Count == 0)
        {
            // 全都被标记失败过 → 清空重来（地图可能已经变了）
            return 0;
        }

        // 道路只看「视口内」，因为道路目标不是资源点
        if (preferEdge)
        {
            var inView = scored.Where(x => x.InView).ToList();
            return (inView.Count > 0 ? inView : scored)[0].Index;
        }

        return scored
            .OrderByDescending(x => x.Res)
            .ThenByDescending(x => x.Exp)
            .ThenByDescending(x => x.InView)
            .First().Index;
    }
}
