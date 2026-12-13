using RailwayTour.Core.Models;
using RailwayTour.Core.Settings;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 本地算法 AI：不联网、不花钱、不需要 Key。
///
/// 用途：
///   1. 没配 API 也能开局（纯本地 AI 斗蛐蛐）；
///   2. 作为兜底 —— 外部模型超时/报错时接管，不让对局卡死。
///
/// 策略是启发式的，不追求最优，但保证**每一步都合法**。
/// </summary>
public static class LocalBrain
{
    /// <summary>本地算法的显示名（设置页里作为内置模型出现）。</summary>
    public const string DisplayName = "本地算法";

    /// <summary>本地算法在模型池里的固定 Id。</summary>
    public const string FixedId = "local-algo";

    /// <summary>判断某个模型是不是内置的本地算法。</summary>
    public static bool IsLocal(ApiEndpoint? model) =>
        model != null &&
        (string.Equals(model.Id, FixedId, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(model.Provider, "本地", StringComparison.OrdinalIgnoreCase) ||
         string.IsNullOrWhiteSpace(model.BaseUrl));

    /// <summary>造一个「本地算法」模型，用于塞进模型池。</summary>
    public static ApiEndpoint CreateEndpoint() => new()
    {
        Id = FixedId,
        Name = DisplayName,
        Nickname = "本地",
        Provider = "本地",
        BaseUrl = string.Empty,      // 空地址 = 不联网
        Model = "heuristic",
        ApiKey = string.Empty,
        Thinking = ThinkingLevel.None,
        UseJsonMode = false,
        PriceInputPerMillion = 0,
        PriceOutputPerMillion = 0
    };

    /// <summary>
    /// 决定下一步。返回 null 表示没有合法动作。
    /// </summary>
    /// <param name="recentFailures">
    /// 最近失败的路线 id（可选）。修路失败通常意味着车卡不够或那条路已被占，
    /// 继续选它只会死循环，所以这里会跳过它们。
    /// </param>
    public static GameAction? Decide(
        GameSnapshot snap,
        bool ticketPhase,
        IReadOnlyCollection<int>? recentFailures = null)
    {
        if (ticketPhase) return DecideTickets(snap);
        if (!snap.IsMyTurn) return null;

        var actions = snap.AvailableActions;

        // 1) 修路优先：挑性价比最高的
        if (actions.Contains("ClaimRoute"))
        {
            var claim = PickBestRoute(snap, recentFailures);
            if (claim != null) return claim;
        }

        var handTotal = snap.Hand.Sum(h => h.Count);

        // 2) 明牌里有「能立刻推进计划」的颜色 → 抽明卡（确定性最高）
        //    判据：拿这张后，手上该色就够修某条候选路了
        var best = PickMostNeededColor(snap);
        var takesMeSomewhere = best is { } bc && GetsCloserToARoute(snap, bc);

        if (actions.Contains("TakeFaceUp") && best != null)
        {
            if (takesMeSomewhere)
                return FaceUp(best.Value, $"拿{best.Value.ToChinese()}就能修路，抽明卡");

            // 手牌偏少时也优先明卡：看得见的总比赌好
            if (handTotal < 6)
                return FaceUp(best.Value, $"手牌只有 {handTotal} 张，拿最缺的{best.Value.ToChinese()}色");
        }

        // 3) 明牌帮不上忙 → 赌暗卡
        //    这是有意识的赌：牌堆里任何颜色都可能来，用来补「明牌没有的颜色」。
        if (actions.Contains("TakeBlind"))
        {
            var why = handTotal < 6
                ? $"手牌只有 {handTotal} 张，明牌帮不上，赌暗卡"
                : "明牌都不在计划里，赌暗卡补颜色";
            return Blind(why);
        }

        // 4) 没路可修、牌也不想拿 → 抽车票找目标
        if (actions.Contains("DrawTickets") && snap.MyTickets.Count < 6)
            return new GameAction
            {
                Kind = ActionKind.DrawTickets,
                Reasoning = "本地算法：手头车票不多，抽三张找长途目标"
            };

        // 5) 兜底补牌
        if (actions.Contains("TakeFaceUp"))
        {
            var color = best ?? snap.Market.FirstOrDefault();
            if (color != TrainColor.Unknown)
                return FaceUp(color, "没有可修路线，先补牌");
        }

        if (actions.Contains("TakeBlind"))
            return Blind("盲摸一张过渡");

        return null;
    }

    /// <summary>
    /// 拿这张牌之后，手上该颜色是否就能凑够某条候选路的节数（或差一张）。
    /// 用来判断「抽明卡」是否真的推进计划，而不是随便拿。
    /// </summary>
    private static bool GetsCloserToARoute(GameSnapshot snap, TrainColor color)
    {
        var have = snap.Hand.FirstOrDefault(h => h.Color == color)?.Count ?? 0;
        var after = have + 1;

        return snap.Routes
            .Where(r => !snap.OccupiedRouteIds.Contains(r.Id) && r.Color == color)
            .Any(r => after >= r.Length || after == r.Length - 1);
    }

    private static GameAction FaceUp(TrainColor color, string why) => new()
    {
        Kind = ActionKind.TakeFaceUp,
        Color = color,
        Reasoning = $"本地算法：{why}"
    };

    private static GameAction Blind(string why) => new()
    {
        Kind = ActionKind.TakeBlind,
        Reasoning = $"本地算法：{why}"
    };

    /// <summary>
    /// 选一条该修的路。
    ///
    /// 以前只看「得分×10 + 节数」，完全不看车票——用户看到的乱象：
    /// 车票是「洛杉矶→纽约」「芝加哥→圣菲」，AI 却修
    /// 「洛杉矶→拉斯维加斯」和「艾尔帕索→圣菲」这种毫不相干的路。
    ///
    /// 现在先让 RoutePlanner 按车票规划出整条路径，只在计划内挑路；
    /// 计划为空（比如还没抽票）才退回「性价比」排序。
    /// </summary>
    private static GameAction? PickBestRoute(GameSnapshot snap, IReadOnlyCollection<int>? skip = null)
    {
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var blocked = skip?.ToHashSet() ?? new HashSet<int>();

        // 1) 按车票规划
        var plan = RoutePlanner.BuildPlan(snap)
            .Where(p => !occupied.Contains(p.Route.Id) && !blocked.Contains(p.Route.Id))
            .ToList();

        if (plan.Count > 0)
        {
            var route = RoutePlanner.PickNextRoute(snap, plan);
            if (route != null)
            {
                var pay = PickPayColor(snap, route);
                var why = plan.FirstOrDefault(p => p.Route.Id == route.Id);
                var tag = why == null ? "" : $"，服务车票 {why.TicketText}";
                return new GameAction
                {
                    Kind = ActionKind.ClaimRoute,
                    RouteId = route.Id,
                    UseColor = pay,
                    Reasoning = $"本地算法：按车票规划修 {route}{tag}"
                };
            }
        }

        // 2) 没有车票计划 → 退回性价比（但至少要连着自己的网）
        var best = snap.Routes
            .Where(r => !occupied.Contains(r.Id))
            .Where(r => !blocked.Contains(r.Id))
            .Where(r => RoutePlanner.CanAfford(snap, r))
            .OrderByDescending(r => r.Points * 10 + r.Length)
            .FirstOrDefault();

        if (best == null) return null;

        var pay2 = PickPayColor(snap, best);
        return new GameAction
        {
            Kind = ActionKind.ClaimRoute,
            RouteId = best.Id,
            UseColor = pay2,
            Reasoning = $"本地算法：修 {best}（{best.Points} 分，暂无车票规划）"
        };
    }



    /// <summary>挑一种支付颜色：优先用数量刚好够的颜色，把火车头省下来。</summary>
    private static TrainColor? PickPayColor(GameSnapshot snap, Route route)
    {
        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);

        if (route.Color != TrainColor.Unknown && route.Color != TrainColor.Locomotive)
            return route.Color;

        // 灰路：选「刚好够且不含火车头」的颜色，否则随便一种够的
        var candidates = hand
            .Where(kv => kv.Key != TrainColor.Locomotive && kv.Value >= route.Length)
            .OrderBy(kv => kv.Value)
            .Select(kv => (TrainColor?)kv.Key)
            .ToList();

        if (candidates.Count > 0) return candidates[0];

        var withLoco = hand
            .Where(kv => kv.Key != TrainColor.Locomotive)
            .OrderByDescending(kv => kv.Value)
            .Select(kv => (TrainColor?)kv.Key)
            .FirstOrDefault();

        return withLoco;
    }

