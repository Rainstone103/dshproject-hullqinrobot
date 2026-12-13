using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 铁路路线规划：按车票寻路，而不是看到哪条路分高就修哪条。
///
/// 用户报的真实问题（截图）：
///   两张车票是「洛杉矶→纽约」和「芝加哥→圣菲」，
///   AI 却去修「洛杉矶→拉斯维加斯」和「艾尔帕索→圣菲」这种毫不搭嘎的路。
///
/// 根因：PickBestRoute 只按 Points*10 + Length 排序，完全不看车票。
/// </summary>
public class RoutePlannerTests
{
    private static Route R(int id, string a, string b, int len, TrainColor color = TrainColor.Unknown) =>
        new()
        {
            Id = id,
            CityA = a,
            CityB = b,
            Length = len,
            Color = color,
            RawLabel = $"{a}—{b}，{len}节{color.ToChinese()}"
        };

    private static Ticket T(int id, string a, string b, int pts = 20) =>
        new() { Id = id, CityA = a, CityB = b, Points = pts, RawText = $"{a} ↔ {b} {pts} 分" };

    /// <summary>复现用户截图里的棋盘：洛杉矶—菲尼克斯—圣菲—…—芝加哥—…—纽约。</summary>
    private static GameSnapshot MainLine()
    {
        var s = new GameSnapshot { Phase = GamePhase.Playing, IsMyTurn = true };

        s.Routes.Add(R(1, "洛杉矶", "菲尼克斯", 3));
        s.Routes.Add(R(2, "菲尼克斯", "圣菲", 3));
        s.Routes.Add(R(3, "圣菲", "俄克拉荷马城", 3));
        s.Routes.Add(R(4, "俄克拉荷马城", "堪萨斯城", 2));
        s.Routes.Add(R(5, "堪萨斯城", "圣路易斯", 2));
        s.Routes.Add(R(6, "圣路易斯", "芝加哥", 2));
        s.Routes.Add(R(7, "芝加哥", "匹兹堡", 3));
        s.Routes.Add(R(8, "匹兹堡", "纽约", 3));

        // 用户抱怨的两条「毫不搭嘎」的路
        s.Routes.Add(R(20, "洛杉矶", "拉斯维加斯", 2));
        s.Routes.Add(R(21, "艾尔帕索", "圣菲", 2));

        s.MyTickets.Add(T(100, "洛杉矶", "纽约", 20));
        s.MyTickets.Add(T(101, "芝加哥", "圣菲", 15));

        return s;
    }

    [Fact]
    public void PlanFollowsTheTicketPath()
    {
        var snap = MainLine();
        var plan = RoutePlanner.BuildPlan(snap);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        // 两张票合起来就是那条主干线
        Assert.Contains(1, ids);   // 洛杉矶—菲尼克斯
        Assert.Contains(2, ids);   // 菲尼克斯—圣菲
        Assert.Contains(6, ids);   // 圣路易斯—芝加哥
        Assert.Contains(8, ids);   // 匹兹堡—纽约
    }

    [Fact]
    public void PlanExcludesIrrelevantRoutes()
    {
        var snap = MainLine();
        var plan = RoutePlanner.BuildPlan(snap);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        // 用户明确抱怨的两条不该出现在计划里
        Assert.DoesNotContain(20, ids);   // 洛杉矶—拉斯维加斯
        Assert.DoesNotContain(21, ids);   // 艾尔帕索—圣菲
    }

    [Fact]
    public void SharedSegmentAppearsOnce()
    {
        // 两张票都要经过「圣路易斯—芝加哥」这种共用段时，计划里只该出现一次
        var snap = MainLine();
        var plan = RoutePlanner.BuildPlan(snap);

        var dup = plan.GroupBy(p => p.Route.Id).Where(g => g.Count() > 1).ToList();
        Assert.Empty(dup);
    }

    [Fact]
    public void ShortestPathPrefersFewerCars()
    {
        var snap = new GameSnapshot();
        snap.Routes.Add(R(1, "A", "B", 5));   // 直连 5 节
        snap.Routes.Add(R(2, "A", "C", 1));
        snap.Routes.Add(R(3, "C", "D", 1));
        snap.Routes.Add(R(4, "D", "B", 1));   // 绕路共 3 节，更省

        var path = RoutePlanner.ShortestPath(snap, new HashSet<int>(), "A", "B");

        Assert.NotNull(path);
        Assert.Equal(3, path!.Count);
        Assert.Equal(3, path.Sum(r => r.Length));
    }

    [Fact]
    public void ShortestPathRoutesAroundOccupied()
    {
        var snap = new GameSnapshot();
        snap.Routes.Add(R(1, "A", "B", 2));   // 最短路，但已被占
        snap.Routes.Add(R(2, "A", "C", 3));
        snap.Routes.Add(R(3, "C", "B", 3));

        var path = RoutePlanner.ShortestPath(snap, new HashSet<int> { 1 }, "A", "B");

        Assert.NotNull(path);
        Assert.DoesNotContain(1, path!.Select(r => r.Id));
        Assert.Equal(6, path.Sum(r => r.Length));
    }

    [Fact]
    public void CompletedTicketIsNotReplanned()
    {
        var snap = new GameSnapshot();
        snap.Routes.Add(R(1, "A", "B", 2));
        snap.MyTickets.Add(T(1, "A", "B"));
        // A—B 已经修好了
        snap.OccupiedRouteIds.Add(1);

        var plan = RoutePlanner.BuildPlan(snap);

        Assert.Empty(plan);
    }

    [Fact]
    public void PicksAffordableRouteFirst()
    {
        var snap = MainLine();
        // 只有 2 张蓝 → 只付得起 2 节的路
        snap.Hand.Add(new HandCard { Color = TrainColor.Blue, Count = 2 });

        var plan = RoutePlanner.BuildPlan(snap);
        var pick = RoutePlanner.PickNextRoute(snap, plan);

        Assert.NotNull(pick);
        Assert.True(pick!.Length <= 2, $"该挑付得起的短路段，实际挑了 {pick.Length} 节");
    }

    [Fact]
    public void GrayRouteCostsSlightlyMore()
    {
        var snap = new GameSnapshot();
        snap.Routes.Add(R(1, "A", "B", 3, TrainColor.Blue));
        snap.Routes.Add(R(2, "A", "C", 3));
        snap.Routes.Add(R(3, "C", "B", 3));

        // 给足蓝卡：否则「颜色可行性」逻辑会认为蓝线买不起，
        // 改去规划两条灰线（那是正确行为，但不是本测试要验证的）。
        snap.Hand.Add(new HandCard { Color = TrainColor.Blue, Count = 10 });

        var path = RoutePlanner.ShortestPath(snap, new HashSet<int>(), "A", "B");

        // 直连 3 节彩路 优于 绕 6 节
        Assert.NotNull(path);
        Assert.Single(path!);
        Assert.Equal(1, path[0].Id);
    }
}
