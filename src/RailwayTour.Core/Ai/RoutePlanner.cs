using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 铁路路线规划：为车票找路径，并决定「下一步修哪条」。
///
/// 用户明确要求的四点能力：
///   1. 可以绕路（自己修好的路免费通行，能借道既有网络）
///   2. 可以规划多条独立线路（一张票走一条，不必强行走同一条主干）
///   3. 可以规划「站点接入既有线」的线路（先修一小段接进已有网络）
///   4. 优先完成更高分或更简单的车票（先吃容易的，难的放后面）
///
/// 早期版本的两个错误：
///   · 寻路时把所有「已占」路线都当成不可走 —— 连自己修好的都堵死了，
///     于是既不能借道、也不能接入既有线，每次都得从头铺一条。
///   · 所有车票强行合并成一张计划，导致为了共用主干绕远路。
/// </summary>
public static class RoutePlanner
{
    /// <summary>一条规划出来的边：某张车票路径上的一段。</summary>
    public sealed record PlanStep(Route Route, int TicketId, string TicketText)
    {
        /// <summary>这段是否已经修好（自己的路，免费通行，不需要再修）。</summary>
        public bool AlreadyBuilt { get; init; }
    }

    /// <summary>
    /// 一张车票的完整规划。
    /// </summary>
    public sealed record TicketPlan(
        Ticket Ticket,
        List<Route> Path,
        List<Route> Missing,
        int NeedCars,
        double Difficulty);

    // ---------------------------------------------------------------- 图与归属

    /// <summary>我自己修的路（免费通行）。</summary>
    private static HashSet<int> MyRoutes(GameSnapshot snap)
    {
        return RoutesOwnedBy(snap, snap.MySeatNumber);
    }

    /// <summary>
    /// 指定座位拥有的路段 id 集合。
    ///
    /// 公开出来是为了算「对手最长铁路」——
    /// 不对比对手的话，模型不知道自己该不该去争那 10 分。
    /// </summary>
    public static HashSet<int> RoutesOwnedBy(GameSnapshot snap, int seat)
    {
        var mine = new HashSet<int>();
        if (seat <= 0) return mine;

        foreach (var r in snap.Routes)
        {
            if (r.OwnerSeat != seat) continue;
            mine.Add(r.Id);
        }

        return mine;
    }

    /// <summary>
    /// 建城市图。已占路线里，**只有自己的路可以通行**（免费）；
    /// 对手的路走不了；少人局的双线若已占一条，另一条也不可走。
    /// </summary>
    private static Dictionary<string, List<(string To, Route Route)>> BuildGraph(
        GameSnapshot snap, HashSet<int>? extraBlocked = null)
    {
        var g = new Dictionary<string, List<(string, Route)>>(StringComparer.Ordinal);
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        if (extraBlocked != null) occupied.UnionWith(extraBlocked);
        var mine = MyRoutes(snap);

        void Add(string a, string b, Route r)
        {
            if (!g.TryGetValue(a, out var la)) { la = new List<(string, Route)>(); g[a] = la; }
            if (!g.TryGetValue(b, out var lb)) { lb = new List<(string, Route)>(); g[b] = lb; }
            la.Add((b, r));
            lb.Add((a, r));
        }

        foreach (var r in snap.Routes)
        {
            var isMine = mine.Contains(r.Id);
            var isOpponent = occupied.Contains(r.Id) && !isMine;

            if (isOpponent) continue;                        // 对手的路走不了
            if (!isMine && IsPairBlocked(snap, r)) continue; // 双线被占的那对

            Add(r.CityA, r.CityB, r);
        }

        return g;
    }

    // ---------------------------------------------------------------- 单票规划

