using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 本地算法 AI：不联网、不花钱、不需要 Key。
/// 关键是「每一步都合法」，这样没配 API 也能开局斗蛐蛐。
/// </summary>
public class LocalBrainTests
{
    private static GameSnapshot Snap(
        bool myTurn = true,
        IEnumerable<string>? actions = null,
        IEnumerable<HandCard>? hand = null,
        IEnumerable<TrainColor>? market = null,
        IEnumerable<Route>? routes = null,
        IEnumerable<int>? occupied = null,
        IEnumerable<Ticket>? tickets = null)
    {
        var s = new GameSnapshot
        {
            IsMyTurn = myTurn,
            AvailableActions = actions?.ToList() ?? new List<string>(),
            Hand = hand?.ToList() ?? new List<HandCard>(),
            Market = market?.ToList() ?? new List<TrainColor>(),
            Routes = routes?.ToList() ?? new List<Route>(),
            OccupiedRouteIds = occupied?.ToList() ?? new List<int>(),
            MyTickets = tickets?.ToList() ?? new List<Ticket>()
        };
        return s;
    }

    private static HandCard H(TrainColor c, int n) => new() { Color = c, Count = n };

    private static Route R(int id, int len, TrainColor color) => new()
    {
        Id = id,
        CityA = "A",
        CityB = "B",
        Length = len,
        Color = color,
        RawLabel = $"A-B，{len}节"
    };

    private static Ticket T(int id, int points) => new()
    {
        Id = id,
        CityA = "A",
        CityB = "B",
        Points = points,
        RawText = $"A ↔ B {points} 分"
    };

    [Fact]
    public void IsLocalRecognisesFixedId()
    {
        Assert.True(LocalBrain.IsLocal(new ApiEndpoint { Id = LocalBrain.FixedId }));
        Assert.True(LocalBrain.IsLocal(new ApiEndpoint { BaseUrl = "" }));
        Assert.False(LocalBrain.IsLocal(new ApiEndpoint
        {
            Id = "m1",
            BaseUrl = "https://api.deepseek.com/v1"
        }));
        Assert.False(LocalBrain.IsLocal(null));
    }

    [Fact]
    public void CreateEndpointHasNoNetworkConfig()
    {
        var ep = LocalBrain.CreateEndpoint();

        Assert.Equal(LocalBrain.FixedId, ep.Id);
        Assert.Equal(string.Empty, ep.BaseUrl);     // 空 = 不联网
        Assert.Equal(string.Empty, ep.ApiKey);      // 不需要 Key
        Assert.False(ep.HasPricing);                // 不花钱
    }

    [Fact]
    public void ReturnsNullWhenNotMyTurn()
    {
        var snap = Snap(myTurn: false, actions: new[] { "TakeBlind" });
        Assert.Null(LocalBrain.Decide(snap, ticketPhase: false));
    }

    [Fact]
    public void ClaimsRouteWhenAffordable()
    {
        var snap = Snap(
            actions: new[] { "ClaimRoute", "TakeBlind" },
            hand: new[] { H(TrainColor.Blue, 3) },
            routes: new[] { R(5, 3, TrainColor.Blue) });

        var a = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.NotNull(a);
        Assert.Equal(ActionKind.ClaimRoute, a!.Kind);
        Assert.Equal(5, a.RouteId);
    }

    [Fact]
    public void SkipsOccupiedRoutes()
    {
        var snap = Snap(
            actions: new[] { "ClaimRoute" },
            hand: new[] { H(TrainColor.Blue, 3) },
            routes: new[] { R(5, 3, TrainColor.Blue) },
            occupied: new[] { 5 });

        var a = LocalBrain.Decide(snap, ticketPhase: false);

        // 唯一的路被占了 → 不该再选它
        Assert.NotEqual(ActionKind.ClaimRoute, a?.Kind);
    }

