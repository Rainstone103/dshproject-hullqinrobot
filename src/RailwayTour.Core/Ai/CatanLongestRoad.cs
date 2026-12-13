using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 卡坦岛「最长道路」奖励（+2 分）的规划。
///
/// 用户提醒：卡坦岛最长路也加分，规划时也要考虑。
/// 之前 CatanBrain 只在注释里提了一句「扩张 + 最长道路奖励」，
/// 实际选路完全没有考虑它。
///
/// 规则要点：
///   · 最长连续道路 ≥5 条才有资格拿奖励（+2 分）
///   · 奖励归最长的那位；并列时谁都不拿
///   · 道路必须连续，且不能穿过对手的村庄/城市（会截断）
///
/// 实现难点：快照里的道路只有屏幕坐标（X/Y），没有端点信息。
/// 所以用「坐标邻近」判断两条路是否相连——同一格边长约 20~30px。
/// 这个近似足够用来做「哪条路能延长最长链」的排序。
/// </summary>
public static class CatanLongestRoad
{
    /// <summary>拿到最长道路奖励所需的最少连续条数。</summary>
    public const int MinForBonus = 5;

    /// <summary>
    /// 兜底的相连判定阈值（屏幕像素）。
    ///
    /// 只在推不出格距时使用——比如棋盘上只有 1 条路、
    /// 或者坐标全是同一个点（探测失败）。
    /// </summary>
    private const int FallbackJoinDistance = 34;

    /// <summary>
    /// 从棋盘上所有道路的坐标分布推断「六边形边长」（屏幕像素）。
    ///
    /// 为什么需要动态算：卡坦棋盘可以缩放，写死 34px 在大棋盘上
    /// 会把相邻的路判成不相连（最长链算短了），在小棋盘上又会把
    /// 相隔一格的路判成相连（最长链算长了）。两种都会让 AI 的
    /// 「+2 分」规划跑偏。
    ///
    /// 做法：卡坦的道路都是六边形网格的边，相邻两条路中心之间的距离
    /// 恰好等于格距（六边形边长）。所以取所有道路两两距离的
    /// **最小值**作为格距估计——最小值对应的一定是最近的一对相邻路。
    ///
    /// 兜底策略（用户要求「原方案兜底」）：
    ///   · 道路少于 2 条 → 用 FallbackJoinDistance
    ///   · 最小距离异常（0 或过大）→ 用 FallbackJoinDistance
    ///   · 算出来的格距仍然按 1.45 倍作为相连阈值（相邻路允许少量像素误差）
    /// </summary>
    private static double EstimateJoinDistance(IReadOnlyList<CatanBuilding> roads)
    {
        if (roads.Count < 2) return FallbackJoinDistance;

        var min = double.MaxValue;

        for (var i = 0; i < roads.Count; i++)
        {
            for (var j = i + 1; j < roads.Count; j++)
            {
                var d = Distance(roads[i], roads[j]);
                if (d > 0 && d < min) min = d;
            }
        }

        // 推不出合理格距 → 兜底
        if (min == double.MaxValue || min <= 0) return FallbackJoinDistance;

        // 卡坦格距在常见缩放下大约 18~60px；超出范围说明坐标不可靠
        if (min < 8 || min > 120) return FallbackJoinDistance;

        // 相邻道路中心距 = 格距；允许 45% 的像素误差
        return min * 1.45;
    }

    /// <summary>当前棋盘推断出的相连判定距离（像素）。</summary>
    public static double NearDistance(CatanSnapshot snap) => EstimateJoinDistance(snap.Roads);

    /// <summary>只算我的道路。</summary>
    private static List<CatanBuilding> MyRoads(CatanSnapshot snap)
        => snap.Roads.Where(r => r.IsMine).ToList();

    /// <summary>
    /// 我当前最长连续道路的条数。
    /// </summary>
    public static int Length(CatanSnapshot snap) => Length(snap, null);

    /// <summary>假设再修一条（给定坐标）之后的最长连续道路条数。</summary>
    public static int LengthAfter(CatanSnapshot snap, int x, int y)
        => Length(snap, new CatanBuilding { X = x, Y = y, IsMine = true });

    private static int Length(CatanSnapshot snap, CatanBuilding? extra)
    {
        var roads = MyRoads(snap);
        if (extra != null) roads.Add(extra);
        if (roads.Count == 0) return 0;

        // 动态格距（原方案兜底）
        var join = EstimateJoinDistance(roads);

        // 建邻接：两条路中心距在格距容差内即视为相连
        var adj = new Dictionary<int, List<int>>();
        for (var i = 0; i < roads.Count; i++) adj[i] = new List<int>();

        for (var i = 0; i < roads.Count; i++)
        {
            for (var j = i + 1; j < roads.Count; j++)
            {
                if (Distance(roads[i], roads[j]) > join) continue;
                adj[i].Add(j);
                adj[j].Add(i);
            }
        }

        // DFS 求最长简单路径（道路最多 15 条，可行）
        var best = 0;
        var seen = new HashSet<int>();

        void Dfs(int cur, int len)
        {
            if (len > best) best = len;
            foreach (var next in adj[cur])
            {
                if (!seen.Add(next)) continue;
                Dfs(next, len + 1);
                seen.Remove(next);
            }
        }

        for (var i = 0; i < roads.Count; i++)
        {
            seen.Clear();
            seen.Add(i);
            Dfs(i, 1);
        }

        return best;
    }

    /// <summary>
    /// 判断某个坐标是否落在我的道路/建筑邻域内（同一套动态格距）。
    /// 供 CatanBrain 判断「这条路接不接得上我的网络」。
    /// </summary>
    public static bool IsNear(CatanSnapshot snap, int x, int y, bool includeBuildings = true)
    {
        var roads = snap.Roads.ToList();
        var join = EstimateJoinDistance(roads);
        var probe = new CatanBuilding { X = x, Y = y };

        foreach (var r in roads)
        {
            if (Distance(r, probe) <= join) return true;
        }

        if (includeBuildings)
        {
            foreach (var b in snap.Villages.Concat(snap.Cities))
            {
                if (!b.IsMine) continue;
                if (Distance(b, probe) <= join) return true;
            }
        }

        return false;
    }

    /// <summary>两条路之间的像素距离。</summary>
    public static double Distance(CatanBuilding a, CatanBuilding b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>是否已经拿到最长道路奖励（≥5 条连续且领先）。</summary>
    public static bool HasBonus(CatanSnapshot snap)
    {
        var mine = Length(snap);
        if (mine < MinForBonus) return false;

        // 对手里最长的
        var opp = snap.Roads.Where(r => !r.IsMine).ToList();
        if (opp.Count < MinForBonus) return true;

        // 简化：只看对手条数是否超过我（精确的对手连续长度需要同样算法，
        // 但快照里对手道路归属不一定可靠，用条数做保守估计）
        return opp.Count < mine;
    }

    /// <summary>
    /// 修一条路能把最长链延长多少（0 表示接不上，1 表示延长 1 条）。
    /// 用于在多个道路目标里优先挑「能延长最长链」的。
    /// </summary>
    public static int GainFrom(CatanSnapshot snap, int x, int y)
        => LengthAfter(snap, x, y) - Length(snap);

    /// <summary>
    /// 还需要修几条才能拿到奖励（已经拿到返回 0）。
    /// </summary>
    public static int MissingForBonus(CatanSnapshot snap)
    {
        if (HasBonus(snap)) return 0;
        var cur = Length(snap);
        return Math.Max(0, MinForBonus - cur);
    }
}
