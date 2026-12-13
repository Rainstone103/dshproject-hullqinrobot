using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 铁路路线规划：为车票找一条「最省车卡」的路径。
///
/// 为什么需要它：
/// 原来的本地算法只按「得分×10 + 节数」挑路，完全不看车票。
/// 结果就是用户看到的那样：车票是「洛杉矶→纽约」「芝加哥→圣菲」，
/// AI 却去修「洛杉矶→拉斯维加斯」和「艾尔帕索→圣菲」这种毫不相干的路。
///
/// 现在的做法：
///   1. 把棋盘建成城市图（节点=城市，边=可用路线）
///   2. 对每张车票用 Dijkstra 求最便宜路径（代价 = 节数，越短越省车卡）
///   3. 把所有车票的路径并成一张「计划」，只在计划里的路上修
///   4. 计划走不通（对手已占）时自动改道
/// </summary>
public static class RoutePlanner
{
    /// <summary>一条规划出来的边：某张车票路径上的一段。</summary>
    public sealed record PlanStep(Route Route, int TicketId, string TicketText);

    /// <summary>
    /// 为所有车票规划路径，返回「该修哪些路」的有序集合。
    ///
    /// 多条车票共用的路段只算一次（这正是「洛杉矶→芝加哥→纽约」这种
    /// 串联路线的价值：一段路服务两张票）。
    /// </summary>
    public static List<PlanStep> BuildPlan(GameSnapshot snap)
    {
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var result = new List<PlanStep>();
        var seen = new HashSet<int>();

        // 只规划还没完成的车票：两端已经有**我自己的**连通路径就不必再管。
        // 注意不能把「所有被占的路」都当自己的——对手的路不能算进我的网，
        // 否则会误判车票已完成，于是完全不做规划。
        var myNet = BuildMyGraph(snap);

        foreach (var ticket in snap.MyTickets)
        {
            if (IsConnected(myNet, ticket.CityA, ticket.CityB)) continue;

            var path = ShortestPath(snap, occupied, ticket.CityA, ticket.CityB);
            if (path == null || path.Count == 0) continue;

            foreach (var r in path)
            {
                if (!seen.Add(r.Id)) continue;   // 已规划过的路段不重复
                result.Add(new PlanStep(r, ticket.Id, ticket.ToString()));
            }
        }

        return result;
    }

    /// <summary>
    /// 只由「我自己修的路」构成的图。
    ///
    /// 靠 OwnerSeat 判断归属（从 aria-label 的「玩家N已修建」读出来）。
    /// 拿不到归属信息时（OwnerSeat 全是 0）退化为「不假设任何路是我的」，
    /// 这样宁可多规划一次，也不会误判成已完成。
    /// </summary>
    private static Dictionary<string, List<(string To, Route Route)>> BuildMyGraph(GameSnapshot snap)
    {
        var g = new Dictionary<string, List<(string, Route)>>(StringComparer.Ordinal);
        var mySeat = snap.MySeatNumber;

        foreach (var r in snap.Routes)
        {
            if (r.OwnerSeat <= 0) continue;          // 没修
            if (mySeat > 0 && r.OwnerSeat != mySeat) continue;   // 对手的

            if (!g.TryGetValue(r.CityA, out var la)) { la = new List<(string, Route)>(); g[r.CityA] = la; }
            if (!g.TryGetValue(r.CityB, out var lb)) { lb = new List<(string, Route)>(); g[r.CityB] = lb; }
            la.Add((r.CityB, r));
            lb.Add((r.CityA, r));
        }

        return g;
    }