    /// <summary>
    /// 为单张车票求最省路径。
    ///
    /// 权重设计（这决定了「绕路」和「接入既有线」的取舍）：
    ///   · 自己已修的路 = 0（免费，鼓励借道既有网络）
    ///   · 需要新修的路 = 节数（越短越省车卡）
    ///   · 灰路略贵（要用任意色，灵活性差）
    ///
    /// 因为自有路段权重为 0，Dijkstra 会自然倾向
    /// 「先接进已有网络，再沿网络延伸」，也就是用户说的「站点接入既有线」。
    /// </summary>
    public static TicketPlan? PlanTicket(GameSnapshot snap, Ticket ticket, HashSet<int>? extraBlocked = null)
    {
        if (string.IsNullOrWhiteSpace(ticket.CityA) || string.IsNullOrWhiteSpace(ticket.CityB))
            return null;

        var graph = BuildGraph(snap, extraBlocked);
        if (!graph.ContainsKey(ticket.CityA) || !graph.ContainsKey(ticket.CityB))
            return null;

        if (ticket.CityA == ticket.CityB)
            return new TicketPlan(ticket, new List<Route>(), new List<Route>(), 0, 0);

        var mine = MyRoutes(snap);
        var myCities = CitiesOnMyNetwork(snap, mine);

        // 「最长铁路 +10 分」的取舍 —— 用户给出的具体阈值：
        //
        //   如果「接入既有线」比「小绕路」只省 0~2 张车卡，
        //   那就该酌情绕路：省下的 1~2 张牌换不来 +10 分，
        //   而绕路能把最长链串得更长。
        //
        // 实现方式：给「接进已有网络」的路加 2.5 的惩罚。
        //   · 接入省 0~2 张 → 加惩罚后不划算 → 选绕路 ✅
        //   · 接入省 3 张以上 → 仍然划算 → 选接入 ✅
        // 这样「接入既有线」的真正价值（省一大截）还在，
        // 但不会为了省一两张牌牺牲最长链。
        const double AttachPenalty = 2.5;

        /// <summary>
        /// 彩色线缺卡时，每缺一张加多少代价。
        ///
        /// 为什么需要：双线路是「同一对城市、两条不同颜色的线」。
        /// 手上红卡多就该选红线。之前完全不看颜色，
        /// 于是会规划一条恰好排在前面但根本凑不出颜色的线，
        /// 然后一直卡着修不了（用户反馈「双线双色要合理选择对应颜色的线」）。
        /// 5.0 足够让它宁可多绕一节，也不去选买不起的颜色。
        /// </summary>
        const double ColorShortPenalty = 5.0;

        var dist = new Dictionary<string, double>(StringComparer.Ordinal) { [ticket.CityA] = 0 };
        var prev = new Dictionary<string, (string City, Route Route)>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            string? cur = null;
            var bestD = double.MaxValue;
            foreach (var kv in dist)
            {
                if (visited.Contains(kv.Key)) continue;
                if (kv.Value < bestD) { bestD = kv.Value; cur = kv.Key; }
            }
            if (cur == null || cur == ticket.CityB) break;

            visited.Add(cur);

            foreach (var (next, route) in graph[cur])
            {
                if (visited.Contains(next)) continue;

                double w;
                if (mine.Contains(route.Id))
                {
                    // 走自己的路免费，但如果这一步是「接进既有网络」，
                    // 加惩罚让绕路（多修几节延长最长链）更有吸引力。
                    var attaching = !myCities.Contains(cur) && myCities.Contains(next);
                    w = attaching ? AttachPenalty : 0.0;
                }
                else
                {
                    w = route.Length + (route.IsGray ? 0.5 : 0);

                    // 颜色可行性：买不起的彩色线要重罚，否则会规划一条
                    // 「看起来更短、实际凑不出这个颜色」的路线，
                    // 最后卡在那里永远修不了。
                    //
                    // 双线路尤其关键：同一对城市有两条不同颜色的线，
                    // 手上红卡多就该选红线，而不是恰好排在前面的蓝线。
                    if (route.Color != TrainColor.Unknown &&
                        route.Color != TrainColor.Locomotive)
                    {
                        var need = route.Length;
                        var have = ColorCount(snap, route.Color) + LocoCount(snap);
                        if (have < need)
                            w += (need - have) * ColorShortPenalty;
                    }
                }

                var nd = bestD + w;
                if (!dist.TryGetValue(next, out var old) || nd < old)
                {
                    dist[next] = nd;
                    prev[next] = (cur, route);
                }
            }
        }

