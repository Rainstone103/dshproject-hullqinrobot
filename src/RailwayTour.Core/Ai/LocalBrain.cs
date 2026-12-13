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

        // 2) 车票已完成/即将完成且车卡充足 → 优先去接新票。
        //
        // 用户要求：「ai 在所有车票全部或即将完成且车卡充足，应该可以去接车票。
        //           接车票前先衡量该车票所属进路最优解，再决定」
        //
        // 这个判断必须放在「抽车卡」之前！
        // 以前它在最后面，而前面的「赌暗卡」是无条件 return，
        // 所以永远走不到这里——票做完了还在傻抽车卡，白耗回合。
        if (actions.Contains("DrawTickets") && ShouldDrawTickets(snap))
            return new GameAction
            {
                Kind = ActionKind.DrawTickets,
                Reasoning = TicketsDrawReason(snap)
            };

        // 3) 明牌里有「能立刻推进计划」的颜色 → 抽明卡（确定性最高）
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

        // 4) 明牌帮不上忙 → 赌暗卡
        //    这是有意识的赌：牌堆里任何颜色都可能来，用来补「明牌没有的颜色」。
        if (actions.Contains("TakeBlind"))
        {
            var why = handTotal < 6
                ? $"手牌只有 {handTotal} 张，明牌帮不上，赌暗卡"
                : "明牌都不在计划里，赌暗卡补颜色";
            return Blind(why);
        }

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

                // 付不起就别返回这个动作。
                // 以前不看支付可行性，PickPayColor 返回 null 也照样下发 ClaimRoute，
                // 支付必然失败，然后同一回合反复重试同一条路（卡死）。
                // 返回 null 让上层去抽卡攒资源。
                if (pay == null)
                    return null;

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

        // 2) 没有车票计划 → 只在「有价值」的路里挑，绝不乱修。
        //
        // 以前这里直接按 分数*10+节数 排序取第一条，完全不看这条有没有用。
        // 用户看到的乱象：绿色路网分成三段互不相连，
        // 每段都推进不了任何一张票，等于白花车卡（「ai还是做了额外功」）。
        //
        // 现在只允许两类：
        //   a. 能接上我已有的铁路网（有延伸价值）
        //   b. 我还没有任何铁路时，选最便宜的一条起手
        // 两者都不满足就返回 null，让上层去抽卡——宁可不修，也不乱修。
        var myCities = RoutePlanner.CitiesOnMyNetwork(snap);

        var best = snap.Routes
            .Where(r => !occupied.Contains(r.Id))
            .Where(r => !blocked.Contains(r.Id))
            .Where(r => RoutePlanner.CanAfford(snap, r))
            .Where(r => myCities.Count == 0 || myCities.Contains(r.CityA) || myCities.Contains(r.CityB))
            .OrderByDescending(r => r.Points * 10 + r.Length)
            .FirstOrDefault();

        if (best == null) return null;

        var pay2 = PickPayColor(snap, best);
        if (pay2 == null) return null;   // 付不起，别下发

        var why2 = myCities.Count == 0 ? "起手第一条" : "接上我的网";
        return new GameAction
        {
            Kind = ActionKind.ClaimRoute,
            RouteId = best.Id,
            UseColor = pay2,
            Reasoning = $"本地算法：修 {best}（{best.Points} 分，{why2}，暂无车票规划）"
        };
    }



    /// <summary>
    /// 挑一种支付颜色：优先用数量刚好够的颜色，把火车头省下来。
    ///
    /// 注意：凑不够就返回 null，让上层知道「这条现在付不起」。
    /// 以前灰路在「单一颜色都不够」时会返回张数最多的那种，
    /// 即使加上火车头也不够，支付必然失败——然后 AI 卡在同一回合反复重试。
    /// </summary>
    private static TrainColor? PickPayColor(GameSnapshot snap, Route route)
    {
        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);
        var loco = hand.TryGetValue(TrainColor.Locomotive, out var l) ? l : 0;

        if (route.Color != TrainColor.Unknown && route.Color != TrainColor.Locomotive)
        {
            // 彩色路：该色 + 火车头必须够
            var own = hand.TryGetValue(route.Color, out var n) ? n : 0;
            return own + loco >= route.Length ? route.Color : null;
        }

        // 灰路：优先「单色就够」的，挑张数最少的那种（省下富余的颜色）
        var exact = hand
            .Where(kv => kv.Key != TrainColor.Locomotive && kv.Value >= route.Length)
            .OrderBy(kv => kv.Value)
            .Select(kv => (TrainColor?)kv.Key)
            .FirstOrDefault();

        if (exact != null) return exact;

        // 其次「该色 + 火车头够」
        var withLoco = hand
            .Where(kv => kv.Key != TrainColor.Locomotive && kv.Value + loco >= route.Length)
            .OrderByDescending(kv => kv.Value)
            .Select(kv => (TrainColor?)kv.Key)
            .FirstOrDefault();

        return withLoco;   // 都不够 → null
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

        // 候选路需要哪些颜色（含节数）。
        //
        // 关键：优先用「车票规划上的路」来判断该拿什么颜色，
        // 而不是地图上所有空路。
        // 用全部空路会去凑一条根本不在计划里的路需要的颜色，
        // 抽回来还是用不上（白耗回合）。
        var planned = RoutePlanner.BuildPlan(snap)
            .Where(p => !snap.OccupiedRouteIds.Contains(p.Route.Id))
            .Select(p => p.Route)
            .Where(r => r.Color != TrainColor.Unknown && r.Color != TrainColor.Locomotive)
            .ToList();

        // 计划为空才退回「所有空路」（比如还没抽票）
        var pool = planned.Count > 0
            ? planned
            : snap.Routes
                .Where(r => !snap.OccupiedRouteIds.Contains(r.Id) &&
                            r.Color != TrainColor.Unknown &&
                            r.Color != TrainColor.Locomotive)
                .ToList();

        var needs = pool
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

    /// <summary>
    /// 是否该主动去接新票。
    ///
    /// 用户要求：「所有车票全部或即将完成且车卡充足，应该可以去接车票。
    ///           接车票前先衡量该车票所属进路最优解，再决定」
    ///
    /// 三个条件同时满足才去接：
    ///   1. 手头票「即将完成」：剩余要修的车卡数 ≤ 一个可接受阈值
    ///   2. 车卡充足：手上卡数够修完剩下的活，还有富余
    ///   3. 票数没到上限（避免无限接票导致一张都完不成）
    /// </summary>
    private static bool ShouldDrawTickets(GameSnapshot snap)
    {
        // 票数上限：接太多会摊薄资源，一张都做不完
        const int MaxTickets = 6;
        if (snap.MyTickets.Count >= MaxTickets) return false;

        // 手上没有票（比如刚被清空）→ 必须接
        if (snap.MyTickets.Count == 0) return true;

        var hand = snap.Hand.Sum(h => h.Count);
        var remaining = RemainingWork(snap);   // 还要修几节
        var cars = snap.MyTrainCars;

        // 车厢快用完（≤ 6）就别接新票了，做不完
        if (cars <= 6) return false;

        // 完全没有剩余工作（全做完了）→ 直接接
        if (remaining == 0) return true;

        // 条件一：即将完成 —— 剩余工作量不超过「手上车卡」的一半
        // （说明现有的票基本能靠现有资源收尾）
        var nearlyDone = remaining <= Math.Max(2, hand / 2);

        // 条件二：车卡充足 —— 手上卡数够修完剩余，还多出至少 3 张
        var plentyCards = hand >= remaining + 3;

        return nearlyDone && plentyCards;
    }

    /// <summary>手头所有票加起来还要新修几节。</summary>
    private static int RemainingWork(GameSnapshot snap)
    {
        var total = 0;
        foreach (var t in snap.MyTickets)
        {
            var plan = RoutePlanner.PlanTicket(snap, t);
            if (plan != null) total += plan.NeedCars;
        }
        return total;
    }

    /// <summary>接车票的理由，写清楚为什么现在接。</summary>
    private static string TicketsDrawReason(GameSnapshot snap)
    {
        var remaining = RemainingWork(snap);
        var hand = snap.Hand.Sum(h => h.Count);

        if (snap.MyTickets.Count == 0)
            return "本地算法：手上没有车票，抽三张找目标";

        if (remaining == 0)
            return $"本地算法：手头 {snap.MyTickets.Count} 张票都已完成，抽新票继续赚分";

        return $"本地算法：票快做完了（还差 {remaining} 节，手上 {hand} 张卡），" +
               $"抽新票接活";
    }

    /// <summary>
    /// 选票阶段：先评估每张票的进路，再决定保留哪几张。
    ///
    /// 用户要求：
    ///   · 接车票前先衡量该车票所属进路最优解，再决定
    ///   · 增加车票时，三选 1~3；初始选择车票时，3 选 2~3
    ///
    /// 以前只看 Points 排序取前 2 张，完全不看「这张票好不好完成」。
    /// 结果会留下高分但根本修不通的票（终点被对手堵死、要绕半个地图），
    /// 最后扣分。
    ///
    /// 评分 = 分数 / (1 + 需要新修的车卡数) —— 单位成本收益。
    /// 已经能连通的票（NeedCars=0）权重极高，优先拿。
    /// </summary>
    private static GameAction? DecideTickets(GameSnapshot snap)
    {
        var offered = snap.OfferedTickets;
        if (offered.Count < 2) return null;

        // 初始选票（开局）要求至少 2 张；追加车票时至少 1 张。
        // 用 IsInitialTicketChoice 区分：开局时手上还没有票。
        var isInitial = snap.MyTickets.Count == 0;
        var minKeep = isInitial ? 2 : 1;

        var scored = new List<(Ticket Ticket, double Score, int NeedCars, bool Reachable)>();

        foreach (var t in offered)
        {
            // 评估进路：这条票要新修几节、是否根本修不通
            var plan = RoutePlanner.PlanTicket(snap, t);

            if (plan == null)
            {
                // 连不上（终点被对手完全封死）→ 不拿
                scored.Add((t, -1, int.MaxValue, false));
                continue;
            }

            var need = plan.NeedCars;

            // 单位成本收益。NeedCars=0 表示已经连通，给一个很高的常数。
            var score = need <= 0
                ? t.Points * 10.0
                : t.Points / (1.0 + need);

            scored.Add((t, score, need, true));
        }

        var reachable = scored.Where(x => x.Reachable).ToList();

        // 保留数量：
        //   开局（三选 2~3）—— 至少要 2 张，否则没有目标
        //   追加（三选 1~3）—— 允许只留 1 张，不好就少拿
        //
        // 以前统一 Math.Max(minKeep, ...)，追加时也会被强行凑到 2 张，
        // 于是硬塞一张「需要 20 节」的烂票进来，最后变成扣分。
        List<int> keep;

        if (reachable.Count == 0)
        {
            keep = new List<int>();
        }
        else if (isInitial)
        {
            // 开局：最多 3，至少 min(2, 可达数)
            var n = Math.Min(3, reachable.Count);
            keep = reachable
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Ticket.Points)
                .Take(Math.Max(Math.Min(2, reachable.Count), n))
                .Select(x => x.Ticket.Id)
                .ToList();
        }
        else
        {
            // 追加：只留「明显划算」的。评分低于阈值的直接放弃，
            // 这样三选里可能只拿 1 张，甚至一张都不拿（但至少留 1 张避免白抽）。
            var threshold = 1.5;   // 分数/节数 低于这个不值
            var good = reachable
                .Where(x => x.Score >= threshold)
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Ticket.Points)
                .Take(3)
                .ToList();

            if (good.Count == 0)
                good = reachable.OrderByDescending(x => x.Score).Take(1).ToList();

            keep = good.Select(x => x.Ticket.Id).ToList();
        }

        // 开局万一全都不通，至少留分数最高的两张，别空手
        if (keep.Count == 0 && isInitial)
        {
            keep = offered
                .OrderByDescending(t => t.Points)
                .Take(2)
                .Select(t => t.Id)
                .ToList();
        }

        var detail = string.Join("、", scored
            .Where(x => x.Reachable && keep.Contains(x.Ticket.Id))
            .OrderByDescending(x => x.Score)
            .Select(x => $"{x.Ticket.CityA}↔{x.Ticket.CityB}({x.Ticket.Points}分,需{x.NeedCars}节)"));

        return new GameAction
        {
            Kind = ActionKind.KeepTickets,
            TicketIds = keep,
            Reasoning = $"本地算法：按进路性价比留 {keep.Count} 张 → {detail}"
        };
    }
}
