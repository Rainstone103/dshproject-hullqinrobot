using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 双线双色要选买得起的那条。
///
/// 用户反馈：「双线双色要合理选择对应颜色的线」
///
/// 规则背景：美版地图有些城市对之间有两条平行路（双线），
/// 两条**颜色不同**。2～3 人局只能修其中一条。
/// 所以「选哪条」是一次性决策：选错颜色 = 这条路暂时废了，
/// 手上红卡一堆却选了蓝线，要再攒好几轮蓝卡。
///
/// 之前的实现完全不看颜色：
///   w = route.Length + (IsGray ? 0.5 : 0)
/// 于是会规划一条恰好排在前面但根本凑不出颜色的线，然后一直卡着。
/// </summary>
public class DualColorChoiceTests
{
    [Fact]
    public void PrefersAffordableColorOverUnbuildable()
    {
        // 手上有 3 张红卡。红线 3 节买得起，蓝线 3 节买不起。
        var snap = NewSnap(red: 3, blue: 0);
        AddDouble(snap, redId: 1, blueId: 2, len: 3);

        var red = snap.Routes.First(r => r.Id == 1);
        var best = RoutePlanner.PickBetterParallel(snap, red);

        Assert.NotNull(best);
        Assert.Equal(1, best.Id);   // 应该选红线
    }

    [Fact]
    public void PicksCheaperColorWhenBothUnbuildable()
    {
        // 手上 1 张红、3 张蓝。两条都是 3 节：
        // 红线缺 2 张，蓝线缺 0 张 → 选蓝线
        var snap = NewSnap(red: 1, blue: 3);
        AddDouble(snap, redId: 1, blueId: 2, len: 3);

        var red = snap.Routes.First(r => r.Id == 1);
        var best = RoutePlanner.PickBetterParallel(snap, red);

        Assert.NotNull(best);
        Assert.Equal(2, best.Id);   // 蓝线
    }

    [Fact]
    public void ColorCostIsZeroWhenAffordable()
    {
        var snap = NewSnap(red: 4, blue: 0);
        AddDouble(snap, redId: 1, blueId: 2, len: 3);

        var red = snap.Routes.First(r => r.Id == 1);
        Assert.Equal(0, RoutePlanner.ColorCost(snap, red));
    }

    [Fact]
    public void ColorCostCountsMissingCards()
    {
        var snap = NewSnap(red: 1, blue: 0);
        AddDouble(snap, redId: 1, blueId: 2, len: 5);

        var red = snap.Routes.First(r => r.Id == 1);
        Assert.Equal(4, RoutePlanner.ColorCost(snap, red));   // 5 - 1
    }

    [Fact]
    public void LocomotiveCountsAsAnyColor()
    {
        // 1 张红 + 2 张火车头 = 3 张，红线 3 节买得起
        var snap = NewSnap(red: 1, blue: 0, loco: 2);
        AddDouble(snap, redId: 1, blueId: 2, len: 3);

        var red = snap.Routes.First(r => r.Id == 1);
        Assert.Equal(0, RoutePlanner.ColorCost(snap, red));
    }

    [Fact]
    public void GrayRouteUsesMostAbundantColor()
    {
        // 灰线任意同色即可：手上有 5 张蓝，灰线 4 节 → 买得起
        var snap = NewSnap(red: 0, blue: 5);
        snap.Routes.Add(new Route
        {
            Id = 10, CityA = "A", CityB = "B", Length = 4,
            Color = TrainColor.Unknown, RawLabel = "A—B", ParallelCount = 1
        });

        var gray = snap.Routes.First(r => r.Id == 10);
        Assert.Equal(0, RoutePlanner.ColorCost(snap, gray));
    }

    [Fact]
    public void OccupiedParallelIsExcluded()
    {
        // 红线已被占，只能选蓝线（即使买不起）
        var snap = NewSnap(red: 5, blue: 0);
        AddDouble(snap, redId: 1, blueId: 2, len: 3);
        snap.Routes.First(r => r.Id == 1).OwnerSeat = 2;   // 对手修了红线

        var blue = snap.Routes.First(r => r.Id == 2);
        var best = RoutePlanner.PickBetterParallel(snap, blue);

        Assert.NotNull(best);
        Assert.Equal(2, best.Id);   // 只能选蓝线
    }

