using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 铁路的车卡规划：知道抽明卡、赌暗卡。
///
/// 用户需求（原话）：「玩铁路时候ai要懂得规划与分配车卡，知道抽明卡，赌暗卡」
///
/// 以前的逻辑只看「手牌总数 &lt; 6 就补牌」，完全不看车票需求，
/// 也不会区分「明牌能立刻推进计划」和「明牌没用只能赌暗牌」。
/// </summary>
public class RailwayCardPlanningTests
{
    private static GameSnapshot Snap(
        (TrainColor, int)[] hand,
        TrainColor[] market,
        (int id, int len, TrainColor color)[] routes,
        params string[] actions)
    {
        var s = new GameSnapshot
        {
            IsMyTurn = true,
            Phase = GamePhase.Playing,
            AvailableActions = actions.ToList()
        };

        foreach (var (c, n) in hand)
            s.Hand.Add(new HandCard { Color = c, Count = n });

        s.Market.AddRange(market);

        foreach (var (id, len, color) in routes)
        {
            s.Routes.Add(new Route
            {
                Id = id,
                CityA = "A" + id,
                CityB = "B" + id,
                Length = len,
                Color = color,
                RawLabel = $"A{id}—B{id}，{len}节{color.ToChinese()}"
            });
        }

        return s;
    }

    [Fact]
    public void TakesFaceUpWhenItCompletesARoute()
    {
        // 手上有 2 张蓝，明牌有蓝，有一条 3 节蓝路 → 拿蓝就能修，应该抽明卡
        var s = Snap(
            hand: new[] { (TrainColor.Blue, 2) },
            market: new[] { TrainColor.Blue, TrainColor.Red },
            routes: new[] { (1, 3, TrainColor.Blue) },
            actions: new[] { "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.NotNull(a);
        Assert.Equal(ActionKind.TakeFaceUp, a!.Kind);
        Assert.Equal(TrainColor.Blue, a.Color);
    }

    [Fact]
    public void TakesLocomotiveFromMarket()
    {
        // 火车头万能，明牌有就拿
        var s = Snap(
            hand: new[] { (TrainColor.Red, 5) },
            market: new[] { TrainColor.Locomotive, TrainColor.Blue },
            routes: Array.Empty<(int, int, TrainColor)>(),
            actions: new[] { "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.Equal(TrainColor.Locomotive, a!.Color);
    }

    [Fact]
    public void GamblesBlindWhenMarketDoesNotHelp()
    {
        // 明牌只有紫/白，但需要的是蓝（有 4 节蓝路）→ 明牌帮不上，应该赌暗卡
        var s = Snap(
            hand: new[] { (TrainColor.Blue, 1), (TrainColor.Red, 5) },
            market: new[] { TrainColor.Purple, TrainColor.White },
            routes: new[] { (1, 4, TrainColor.Blue) },
            actions: new[] { "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.NotNull(a);
        Assert.Equal(ActionKind.TakeBlind, a!.Kind);
    }

    [Fact]
    public void ClaimsRouteBeforeDrawingCards()
    {
        // 能修路就修，别抽牌
        var s = Snap(
            hand: new[] { (TrainColor.Blue, 5) },
            market: new[] { TrainColor.Blue },
            routes: new[] { (7, 3, TrainColor.Blue) },
            actions: new[] { "ClaimRoute", "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.Equal(ActionKind.ClaimRoute, a!.Kind);
        Assert.Equal(7, a.RouteId);
    }

    [Fact]
    public void PrefersColorThatUnlocksLongerRoute()
    {
        // 蓝 3 张，明牌有蓝和橙。蓝能凑 4 节路（差 1），橙没用 → 拿蓝
        var s = Snap(
            hand: new[] { (TrainColor.Blue, 3), (TrainColor.Orange, 1) },
            market: new[] { TrainColor.Blue, TrainColor.Orange },
            routes: new[] { (1, 4, TrainColor.Blue) },
            actions: new[] { "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.Equal(TrainColor.Blue, a!.Color);
    }

    [Fact]
    public void DoesNotCountOccupiedRoutes()
    {
        // 唯一的蓝路已被占 → 蓝不再是目标，不该为了它抽蓝
        var s = Snap(
            hand: new[] { (TrainColor.Blue, 1), (TrainColor.Red, 5) },
            market: new[] { TrainColor.Purple, TrainColor.White },
            routes: new[] { (1, 4, TrainColor.Blue) },
            actions: new[] { "TakeFaceUp", "TakeBlind" });
        s.OccupiedRouteIds.Add(1);

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.Equal(ActionKind.TakeBlind, a!.Kind);
    }

    [Fact]
    public void SkipsGrayRoutesWhenPlanningColors()
    {
        // 灰路不需要特定颜色，不该被当成「某个颜色有目标」。
        // 只剩灰路时没有明确的颜色目标，于是退化为「补短板」（抽明卡也合理），
        // 关键是别为了灰路去追某个具体颜色。
        var s = Snap(
            hand: new[] { (TrainColor.Red, 1) },
            market: new[] { TrainColor.Purple, TrainColor.White },
            routes: new[] { (1, 4, TrainColor.Unknown) },   // 灰路
            actions: new[] { "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        Assert.NotNull(a);
        // 不能因为灰路就去拿一个「4 节路指定色」——灰路没有指定色
        Assert.NotEqual(ActionKind.ClaimRoute, a!.Kind);
        Assert.True(a.Kind is ActionKind.TakeFaceUp or ActionKind.TakeBlind);
    }

    [Fact]
    public void GrayRouteDoesNotMakeAnyColorAPriority()
    {
        // 对照：如果存在一条 4 节蓝路，蓝就会被当成目标；
        // 只有灰路时则不会。这里验证灰路不参与颜色打分。
        var s = Snap(
            hand: new[] { (TrainColor.Blue, 3) },
            market: new[] { TrainColor.Blue },
            routes: new[] { (1, 4, TrainColor.Unknown) },
            actions: new[] { "TakeFaceUp", "TakeBlind" });

        var a = LocalBrain.Decide(s, ticketPhase: false);

        // 灰路不需要蓝，所以「拿蓝」的理由只能是补短板，不是「凑够 4 节」
        Assert.NotNull(a);
        Assert.DoesNotContain("就能修路", a!.Reasoning ?? string.Empty);
    }
}