        if (!dist.ContainsKey(ticket.CityB)) return null;

        var path = new List<Route>();
        var node = ticket.CityB;
        var guard = 0;
        while (node != ticket.CityA && guard++ < 200)
        {
            if (!prev.TryGetValue(node, out var step)) return null;
            path.Add(step.Route);
            node = step.City;
        }

        path.Reverse();

        // 双线择优：Dijkstra 选中的可能是一条「恰好排前面但颜色凑不出」的线。
        // 同一对城市若有另一条更好凑的平行线，换成它。
        // 用户要求「双线双色要合理选择对应颜色的线」。
        for (var i = 0; i < path.Count; i++)
        {
            var better = PickBetterParallel(snap, path[i]);
            if (better != null && better.Id != path[i].Id && !mine.Contains(better.Id))
                path[i] = better;
        }

        var missing = path.Where(r => !mine.Contains(r.Id)).ToList();
        var needCars = missing.Sum(r => r.Length);

        // 难度：要新修的车卡数 + 受双线限制的段数（越少越好完成）
        var difficulty = needCars + missing.Count(r => r.ParallelCount > 1) * 0.5;

        return new TicketPlan(ticket, path, missing, needCars, difficulty);
    }

    /// <summary>
    /// 所有车票各自的规划，按「好完成」排序。
    ///
    /// 用户要求「车票优先完成更高分或更简单的」：
    /// 排序键 = 分数高 且 车卡需求少。
    /// 用 分数/需求 的比值，兼顾两者；需求为 0（已完成）排最前。
    /// </summary>
    public static List<TicketPlan> PlanAllTickets(GameSnapshot snap)
    {
        var plans = new List<TicketPlan>();

        foreach (var t in snap.MyTickets)
        {
            var p = PlanTicket(snap, t);
            if (p != null) plans.Add(p);
        }

        return plans
            .OrderBy(p => p.NeedCars == 0 ? 0 : 1)                       // 已完成的先记账
            .ThenByDescending(p => p.NeedCars == 0 ? 0 : p.Ticket.Points / Math.Max(1, p.NeedCars))
            .ThenBy(p => p.Difficulty)
            .ThenByDescending(p => p.Ticket.Points)
            .ToList();
    }

    // ---------------------------------------------------------------- 汇总计划

    /// <summary>
    /// 汇总所有车票的规划，返回「还要修哪些路」。
    ///
    /// 每条票各自一条线路（用户要求「可以规划多条独立线路」），
    /// 路段按 id 去重；已经修好的不再列入。
    /// </summary>
    public static List<PlanStep> BuildPlan(GameSnapshot snap)
    {
        var mine = MyRoutes(snap);
        var result = new List<PlanStep>();
        var seen = new HashSet<int>();

        foreach (var p in PlanAllTickets(snap))
        {
            foreach (var r in p.Path)
            {
                if (mine.Contains(r.Id)) continue;   // 已修好，不用再修
                if (!seen.Add(r.Id)) continue;       // 多票共用只列一次
                result.Add(new PlanStep(r, p.Ticket.Id, p.Ticket.ToString()));
            }
        }

        result = MergeIsolatedSegments(snap, result, mine);
        result = ExtendForLongestRailway(snap, result, mine);
        return result;
    }

    /// <summary>
    /// 为了「最长铁路 +10 分」主动延长自己的主干线。
    ///
    /// 为什么需要（用户实战截图）：
    ///   本地 AI 铁路 51 / 奖励 0 / 最长 21，真人铁路 67 / 奖励 10 / 最长 33。
    ///   AI 车票分反而更高（33 vs 25），说明选票没问题，
    ///   **纯粹是没去争那 10 分最长铁路奖励**。
    ///
    /// 之前的实现只在 PickNextRoute 里对「已经在规划上的路」排个序，
    /// 从没把「为了变长而修一条新路」纳入规划，所以主干线停在 21 节就不动了。
    ///
    /// 做法：从我的路网两端向外找最便宜的延伸，接上一条能变长的空路，
    /// 加进规划（排在最后，不影响先做车票）。
    /// </summary>
    private static List<PlanStep> ExtendForLongestRailway(
        GameSnapshot snap, List<PlanStep> plan, HashSet<int> mine)
    {
        // 只在「车票都规划完了、还有富余车卡」时才去争最长铁路。
        // 车票是硬收益，最长铁路是锦上添花，优先级必须在车票之后。
        var needForTickets = plan.Sum(p => p.Route.Length);
        var myCars = snap.MyTrainCars;
        if (myCars <= 0) return plan;

        // 车卡不够完成车票 → 不折腾
        var hand = snap.Seats.FirstOrDefault(s => s.IsMe)?.HandCount ?? 0;
        if (needForTickets > hand + myCars / 2) return plan;

        var built = new HashSet<int>(mine);
        var planned = plan.Select(p => p.Route.Id).ToHashSet();

        // 我的网络端点（度 <= 1 的城市）
        var myCities = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in snap.Routes)
        {
            if (!built.Contains(r.Id)) continue;
            myCities[r.CityA] = myCities.GetValueOrDefault(r.CityA) + 1;
            myCities[r.CityB] = myCities.GetValueOrDefault(r.CityB) + 1;
        }
        if (myCities.Count == 0) return plan;

        var ends = myCities.Where(kv => kv.Value <= 1).Select(kv => kv.Key).ToHashSet();
        if (ends.Count == 0) ends = myCities.Keys.ToHashSet();

        var best = snap.Routes
            .Where(r => !built.Contains(r.Id) && !planned.Contains(r.Id))
            .Where(r => !IsPairBlocked(snap, r))
            .Where(r => ends.Contains(r.CityA) || ends.Contains(r.CityB))
            .Where(r => CanAfford(snap, r))
            .OrderBy(r => r.Length)
            .ThenByDescending(r => r.Points)
            .FirstOrDefault();

        if (best == null) return plan;

        // 标记成「最长铁路延伸」，便于日志和 prompt 说明意图
        plan.Add(new PlanStep(best, -1, "最长铁路延伸"));
        return plan;
    }

    /// <summary>
    /// 把互不相连的规划段接起来。
    ///
    /// 为什么需要：每张票独立寻路时，两条线路可能各自成立、
    /// 但在图上彼此孤立。用户截图里就是这样——绿色路网分成三段
    /// （西雅图一小段、芝加哥—匹兹堡、亚特兰大—罗利），
    /// 每段都推进不了任何一张完整的票，等于白花车卡。
    ///
    /// 做法：把「我已有的路 + 规划要修的路」合起来看成一张网，
    /// 找出互不相连的连通分量。如果分量 >1，就用最省的路把它们连起来。
    /// 这样既保留「每张票各自最省」的优点，又保证最终连成一张网。
    /// </summary>
    private static List<PlanStep> MergeIsolatedSegments(
        GameSnapshot snap, List<PlanStep> plan, HashSet<int> mine)
    {
        if (plan.Count == 0) return plan;

        var built = new HashSet<int>(mine);
        var planned = plan.ToDictionary(p => p.Route.Id, p => p);

        // 迭代几次：每轮合并一对分量，直到只剩一个（或连不上）
        for (var guard = 0; guard < 8; guard++)
        {
            var comps = Components(snap, built, planned.Keys);
            if (comps.Count <= 1) break;

            // 找连接任意两个分量的最省路（优先已规划的路段，其次新路）
            var best = FindBridge(snap, comps, built, planned);
            if (best == null) break;

            if (!planned.ContainsKey(best.Id))
            {
                var ticket = snap.MyTickets.FirstOrDefault();
                var text = ticket?.ToString() ?? "连接";
                planned[best.Id] = new PlanStep(best, ticket?.Id ?? 0, text);
                plan.Add(planned[best.Id]);
            }
        }

        return plan;
    }

    /// <summary>把「已修 + 待修」合成一张网，求连通分量（每个分量是一组城市）。</summary>
    private static List<HashSet<string>> Components(
        GameSnapshot snap, HashSet<int> mine, IEnumerable<int> plannedIds)
    {
        var active = new HashSet<int>(mine);
        active.UnionWith(plannedIds);

        var parent = new Dictionary<string, string>(StringComparer.Ordinal);

        string Find(string x)
        {
            if (!parent.ContainsKey(x)) parent[x] = x;
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(string a, string b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb) parent[ra] = rb;
        }

        foreach (var r in snap.Routes)
        {
            if (!active.Contains(r.Id)) continue;
            Union(r.CityA, r.CityB);
        }

        var groups = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var city in parent.Keys.ToList())
        {
            var root = Find(city);
            if (!groups.TryGetValue(root, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                groups[root] = set;
            }
            set.Add(city);
        }

        return groups.Values.ToList();
    }

    /// <summary>找一条能连接两个不同分量的最省路。</summary>
    private static Route? FindBridge(
        GameSnapshot snap, List<HashSet<string>> comps,
        HashSet<int> mine, Dictionary<int, PlanStep> planned)
    {
        var occupied = snap.OccupiedRouteIds.ToHashSet();

        var compOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < comps.Count; i++)
            foreach (var c in comps[i]) compOf[c] = i;

        Route? best = null;
        var bestCost = double.MaxValue;

        foreach (var r in snap.Routes)
        {
            if (occupied.Contains(r.Id) && !mine.Contains(r.Id)) continue;  // 对手的
            if (IsPairBlocked(snap, r)) continue;

            if (!compOf.TryGetValue(r.CityA, out var ca)) continue;
            if (!compOf.TryGetValue(r.CityB, out var cb)) continue;
            if (ca == cb) continue;   // 同一分量，连了没意义

            // 已规划的路段优先（不额外增加施工量）
            var cost = planned.ContainsKey(r.Id)
                ? -1.0
                : r.Length + (r.IsGray ? 0.5 : 0);

            if (cost < bestCost)
            {
                bestCost = cost;
                best = r;
            }
        }

        return best;
    }

    /// <summary>
    /// 在计划里挑下一步该修的路。
    ///
    /// 优先级（对应「优先完成更高分或更简单的车票」）：
    ///   1. 属于最容易完成的那张票（先吃容易的）
    ///   2. 现在付得起
    ///   3. 能接进我已有铁路网（用户要求的「站点接入既有线」）
    ///   4. 多张票共用
    ///   5. 短
    /// </summary>
    public static Route? PickNextRoute(GameSnapshot snap, IEnumerable<PlanStep> plan)
    {
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var mine = MyRoutes(snap);
        var myCities = CitiesOnMyNetwork(snap, mine);

        var steps = plan.Where(p => !occupied.Contains(p.Route.Id) || mine.Contains(p.Route.Id))
                        .Where(p => !mine.Contains(p.Route.Id))   // 已修好的不用挑
                        .ToList();

        if (steps.Count == 0) return null;

        // 每张票的「好完成程度」，用来决定先服务谁
        var ticketRank = PlanAllTickets(snap)
            .Select((p, i) => (p.Ticket.Id, Rank: i))
            .ToDictionary(x => x.Id, x => x.Rank);

        var shared = steps.GroupBy(p => p.Route.Id)
                          .ToDictionary(g => g.Key, g => g.Count());

        // 「最长铁路 +10 分」：算每条候选路能把最长链延长多少。
        // 延长得多 = 更好的进路，优先它（用户要求）。
        var baseChain = LongestChain(snap, mine);
        var gain = steps
            .GroupBy(p => p.Route.Id)
            .Select(g => g.First())
            .ToDictionary(p => p.Route.Id, p => LongestChainAfter(snap, p.Route) - baseChain);

        return steps
            .GroupBy(p => p.Route.Id)
            .Select(g => g.First())
            .OrderByDescending(p => CanAfford(snap, p.Route) ? 1 : 0)
            // 「有更好的进路就优先那种进路」：
            // 能延长最长链的排在最前，优先于「先做哪张票」的排序。
            // 因为 +10 分是全局收益，比单张票的性价比更值钱。
            .ThenByDescending(p => gain.TryGetValue(p.Route.Id, out var gn) ? gn : 0)
            .ThenBy(p => ticketRank.TryGetValue(p.TicketId, out var rk) ? rk : 99)
            .ThenBy(p => TouchesMyNet(p.Route, myCities) ? 0 : 1)
            .ThenByDescending(p => shared.TryGetValue(p.Route.Id, out var n) ? n : 1)
            .ThenBy(p => p.Route.Length)
            .Select(p => p.Route)
            .FirstOrDefault();
    }

    /// <summary>这条路是否有一端连着我已有的铁路网（用于「接入既有线」）。</summary>
    private static bool TouchesMyNet(Route route, HashSet<string> myCities)
        => myCities.Count == 0 || myCities.Contains(route.CityA) || myCities.Contains(route.CityB);

    /// <summary>
    /// 我当前最长连续铁路的长度（节数）。
    ///
    /// 游戏结束时最长连续路线 +10 分，所以「修一条能延长最长链的路」
    /// 比「接进既有网络省 1 站」值钱得多。
    /// 这里用 DFS 求最长简单路径（城市几十个，连通分量通常不大）。
    /// </summary>
    public static int LongestChain(GameSnapshot snap, HashSet<int>? mineOverride = null)
    {
        var mine = mineOverride ?? MyRoutes(snap);
        return LongestChainWith(snap, snap.Routes, mine);
    }

    /// <summary>
    /// 修这条路之后，最长连续铁路会变成多少节。
    /// 用于「有更好的进路就优先那种进路」。
    /// </summary>
    public static int LongestChainAfter(GameSnapshot snap, Route route)
    {
        var mine = MyRoutes(snap);

        // 注意：route 可能不在 snap.Routes 里（比如还没修的空路，
        // 或者调用方临时构造的候选路）。
        // 之前只把 id 加进 mine，但 LongestChain 是遍历 snap.Routes 建图的，
        // 不在 snap 里的路根本不会被算进去，结果永远是「延长 0」，
        // 于是「优先延长最长链」这个策略实际上从未生效。
        var routes = snap.Routes;
        var inSnapshot = routes.Any(r => r.Id == route.Id);

        if (!inSnapshot)
        {
            routes = new List<Route>(routes) { route };
        }

        mine.Add(route.Id);
        return LongestChainWith(snap, routes, mine);
    }

    /// <summary>用给定的路线集合计算最长链（内部实现，便于注入临时路线）。</summary>
    private static int LongestChainWith(
        GameSnapshot snap, IReadOnlyList<Route> routes, HashSet<int> mine)
    {
        if (mine.Count == 0) return 0;

        var adj = new Dictionary<string, List<(string To, int Len)>>(StringComparer.Ordinal);
        foreach (var r in routes)
        {
            if (!mine.Contains(r.Id)) continue;
            if (!adj.TryGetValue(r.CityA, out var la)) { la = new List<(string, int)>(); adj[r.CityA] = la; }
            if (!adj.TryGetValue(r.CityB, out var lb)) { lb = new List<(string, int)>(); adj[r.CityB] = lb; }
            la.Add((r.CityB, r.Length));
            lb.Add((r.CityA, r.Length));
        }

        return LongestPath(adj);
    }

    /// <summary>
    /// 在无向加权图上求最长简单路径的长度。
    ///
    /// 朴素 DFS 是指数级的，100 条路的地图上会把 AI 卡死
    /// （用户反馈「调度也得改」）。
    /// 这里加两个剪枝：
    ///   1. 分支限界：当前长度 + 剩余可用总长度 &lt;= 已知最优 → 剪掉
    ///   2. 只从「端点」起步（度为 1 或度数小的点），长链的端点一定在叶子附近
    /// </summary>
    private static int LongestPath(Dictionary<string, List<(string To, int Len)>> adj)
    {
        if (adj.Count == 0) return 0;

        var totalLen = adj.Values.Sum(v => v.Sum(e => e.Len)) / 2;
        var best = 0;

        // 起步点：优先度数小的（叶子），长链端点几乎总是叶子
        var starts = adj.Keys
            .OrderBy(k => adj[k].Count)
            .ToList();

        void Dfs(string cur, HashSet<string> seen, int len, int remaining)
        {
            if (len > best) best = len;

            // 分支限界：即使把剩下的全走完也超不过当前最优，就别走了
            if (len + remaining <= best) return;

            if (!adj.TryGetValue(cur, out var nexts)) return;

            foreach (var (to, l) in nexts)
            {
                if (!seen.Add(to)) continue;
                Dfs(to, seen, len + l, remaining - l);
                seen.Remove(to);
            }
        }

        foreach (var start in starts)
        {
            // 已经找到足够长的链时，只从叶子再试；否则全试
            if (best >= totalLen) break;

            var seen = new HashSet<string>(StringComparer.Ordinal) { start };
            Dfs(start, seen, 0, totalLen);
        }

        return best;
    }

    /// <summary>我的铁路网覆盖了哪些城市。</summary>
    /// <summary>
    /// 我的铁路网覆盖了哪些城市（公开版）。
    ///
    /// 给 LocalBrain 用：判断一条路值不值得修时，
    /// 至少要能接上自己的网，否则就是孤立的一段白费车卡。
    /// </summary>
    public static HashSet<string> CitiesOnMyNetwork(GameSnapshot snap)
        => CitiesOnMyNetwork(snap, MyRoutes(snap));

    private static HashSet<string> CitiesOnMyNetwork(GameSnapshot snap, HashSet<int> mine)
    {
        var cities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in snap.Routes)
        {
            if (!mine.Contains(r.Id)) continue;
            cities.Add(r.CityA);
            cities.Add(r.CityB);
        }
        return cities;
    }

    // ---------------------------------------------------------------- 双线规则

    /// <summary>
    /// 在一对城市的双线里挑更该修的那条。
    ///
    /// 双线是「同一对城市、两条不同颜色的平行路」。
    /// 规则上两条都空着时只能选一条（2～3 人局），
    /// 所以**选错颜色就等于这条路废了**：
    /// 手上红卡一堆却选了蓝线，攒够蓝卡要好几轮。
    ///
    /// 用户反馈：「双线双色要合理选择对应颜色的线」。
    ///
    /// 评分（越小越该修）：
    ///   · 已经买得起 → 大幅优先（-100）
    ///   · 缺几张卡 → 每张 +10
    ///   · 灰色/彩色一律可比（灰线只要任意同色，通常更好凑）
    /// </summary>
    public static Route? PickBetterParallel(GameSnapshot snap, Route route)
    {
        if (route.ParallelCount <= 1) return route;

        // 找同一对城市的所有平行线
        var pair = snap.Routes
            .Where(r => r.ParallelCount > 1)
            .Where(r => (r.CityA == route.CityA && r.CityB == route.CityB) ||
                        (r.CityA == route.CityB && r.CityB == route.CityA))
            .ToList();

        if (pair.Count <= 1) return route;

        // 已被占的不考虑。
        // 注意：OccupiedRouteIds 是探测时单独收集的列表，不会随 OwnerSeat 自动更新，
        // 所以两个都要看——只看 OccupiedRouteIds 会漏掉「已标了 OwnerSeat 但没进列表」的情况。
        var occupied = snap.OccupiedRouteIds.ToHashSet();

        var best = pair
            .Where(r => !occupied.Contains(r.Id) && r.OwnerSeat <= 0)
            .OrderBy(r => ColorCost(snap, r))
            .ThenBy(r => r.Id)
            .FirstOrDefault();

        return best ?? route;
    }

    /// <summary>
    /// 修这条彩色线还缺几张卡（灰线按最好凑的颜色算）。
    /// 越小越该修。已买得起返回 0。
    /// </summary>
    public static int ColorCost(GameSnapshot snap, Route route)
    {
        var loco = LocoCount(snap);

        if (route.Color == TrainColor.Unknown || route.Color == TrainColor.Locomotive)
        {
            // 灰线：任意一种颜色凑够就行，取最富裕的那种
            var bestHave = snap.Hand
                .Where(h => h.Color != TrainColor.Locomotive)
                .Select(h => h.Count)
                .DefaultIfEmpty(0)
                .Max();
            return Math.Max(0, route.Length - (bestHave + loco));
        }

        var have = ColorCount(snap, route.Color) + loco;
        return Math.Max(0, route.Length - have);
    }

    /// <summary>
    /// 一对城市的双线是否已被占用（2～3 人局时双线只能占 1 条）。
    ///
    /// 规则：2～3 人局，相邻城市之间的两条平行路只能修其中一条；
    /// 4～5 人局两条都能修。
    /// </summary>
    public static bool IsPairBlocked(GameSnapshot snap, Route route)
    {
        if (route.ParallelCount <= 1) return false;

        var players = Math.Max(2, snap.Seats.Count(s => s.Occupied));
        if (players >= 4) return false;

        var occupied = snap.OccupiedRouteIds.ToHashSet();
        return snap.Routes.Any(r =>
            r.Id != route.Id &&
            occupied.Contains(r.Id) &&
            ((r.CityA == route.CityA && r.CityB == route.CityB) ||
             (r.CityA == route.CityB && r.CityB == route.CityA)));
    }

    // ---------------------------------------------------------------- 给模型看

    /// <summary>把规划渲染成可直接记进笔记的文本。</summary>
    public static string RenderForNotes(GameSnapshot snap)
    {
        var plans = PlanAllTickets(snap);
        if (plans.Count == 0) return string.Empty;

        var lines = new List<string> { "我的车票路线计划（按顺序修，别乱修别的路）：" };

        foreach (var p in plans)
        {
            var cities = new List<string>();
            foreach (var r in p.Path)
            {
                if (cities.Count == 0) cities.Add(r.CityA);
                cities.Add(r.CityB);
            }

            var ids = string.Join(",", p.Missing.Select(r => r.Id));
            var status = p.NeedCars == 0
                ? "已连通 ✅"
                : $"还需 {p.NeedCars} 节（路段 id: {ids}）";

            lines.Add($"· 车票「{p.Ticket}」：{string.Join("→", cities)} {status}");
        }

        var total = plans.Where(p => p.NeedCars > 0).Sum(p => p.NeedCars);
        lines.Add($"合计还需 {total} 节车卡。先做最容易的那张票，做完再做下一张。");

        return string.Join("\n", lines);
    }

    /// <summary>判断是否该重新规划：车票变了或原计划的路被对手占了。</summary>
    public static bool NeedsReplan(GameSnapshot snap, string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return true;

        var plan = BuildPlan(snap);
        if (plan.Count == 0) return false;

        foreach (var step in plan)
        {
            if (!notes.Contains($"{step.Route.Id}")) return true;
        }

        return false;
    }

    /// <summary>手上有足够同色（含火车头万能）来修这条路。</summary>
    /// <summary>手上某个颜色的车卡张数。</summary>
    private static int ColorCount(GameSnapshot snap, TrainColor color)
        => snap.Hand.FirstOrDefault(h => h.Color == color)?.Count ?? 0;

    /// <summary>手上火车头（万能）张数。</summary>
    private static int LocoCount(GameSnapshot snap)
        => ColorCount(snap, TrainColor.Locomotive);

    public static bool CanAfford(GameSnapshot snap, Route route)
    {        if (route.Length <= 0) return false;

        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);
        var loco = hand.TryGetValue(TrainColor.Locomotive, out var l) ? l : 0;

        foreach (var kv in hand)
        {
            if (kv.Key == TrainColor.Locomotive) continue;
            if (kv.Value + loco >= route.Length) return true;
        }

        if (route.Color != TrainColor.Unknown && route.Color != TrainColor.Locomotive)
        {
            var own = hand.TryGetValue(route.Color, out var n) ? n : 0;
            return own + loco >= route.Length;
        }

        return loco >= route.Length;
    }

    /// <summary>兼容旧调用：求 from→to 的最省路径（自有路段免费）。</summary>
    public static List<Route>? ShortestPath(GameSnapshot snap, HashSet<int> occupied, string from, string to)
    {
        var t = new Ticket
        {
            Id = -1, CityA = from, CityB = to, Points = 0, RawText = $"{from} ↔ {to}"
        };
        return PlanTicket(snap, t, occupied)?.Path;
    }
}