    [Fact]
    public void SingleRouteIsReturnedAsIs()
    {
        var snap = NewSnap(red: 5, blue: 0);
        snap.Routes.Add(new Route
        {
            Id = 10, CityA = "A", CityB = "B", Length = 2,
            Color = TrainColor.Red, RawLabel = "A—B", ParallelCount = 1
        });

        var r = snap.Routes.First(x => x.Id == 10);
        Assert.Same(r, RoutePlanner.PickBetterParallel(snap, r));
    }

    [Fact]
    public void PlanningAvoidsUnbuildableColor()
    {
        // 端到端：一张票 A→B，双线一红一蓝，手上只有红卡。
        // 规划应该选红线，而不是蓝线。
        var snap = NewSnap(red: 4, blue: 0);
        snap.MyTickets.Add(new Ticket { Id = 100, CityA = "A", CityB = "B", Points = 5, RawText = "A—B" });

        snap.Routes.Add(new Route
        {
            Id = 1, CityA = "A", CityB = "B", Length = 3,
            Color = TrainColor.Red, RawLabel = "A—B", ParallelCount = 2, ParallelIndex = 0
        });
        snap.Routes.Add(new Route
        {
            Id = 2, CityA = "A", CityB = "B", Length = 3,
            Color = TrainColor.Blue, RawLabel = "A—B", ParallelCount = 2, ParallelIndex = 1
        });

        var plan = RoutePlanner.BuildPlan(snap);

        Assert.NotEmpty(plan);
        Assert.Equal(1, plan[0].Route.Id);   // 红线
    }

    [Fact]
    public void PlanningPicksBlueWhenHoldingBlue()
    {
        // 反过来：手上只有蓝卡 → 选蓝线
        var snap = NewSnap(red: 0, blue: 4);
        snap.MyTickets.Add(new Ticket { Id = 100, CityA = "A", CityB = "B", Points = 5, RawText = "A—B" });

        snap.Routes.Add(new Route
        {
            Id = 1, CityA = "A", CityB = "B", Length = 3,
            Color = TrainColor.Red, RawLabel = "A—B", ParallelCount = 2, ParallelIndex = 0
        });
        snap.Routes.Add(new Route
        {
            Id = 2, CityA = "A", CityB = "B", Length = 3,
            Color = TrainColor.Blue, RawLabel = "A—B", ParallelCount = 2, ParallelIndex = 1
        });

        var plan = RoutePlanner.BuildPlan(snap);

        Assert.NotEmpty(plan);
        Assert.Equal(2, plan[0].Route.Id);   // 蓝线
    }

    // ---------- 辅助 ----------

    private static GameSnapshot NewSnap(int red, int blue, int loco = 0)
    {
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true, Occupied = true, TrainCars = 40 });
        snap.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true, TrainCars = 40 });

        if (red > 0) snap.Hand.Add(new HandCard { Color = TrainColor.Red, Count = red });
        if (blue > 0) snap.Hand.Add(new HandCard { Color = TrainColor.Blue, Count = blue });
        if (loco > 0) snap.Hand.Add(new HandCard { Color = TrainColor.Locomotive, Count = loco });

        return snap;
    }

    private static void AddDouble(GameSnapshot snap, int redId, int blueId, int len)
    {
        snap.Routes.Add(new Route
        {
            Id = redId, CityA = "A", CityB = "B", Length = len,
            Color = TrainColor.Red, RawLabel = "A—B",
            ParallelCount = 2, ParallelIndex = 0
        });
        snap.Routes.Add(new Route
        {
            Id = blueId, CityA = "A", CityB = "B", Length = len,
            Color = TrainColor.Blue, RawLabel = "A—B",
            ParallelCount = 2, ParallelIndex = 1
        });
    }
}
