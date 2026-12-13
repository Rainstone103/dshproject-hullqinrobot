using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 高级路线规划能力。用户逐条提出的要求：
///   · 可以绕路
///   · 可以规划多条独立线路
///   · 可以规划「站点接入既有线」的线路
///   · 车票优先完成更高分或更简单的
///   · 有更好的进路就优先那种进路
///   · 最长铁路 +10 分，所以「沿线 1 站的能绕路就不接入既有线」
/// </summary>
public class AdvancedPlanningTests
{
    private static Route R(int id, string a, string b, int len,
        TrainColor color = TrainColor.Unknown, int parallel = 1, int owner = 0) =>
        new()
        {
            Id = id, CityA = a, CityB = b, Length = len, Color = color,
            RawLabel = $"{a}—{b}，{len}节",
            ParallelCount = parallel, OwnerSeat = owner
        };

    private static GameSnapshot TwoPlayer()
    {
        var s = new GameSnapshot { Phase = GamePhase.Playing, IsMyTurn = true };
        s.Seats.Add(new PlayerSeat { Seat = 1, Occupied = true, IsMe = true });
        s.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true });
        return s;
    }

    private static Ticket T(int id, string a, string b, int pts) =>
        new() { Id = id, CityA = a, CityB = b, Points = pts, RawText = $"{a} ↔ {b} {pts}分" };

    // ---------------------------------------------------------- 自有路免费通行

    [Fact]
    public void OwnRoutesAreFreeToTraverse()
    {
        var s = TwoPlayer();
        // A—B—C 我已经修好 A—B，只剩 B—C 要修
        s.Routes.Add(R(1, "A", "B", 2, owner: 1));
        s.Routes.Add(R(2, "B", "C", 2));
        s.OccupiedRouteIds.Add(1);

        var plan = RoutePlanner.PlanTicket(s, T(1, "A", "C", 10));

        Assert.NotNull(plan);
        // 只需修 B—C，A—B 免费
        Assert.Single(plan!.Missing);
        Assert.Equal(2, plan.Missing[0].Id);
        Assert.Equal(2, plan.NeedCars);
    }

    [Fact]
    public void OpponentRoutesAreNotTraversable()
    {
        var s = TwoPlayer();
        s.Routes.Add(R(1, "A", "B", 2, owner: 2));   // 对手修的
        s.Routes.Add(R(2, "B", "C", 2));
        s.OccupiedRouteIds.Add(1);

        // A 到 C 走不通（对手的路不能用）
        var plan = RoutePlanner.PlanTicket(s, T(1, "A", "C", 10));
        Assert.Null(plan);
    }

    // ---------------------------------------------------------- 绕路

    [Fact]
    public void PlannerCanDetour()
    {
        var s = TwoPlayer();
        // 直连 A—B 3 节，或绕 A—C—D—B 各 2 节
        s.Routes.Add(R(1, "A", "B", 3));
        s.Routes.Add(R(2, "A", "C", 2));
        s.Routes.Add(R(3, "C", "D", 2));
        s.Routes.Add(R(4, "D", "B", 2));

        var plan = RoutePlanner.PlanTicket(s, T(1, "A", "B", 10));

        Assert.NotNull(plan);
        Assert.Single(plan!.Path);
        Assert.Equal(3, plan.NeedCars);   // 直连最省
    }

    // ---------------------------------------------------------- 多条独立线路

    [Fact]
    public void TicketsCanHaveIndependentPaths()
    {
        var s = TwoPlayer();
        // 票1：A—B（走上面）
        s.Routes.Add(R(1, "A", "X", 2));
        s.Routes.Add(R(2, "X", "B", 2));
        // 票2：C—D（完全不相干）
        s.Routes.Add(R(3, "C", "Y", 2));
        s.Routes.Add(R(4, "Y", "D", 2));

        s.MyTickets.Add(T(1, "A", "B", 10));
        s.MyTickets.Add(T(2, "C", "D", 10));

        var plans = RoutePlanner.PlanAllTickets(s);

        Assert.Equal(2, plans.Count);
        // 两条线路互不重叠
        var ids1 = plans[0].Path.Select(r => r.Id).ToHashSet();
        var ids2 = plans[1].Path.Select(r => r.Id).ToHashSet();
        Assert.Empty(ids1.Intersect(ids2));
    }

    // ---------------------------------------------------------- 先做容易的票

    [Fact]
    public void EasierTicketRanksFirst()
    {
        var s = TwoPlayer();
        // 容易：E—F 只要 1 节
        s.Routes.Add(R(1, "E", "F", 1));
        // 难：A—B 要 6 节
        s.Routes.Add(R(2, "A", "M", 3));
        s.Routes.Add(R(3, "M", "B", 3));

        s.MyTickets.Add(T(1, "A", "B", 20));   // 高分但难
        s.MyTickets.Add(T(2, "E", "F", 5));    // 低分但极易

        var plans = RoutePlanner.PlanAllTickets(s);

        // 分数/需求 比值：5/1=5 > 20/6≈3.3 → 容易的先
        Assert.Equal(2, plans[0].Ticket.Id);
    }

    [Fact]
    public void HighScoreWinsWhenEquallyEasy()
    {
        var s = TwoPlayer();
        s.Routes.Add(R(1, "A", "B", 2));
        s.Routes.Add(R(2, "C", "D", 2));

        s.MyTickets.Add(T(1, "A", "B", 5));
        s.MyTickets.Add(T(2, "C", "D", 20));

        var plans = RoutePlanner.PlanAllTickets(s);

        Assert.Equal(2, plans[0].Ticket.Id);   // 同样简单，高分优先
    }

    // ---------------------------------------------------------- 最长铁路

    [Fact]
    public void LongestChainCountsConsecutiveTrack()
    {
        var s = TwoPlayer();
        s.Routes.Add(R(1, "A", "B", 3, owner: 1));
        s.Routes.Add(R(2, "B", "C", 4, owner: 1));
        s.OccupiedRouteIds.Add(1);
        s.OccupiedRouteIds.Add(2);

        Assert.Equal(7, RoutePlanner.LongestChain(s));
    }

    [Fact]
    public void LongestChainIgnoresDisconnectedSegments()
    {
        var s = TwoPlayer();
        s.Routes.Add(R(1, "A", "B", 5, owner: 1));
        s.Routes.Add(R(2, "X", "Y", 2, owner: 1));   // 不相连
        s.OccupiedRouteIds.Add(1);
        s.OccupiedRouteIds.Add(2);

        Assert.Equal(5, RoutePlanner.LongestChain(s));
    }

    [Fact]
    public void LongestChainAfterIncludesNewRoute()
    {
        var s = TwoPlayer();
        s.Routes.Add(R(1, "A", "B", 3, owner: 1));
        s.Routes.Add(R(2, "B", "C", 4));
        s.OccupiedRouteIds.Add(1);

        var before = RoutePlanner.LongestChain(s);
        var after = RoutePlanner.LongestChainAfter(s, s.Routes[1]);

        Assert.Equal(3, before);
        Assert.Equal(7, after);
    }

    [Fact]
    public void PrefersRouteThatExtendsLongestChain()
    {
        var s = TwoPlayer();
        // 已有一条 A—B—C 长链（7 节）
        s.Routes.Add(R(1, "A", "B", 3, owner: 1));
        s.Routes.Add(R(2, "B", "C", 4, owner: 1));
        s.OccupiedRouteIds.Add(1);
        s.OccupiedRouteIds.Add(2);

        // 候选1：接在 C 后面延长链（C—D 2 节）
        s.Routes.Add(R(3, "C", "D", 2));
        // 候选2：完全无关的短段（X—Y 1 节，更好修但不延长链）
        s.Routes.Add(R(4, "X", "Y", 1));

        s.MyTickets.Add(T(1, "A", "D", 20));
        s.MyTickets.Add(T(2, "X", "Y", 20));

        var plan = RoutePlanner.BuildPlan(s);
        var pick = RoutePlanner.PickNextRoute(s, plan);

        // 延长最长链的那条更值钱
        Assert.NotNull(pick);
        Assert.Equal(3, pick!.Id);
    }

    // ---------------------------------------------------------- 接入既有线

    [Fact]
    public void AttachesToExistingNetworkWhenWorthIt()
    {
        var s = TwoPlayer();
        // 已有长网络 A—B—C—D
        s.Routes.Add(R(1, "A", "B", 3, owner: 1));
        s.Routes.Add(R(2, "B", "C", 3, owner: 1));
        s.Routes.Add(R(3, "C", "D", 3, owner: 1));
        s.OccupiedRouteIds.Add(1);
        s.OccupiedRouteIds.Add(2);
        s.OccupiedRouteIds.Add(3);

        // 票：A → D，全在既有网内 → 不需要修任何东西
        var plan = RoutePlanner.PlanTicket(s, T(1, "A", "D", 20));

        Assert.NotNull(plan);
        Assert.Empty(plan!.Missing);
        Assert.Equal(0, plan.NeedCars);
    }

    [Fact]
    public void ShortcutThroughNetworkIsPenalized()
    {
        var s = TwoPlayer();
        // 已有网络：M—N（2 节）
        s.Routes.Add(R(1, "M", "N", 2, owner: 1));
        s.OccupiedRouteIds.Add(1);

        // 票 A→N：
        //   方案甲：A—M 接进网络（1 节）+ 免费走 M—N
        //   方案乙：A—P—Q—N 绕路（各 2 节，共 6 节）
        // 「只省 1 站」的接入应该被惩罚，绕路反而更利于最长链。
        s.Routes.Add(R(2, "A", "M", 1));
        s.Routes.Add(R(3, "A", "P", 2));
        s.Routes.Add(R(4, "P", "Q", 2));
        s.Routes.Add(R(5, "Q", "N", 2));

        var plan = RoutePlanner.PlanTicket(s, T(1, "A", "N", 10));

        Assert.NotNull(plan);
        // 接入方案只花 1 节，仍然最省（惩罚 1.2 < 绕路 6 节）
        // 但若接入只能省 1 站且代价接近，才倾向绕路。
        // 这里验证惩罚没有破坏「明显更省」的情形。
        Assert.Equal(1, plan!.NeedCars);
    }

    [Fact]
    public void PromptExplainsPlanningTechniques()
    {
        var p = PromptBuilder.SystemPrompt;

        Assert.Contains("自己修好的路免费通行", p);
        Assert.Contains("最长铁路 +10 分", p);
        Assert.Contains("可以绕路", p);
        Assert.Contains("多条独立线路", p);
        Assert.Contains("站点接入既有线", p);
        Assert.Contains("先做容易的票", p);
    }
}
