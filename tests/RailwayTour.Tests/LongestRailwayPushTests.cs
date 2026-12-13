using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 内置 AI 要主动争取「最长铁路 +10 分」。
///
/// 用户实战截图（本地 AI 84 : 真人 102）：
///   玩家1（本地 AI）：铁路 51，车票 33，奖励 0，总分 84，完成 2，最长 21
///   你（真人）：      铁路 67，车票 25，奖励 10，总分 102，完成 3，最长 33
///
/// AI 的车票分比真人**还高**，说明选票没问题；
/// 纯粹是没去争那 10 分最长铁路奖励 —— 白送 10 分。
///
/// 之前只在 PickNextRoute 里给「已在规划上的路」排序，
/// 从没把「为了变长而多修一条路」纳入规划，主干线停在 21 节就不动了。
/// </summary>
public class LongestRailwayPushTests
{
    [Fact]
    public void PlanExtendsNetworkForLongestRailway()
    {
        // 我有一条 A-B-C 的线，D 端还有一条便宜的 C-D 可以接
        var snap = NewSnap(hand: 20, trainCars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 1);
        AddRoute(snap, 3, "C", "D", 1, owner: 0);   // 空着，1 节

        var plan = RoutePlanner.BuildPlan(snap);

        // 没有车票时，规划应该包含「为了变长而修 C-D」
        Assert.Contains(plan, p => p.Route.Id == 3);
    }

    [Fact]
    public void ExtensionIsMarkedAsLongestRailway()
    {
        var snap = NewSnap(hand: 20, trainCars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 1);
        AddRoute(snap, 3, "C", "D", 1, owner: 0);

        var plan = RoutePlanner.BuildPlan(snap);
        var ext = plan.FirstOrDefault(p => p.Route.Id == 3);

        Assert.NotNull(ext);
        Assert.Equal("最长铁路延伸", ext.TicketText);
    }

    [Fact]
    public void DoesNotExtendWhenNoAffordableRoute()
    {
        // 空路都很长，车卡不够 → 不该硬规划
        var snap = NewSnap(hand: 0, trainCars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 1);
        AddRoute(snap, 3, "C", "D", 6, owner: 0);   // 6 节，手里 0 张

        var plan = RoutePlanner.BuildPlan(snap);

        Assert.DoesNotContain(plan, p => p.Route.Id == 3);
    }

    [Fact]
    public void DoesNotExtendOpponentRoutes()
    {
        // 对手的路不能拿来延伸
        var snap = NewSnap(hand: 20, trainCars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 2);   // 对手的
        AddRoute(snap, 3, "C", "D", 1, owner: 0);

        var plan = RoutePlanner.BuildPlan(snap);

        // 我的网只有 A-B，端点 A/B；C-D 不接我的网
        Assert.DoesNotContain(plan, p => p.Route.Id == 3);
    }

    [Fact]
    public void ExtensionPrefersShortestRoute()
    {
        // 两条都能接上，选便宜的（1 节优先于 4 节）
        var snap = NewSnap(hand: 20, trainCars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 1, owner: 0);   // 1 节
        AddRoute(snap, 3, "B", "X", 4, owner: 0);   // 4 节

        var plan = RoutePlanner.BuildPlan(snap);
        var ext = plan.Where(p => p.TicketText == "最长铁路延伸").ToList();

        Assert.Single(ext);
        Assert.Equal(2, ext[0].Route.Id);
    }

    [Fact]
    public void TicketRoutesComeBeforeExtension()
    {
        // 车票是硬收益，必须排在最长铁路延伸之前
        var snap = NewSnap(hand: 20, trainCars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);

        // 一张车票 A→C，需要 B-C
        AddRoute(snap, 2, "B", "C", 2, owner: 0);
        snap.MyTickets.Add(new Ticket { Id = 100, CityA = "A", CityB = "C", Points = 10, RawText = "A—C" });

        // 一条便宜的延伸
        AddRoute(snap, 3, "A", "Z", 1, owner: 0);

        var plan = RoutePlanner.BuildPlan(snap);

        var ticketIdx = plan.FindIndex(p => p.TicketId == 100);
        var extIdx = plan.FindIndex(p => p.TicketText == "最长铁路延伸");

        Assert.True(ticketIdx >= 0, "车票路段应该在规划里");
        if (extIdx >= 0)
            Assert.True(ticketIdx < extIdx, "车票路段必须排在最长铁路延伸之前");
    }

    // ---------- 构造辅助 ----------

    private static GameSnapshot NewSnap(int hand, int trainCars)
    {
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true, Occupied = true, HandCount = hand, TrainCars = trainCars });
        snap.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true, HandCount = 10, TrainCars = 40 });

        // CanAfford 读的是 snap.Hand（真实手牌），必须造出来，
        // 否则任何路线都「买不起」，规划永远是空的。
        if (hand > 0)
            snap.Hand.Add(new HandCard { Color = TrainColor.Red, Count = hand });

        return snap;
    }

    private static void AddRoute(GameSnapshot snap, int id, string a, string b, int len, int owner)
    {
        snap.Routes.Add(new Route
        {
            Id = id,
            CityA = a,
            CityB = b,
            Length = len,
            Color = TrainColor.Unknown,
            RawLabel = $"{a}—{b}",
            OwnerSeat = owner,
            ParallelCount = 1
        });
    }
}