    /// <summary>找手牌里最缺的颜色（明牌区有就优先拿）。</summary>
    /// <summary>
    /// 挑最该拿的明牌颜色。
    ///
    /// 原则（用户要求「懂得规划与分配车卡，知道抽明卡，赌暗卡」）：
    ///   1. 火车头万能，明牌有就拿
    ///   2. 优先拿「修得起的路需要的颜色」——手上某色已经够修一条路，再多拿一张就能修更长的
    ///   3. 其次拿「离能修最近的颜色」：手牌里该色张数接近某条候选路节数的
    ///   4. 都差不多就拿手上最少的（补短板）
    /// </summary>
    private static TrainColor? PickMostNeededColor(GameSnapshot snap)
    {
        var available = snap.Market
            .Where(c => c != TrainColor.Unknown)
            .Distinct()
            .ToList();

        if (available.Count == 0) return null;

        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);

        // 火车头最值钱，明牌有就拿
        if (available.Contains(TrainColor.Locomotive)) return TrainColor.Locomotive;

        // 候选路需要哪些颜色（含节数）
        var needs = snap.Routes
            .Where(r => !snap.OccupiedRouteIds.Contains(r.Id) && r.Color != TrainColor.Unknown && r.Color != TrainColor.Locomotive)
            .GroupBy(r => r.Color)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Length).ToList());

        int Have(TrainColor c) => hand.TryGetValue(c, out var n) ? n : 0;

        // 打分：分数越高越该拿
        var scored = available.Select(c =>
        {
            var have = Have(c);
            var score = 0.0;

            if (needs.TryGetValue(c, out var lengths))
            {
                // 已经能修的路：再拿一张就能修更长 → 很值
                if (lengths.Any(len => have >= len)) score += 50;

                // 离某条路还差 1 张 → 快成了，值
                if (lengths.Any(len => have == len - 1)) score += 40;
                else if (lengths.Any(len => have == len - 2)) score += 20;
            }

            // 手上太少就补短板（但优先级低于「快能修」）
            score += Math.Max(0, 4 - have);

            return (Color: c, Score: score);
        })
        .OrderByDescending(x => x.Score)
        .ThenByDescending(x => Have(x.Color))
        .ToList();

        return scored.Count > 0 ? scored[0].Color : null;
    }

    /// <summary>选票阶段：保留分数最高的两张。</summary>
    private static GameAction? DecideTickets(GameSnapshot snap)
    {
        var offered = snap.OfferedTickets;
        if (offered.Count < 2) return null;

        var keep = offered
            .OrderByDescending(t => t.Points)
            .Take(2)
            .Select(t => t.Id)
            .ToList();

        return new GameAction
        {
            Kind = ActionKind.KeepTickets,
            TicketIds = keep,
            Reasoning = $"本地算法：保留分数最高的 {keep.Count} 张车票"
        };
    }
}
