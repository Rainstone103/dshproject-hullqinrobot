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

        // 2) 城市最划算（产出翻倍），资源够就修
        if (snap.CanBuildCity && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyCity)))
        {
            var idx = PickTarget(snap, recentFailures, preferEdge: false);
            if (idx != null)
            {
                return new CatanAction
                {
                    Op = CatanOp.BuyCity,
                    TargetIndex = idx,
                    Reasoning = $"本地算法：升级城市（麦2矿3），产出翻倍"
                };
            }
        }

        // 3) 修村庄
        if (snap.CanBuildHouse && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyHouse)))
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

        // 4) 修道路（村庄建不了时扩张）
        if (snap.CanBuildRoad && res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyRoad)))
        {
            var idx = PickTarget(snap, recentFailures, preferEdge: true);
            if (idx != null)
            {
                return new CatanAction
                {
                    Op = CatanOp.BuyRoad,
                    TargetIndex = idx,
                    Reasoning = "本地算法：修道路扩张"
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

        // 6) 什么都做不了 → 结束回合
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

    /// <summary>
    /// 挑一个放置目标。卡坦岛的正确选址需要看每块地的产出概率，
    /// 但探测脚本没把地块数字暴露出来，所以这里用「优先视口内 + 跳过失败项」
    /// 的策略，至少保证不会死循环、不会一直选同一个点、也不会选到屏幕外。
    /// </summary>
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