    /// <summary>
    /// 把规划渲染成一段可以直接记进笔记的文本。
    ///
    /// 用户要求：「模型先根据车票规划路径，记在小本本上，然后按部就班执行」。
    /// 所以规划只在**开局（第一次拿到车票）时做一次**，写进 AI 自己的笔记，
    /// 之后每回合照着笔记走，而不是每回合重新规划（那样会反复变卦）。
    /// </summary>
    public static string RenderForNotes(GameSnapshot snap)
    {
        var plan = BuildPlan(snap);
        if (plan.Count == 0) return string.Empty;

        var lines = new List<string> { "我的车票路线计划（按顺序修，别乱修别的路）：" };

        // 按车票分组，每张票一条「A→B→C」的链
        foreach (var g in plan.GroupBy(p => p.TicketId))
        {
            var ticket = snap.MyTickets.FirstOrDefault(t => t.Id == g.Key);
            var cities = new List<string>();

            foreach (var step in g)
            {
                if (cities.Count == 0) cities.Add(step.Route.CityA);
                cities.Add(step.Route.CityB);
            }

            var routeIds = string.Join(",", g.Select(s => s.Route.Id));
            lines.Add($"· 车票「{ticket}」：{string.Join("→", cities)}（路段 id: {routeIds}）");
        }

        var totalLen = plan.Sum(p => p.Route.Length);
        lines.Add($"共 {plan.Count} 段，合计 {totalLen} 节车卡。按 id 顺序修，修完一张票再修下一张。");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// 判断是否该「重新规划」：车票变了、或原计划的路被对手占了。
    /// 没变化就继续照旧笔记执行，避免每回合反复改主意。
    /// </summary>
    public static bool NeedsReplan(GameSnapshot snap, string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return true;

        var plan = BuildPlan(snap);
        if (plan.Count == 0) return false;   // 都连通了，不用重规划

        // 笔记里记的路段 id 是否还全都可用
        foreach (var step in plan)
        {
            if (!notes.Contains($"id: {step.Route.Id}") && !notes.Contains($",{step.Route.Id}") &&
                !notes.Contains($"{step.Route.Id},") && !notes.Contains($"{step.Route.Id}）"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 一对城市的双线是否已被占用（2～3 人局时双线只能占 1 条）。
    ///
    /// 规则：2～3 人局，相邻城市之间的两条平行路只能修其中一条；
    /// 4～5 人局两条都能修。所以少人局里「另一条平行线」不是可用备选，
    /// 寻路必须把它当成同一段已被占。
    /// </summary>
    public static bool IsPairBlocked(GameSnapshot snap, Route route)
    {
        if (route.ParallelCount <= 1) return false;

        var players = Math.Max(2, snap.Seats.Count(s => s.Occupied));
        if (players >= 4) return false;   // 4 人以上双线都能用

        var occupied = snap.OccupiedRouteIds.ToHashSet();
        return snap.Routes.Any(r =>
            r.Id != route.Id &&
            occupied.Contains(r.Id) &&
            ((r.CityA == route.CityA && r.CityB == route.CityB) ||
             (r.CityA == route.CityB && r.CityB == route.CityA)));
    }

    /// <summary>
    /// 在计划里挑下一步该修的路。
    ///
    /// 优先级：
    ///   1. 已经付得起的（马上能修）
    ///   2. 离自己铁路网最近的（保证路是连起来的，不是东一块西一块）
    ///   3. 被多张车票共用的（一段路服务两张票，最划算）
    /// </summary>
    public static Route? PickNextRoute(GameSnapshot snap, IEnumerable<PlanStep> plan)
    {
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var myCities = CitiesOnMyNetwork(snap);

        var candidates = plan
            .Where(p => !occupied.Contains(p.Route.Id))
            .ToList();

        if (candidates.Count == 0) return null;

        // 每段路被几张车票用到
        var shared = candidates
            .GroupBy(p => p.Route.Id)
            .ToDictionary(g => g.Key, g => g.Count());

        return candidates
            .Select(p => p.Route)
            .DistinctBy(r => r.Id)
            .OrderByDescending(r => CanAfford(snap, r) ? 1 : 0)          // 付得起的优先
            .ThenByDescending(r => shared.TryGetValue(r.Id, out var n) ? n : 1)  // 多票共用优先
            .ThenBy(r => DistanceToMyNet(r, myCities))                  // 离自己的网近的优先
            .ThenBy(r => r.Length)                                      // 短的好修
            .FirstOrDefault();
    }

    /// <summary>
    /// 从任意一端接进我的铁路网还要走几步（BFS 层数）。
    /// 自己的网为空时返回 0（开局随便起）。
    /// </summary>
    private static int DistanceToMyNet(Route route, HashSet<string> myCities)
    {
        if (myCities.Count == 0) return 0;
        if (myCities.Contains(route.CityA) || myCities.Contains(route.CityB)) return 0;
        return 1;   // 简化：不在一跳内也允许，只是排在后面
    }

    /// <summary>我的铁路网覆盖了哪些城市（用已占路线里属于我的那些）。</summary>
    private static HashSet<string> CitiesOnMyNetwork(GameSnapshot snap)
    {
        var mine = snap.OccupiedRouteIds.ToHashSet();
        var cities = new HashSet<string>(StringComparer.Ordinal);

        // 注意：OccupiedRouteIds 含对手的路，这里只能近似——
        // 把「我车票端点」也算进网里，避免开局时网为空导致排序失效。
        foreach (var t in snap.MyTickets)
        {
            cities.Add(t.CityA);
            cities.Add(t.CityB);
        }

        foreach (var r in snap.Routes)
        {
            if (!mine.Contains(r.Id)) continue;
            cities.Add(r.CityA);
            cities.Add(r.CityB);
        }

        return cities;
    }

    // ---------------------------------------------------------------- 图算法

    private static Dictionary<string, List<(string To, Route Route)>> BuildGraph(
        GameSnapshot snap, HashSet<int> occupied, bool onlyMine)
    {
        var g = new Dictionary<string, List<(string, Route)>>(StringComparer.Ordinal);

        void Add(string a, string b, Route r)
        {
            if (!g.TryGetValue(a, out var la)) { la = new List<(string, Route)>(); g[a] = la; }
            if (!g.TryGetValue(b, out var lb)) { lb = new List<(string, Route)>(); g[b] = lb; }
            la.Add((b, r));
            lb.Add((a, r));
        }

        foreach (var r in snap.Routes)
        {
            if (onlyMine && !occupied.Contains(r.Id)) continue;
            if (!onlyMine && occupied.Contains(r.Id)) continue;

            // 少人局的双线只能占 1 条：另一条平行线也不可走，
            // 否则寻路会以为「还有一条平行的能过」而规划出一条走不通的路。
            if (!onlyMine && IsPairBlocked(snap, r)) continue;
            Add(r.CityA, r.CityB, r);
        }

        return g;
    }

    private static bool IsConnected(
        Dictionary<string, List<(string To, Route Route)>> graph, string from, string to)
    {
        if (from == to) return true;
        if (!graph.ContainsKey(from)) return false;

        var seen = new HashSet<string>(StringComparer.Ordinal) { from };
        var queue = new Queue<string>();
        queue.Enqueue(from);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur == to) return true;
            if (!graph.TryGetValue(cur, out var edges)) continue;
            foreach (var (next, _) in edges)
            {
                if (seen.Add(next)) queue.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>
    /// Dijkstra：求 from→to 最省车卡的路径（代价 = 节数）。
    /// 已占的路不能走，所以要绕路。
    /// </summary>
    public static List<Route>? ShortestPath(
        GameSnapshot snap, HashSet<int> occupied, string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return null;
        if (from == to) return new List<Route>();

        var graph = BuildGraph(snap, occupied, onlyMine: false);
        if (!graph.ContainsKey(from) || !graph.ContainsKey(to)) return null;

        var dist = new Dictionary<string, double>(StringComparer.Ordinal) { [from] = 0 };
        var prev = new Dictionary<string, (string City, Route Route)>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        // 城市数量很少（几十个），线性找最小值足够
        while (true)
        {
            string? cur = null;
            var bestD = double.MaxValue;
            foreach (var kv in dist)
            {
                if (visited.Contains(kv.Key)) continue;
                if (kv.Value < bestD) { bestD = kv.Value; cur = kv.Key; }
            }
            if (cur == null) break;
            if (cur == to) break;

            visited.Add(cur);

            foreach (var (next, route) in graph[cur])
            {
                if (visited.Contains(next)) continue;

                // 代价用节数：越短越省车卡。灰路略贵一点（要用任意色，灵活性差）。
                var w = route.Length + (route.IsGray ? 0.5 : 0);
                var nd = bestD + w;

                if (!dist.TryGetValue(next, out var old) || nd < old)
                {
                    dist[next] = nd;
                    prev[next] = (cur, route);
                }
            }
        }

        if (!dist.ContainsKey(to)) return null;

        var path = new List<Route>();
        var node = to;
        var guard = 0;
        while (node != from && guard++ < 200)
        {
            if (!prev.TryGetValue(node, out var step)) return null;
            path.Add(step.Route);
            node = step.City;
        }

        path.Reverse();
        return path;
    }

    /// <summary>手上有足够同色（含火车头万能）来修这条路。</summary>
    public static bool CanAfford(GameSnapshot snap, Route route)
    {
        if (route.Length <= 0) return false;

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
}