    [Fact]
    public void SkipsRecentlyFailedRoutes()
    {
        var snap = Snap(
            actions: new[] { "ClaimRoute" },
            hand: new[] { H(TrainColor.Blue, 3) },
            routes: new[] { R(5, 3, TrainColor.Blue) });

        // 5 号刚失败过 → 不要死循环再选它
        var a = LocalBrain.Decide(snap, ticketPhase: false, recentFailures: new[] { 5 });
        Assert.NotEqual(ActionKind.ClaimRoute, a?.Kind);
    }

    [Fact]
    public void PrefersHigherScoringRoute()
    {
        var snap = Snap(
            actions: new[] { "ClaimRoute" },
            hand: new[] { H(TrainColor.Blue, 6) },
            routes: new[]
            {
                R(1, 1, TrainColor.Blue),
                R(2, 6, TrainColor.Blue)
            });

        var a = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.Equal(ActionKind.ClaimRoute, a!.Kind);
        Assert.Equal(2, a.RouteId);   // 长路高分优先
    }

    [Fact]
    public void CannotAffordUsesLocomotive()
    {
        // 2 节蓝路，只有 1 蓝 + 1 火车头 → 够
        var snap = Snap(
            actions: new[] { "ClaimRoute" },
            hand: new[] { H(TrainColor.Blue, 1), H(TrainColor.Locomotive, 1) },
            routes: new[] { R(9, 2, TrainColor.Blue) });

        var a = LocalBrain.Decide(snap, ticketPhase: false);
        Assert.Equal(ActionKind.ClaimRoute, a!.Kind);
        Assert.Equal(9, a.RouteId);
    }

    [Fact]
    public void DrawsWhenHandTooSmall()
    {
        var snap = Snap(
            actions: new[] { "TakeFaceUp", "TakeBlind" },
            hand: new[] { H(TrainColor.Blue, 1) },
            market: new[] { TrainColor.Red });

        var a = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.NotNull(a);
        Assert.Contains(a!.Kind, new[] { ActionKind.TakeFaceUp, ActionKind.TakeBlind });
    }

    [Fact]
    public void PrefersLocomotiveFromMarket()
    {
        var snap = Snap(
            actions: new[] { "TakeFaceUp" },
            hand: new[] { H(TrainColor.Blue, 1) },
            market: new[] { TrainColor.Red, TrainColor.Locomotive });

        var a = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.Equal(ActionKind.TakeFaceUp, a!.Kind);
        Assert.Equal(TrainColor.Locomotive, a.Color);   // 火车头最值钱
    }

    [Fact]
    public void KeepTicketsPicksHighestPoints()
    {
        var snap = Snap(tickets: new List<Ticket>());
        snap.OfferedTickets = new List<Ticket>
        {
            T(1, 5),
            T(2, 20),
            T(3, 10)
        };

        var a = LocalBrain.Decide(snap, ticketPhase: true);

        Assert.Equal(ActionKind.KeepTickets, a!.Kind);
        Assert.Equal(new[] { 2, 3 }, a.TicketIds);   // 20 分和 10 分
    }

    [Fact]
    public void KeepTicketsReturnsNullWhenTooFewOffered()
    {
        var snap = Snap();
        snap.OfferedTickets = new List<Ticket> { T(1, 5) };

        Assert.Null(LocalBrain.Decide(snap, ticketPhase: true));
    }

    [Fact]
    public void NeverReturnsInvalidKind()
    {
        // 空快照：没有任何可用动作 → 只能返回 null
        var snap = Snap(actions: Array.Empty<string>());
        var a = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.Null(a);
    }

    [Fact]
    public void AlwaysPicksFromAvailableActions()
    {
        // 只有 TakeBlind 可用时，绝不能返回 ClaimRoute/TakeFaceUp
        var snap = Snap(
            actions: new[] { "TakeBlind" },
            hand: new[] { H(TrainColor.Blue, 1) },
            market: new[] { TrainColor.Red },
            routes: new[] { R(1, 1, TrainColor.Blue) });

        var a = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.NotNull(a);
        Assert.Equal(ActionKind.TakeBlind, a!.Kind);
    }
}
