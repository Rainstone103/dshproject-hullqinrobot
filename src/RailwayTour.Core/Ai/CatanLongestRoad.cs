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

    /// <summary>两条路端点距离小于这个值就算相连（屏幕像素）。</summary>
    private const int JoinDistance = 34;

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

        // 建邻接：两条路端点靠近即视为相连
        var adj = new Dictionary<int, List<int>>();
        for (var i = 0; i < roads.Count; i++) adj[i] = new List<int>();

        for (var i = 0; i < roads.Count; i++)
        {
            for (var j = i + 1; j < roads.Count; j++)
            {
                if (Distance(roads[i], roads[j]) > JoinDistance) continue;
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

    private static double Distance(CatanBuilding a, CatanBuilding b)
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
