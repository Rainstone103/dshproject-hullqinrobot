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

        // 只规划还没完成的车票：两端已经有自己的连通路径就不必再管
        var myNet = BuildGraph(snap, occupied, onlyMine: true);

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
