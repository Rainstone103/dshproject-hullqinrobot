using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 双线路与路线归属。
///
/// 用户要求：
///   · 告诉模型「这两个城市之间有 1 条还是 2 条路」
///   · 告诉模型「其他人修了哪些路」
///   · 规则：2～3 人局，双线路只能占用 1 条（4～5 人局两条都能用）
///
/// 用户点名的三条双线：波特兰→西雅图、西雅图→旧金山、旧金山→洛杉矶。
/// </summary>
public class DualRouteTests
{
    private static Route R(int id, string a, string b, int len, int parallelCount = 1, int owner = 0) =>
        new()
        {
            Id = id,
            CityA = a,
            CityB = b,
            Length = len,
            Color = TrainColor.Unknown,
            RawLabel = $"{a}—{b}，{len}节任意同色" + (owner > 0 ? $"，玩家{owner}已修建" : ""),
            ParallelCount = parallelCount,
            OwnerSeat = owner
        };

    private static GameSnapshot SnapWith(int players)
    {
        var s = new GameSnapshot { Phase = GamePhase.Playing, IsMyTurn = true };
        for (var i = 1; i <= players; i++)
            s.Seats.Add(new PlayerSeat { Seat = i, Occupied = true, IsMe = i == 1 });
        return s;
    }

    [Fact]
    public void PairBlockedInTwoPlayerGame()
    {
        var snap = SnapWith(2);
        // 波特兰—西雅图两条平行线
        snap.Routes.Add(R(1, "波特兰", "西雅图", 1, parallelCount: 2));
        snap.Routes.Add(R(2, "波特兰", "西雅图", 1, parallelCount: 2));

        snap.OccupiedRouteIds.Add(1);   // 已占 1 条

        // 另一条也不能再修
        Assert.True(RoutePlanner.IsPairBlocked(snap, snap.Routes[1]));
    }

    [Fact]
    public void PairBlockedInThreePlayerGame()
    {
        var snap = SnapWith(3);
        snap.Routes.Add(R(1, "旧金山", "洛杉矶", 3, parallelCount: 2));
        snap.Routes.Add(R(2, "旧金山", "洛杉矶", 3, parallelCount: 2));
        snap.OccupiedRouteIds.Add(2);

        Assert.True(RoutePlanner.IsPairBlocked(snap, snap.Routes[0]));
    }

    [Fact]
    public void PairAllowedInFourPlayerGame()
    {
        var snap = SnapWith(4);
        snap.Routes.Add(R(1, "旧金山", "洛杉矶", 3, parallelCount: 2));
        snap.Routes.Add(R(2, "旧金山", "洛杉矶", 3, parallelCount: 2));
        snap.OccupiedRouteIds.Add(1);

        // 4 人局两条都能修
        Assert.False(RoutePlanner.IsPairBlocked(snap, snap.Routes[1]));
    }

    [Fact]
    public void SingleRouteIsNeverPairBlocked()
    {
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "丹佛", "奥马哈", 4, parallelCount: 1));

        Assert.False(RoutePlanner.IsPairBlocked(snap, snap.Routes[0]));
    }

    [Fact]
    public void PairBlockAffectsPathfinding()
    {
        // A—B 有两条平行线，其中一条被占。
        // 2 人局里另一条也不可走，所以 A→B 应该走不通（规划为空）。
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "A", "B", 2, parallelCount: 2));
        snap.Routes.Add(R(2, "A", "B", 2, parallelCount: 2));
        snap.OccupiedRouteIds.Add(1);

        snap.MyTickets.Add(new Ticket
        {
            Id = 1, CityA = "A", CityB = "B", Points = 10, RawText = "A ↔ B 10 分"
        });

        var plan = RoutePlanner.BuildPlan(snap);
        Assert.Empty(plan);
    }

    [Fact]
    public void PairNotBlockedLetsSecondLineBeUsed()
    {
        // 4 人局：一条被占，另一条仍可用
        var snap = SnapWith(4);
        snap.Routes.Add(R(1, "A", "B", 2, parallelCount: 2));
        snap.Routes.Add(R(2, "A", "B", 2, parallelCount: 2));
        snap.OccupiedRouteIds.Add(1);

        snap.MyTickets.Add(new Ticket
        {
            Id = 1, CityA = "A", CityB = "B", Points = 10, RawText = "A ↔ B 10 分"
        });

        var plan = RoutePlanner.BuildPlan(snap);
        Assert.NotEmpty(plan);
        Assert.Equal(2, plan[0].Route.Id);
    }

    [Fact]
    public void PromptListsDualRoutes()
    {
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "波特兰", "西雅图", 1, parallelCount: 2));
        snap.Routes.Add(R(2, "波特兰", "西雅图", 1, parallelCount: 2));

        var prompt = PromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("双线路", prompt);
        Assert.Contains("波特兰", prompt);
        Assert.Contains("两条里只能选一条", prompt);
    }

    [Fact]
    public void PromptWarnsWhenOneLineOfPairTaken()
    {
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "旧金山", "洛杉矶", 3, parallelCount: 2));
        snap.Routes.Add(R(2, "旧金山", "洛杉矶", 3, parallelCount: 2));
        snap.OccupiedRouteIds.Add(1);

        var prompt = PromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("少人局双线只能占 1 条", prompt);
    }

    [Fact]
    public void PromptShowsOpponentOwnedRoutes()
    {
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "丹佛", "海伦娜", 4, owner: 2));
        snap.OccupiedRouteIds.Add(1);

        var prompt = PromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("已被对手占用的路", prompt);
        Assert.Contains("玩家2已修建", prompt);
    }

    [Fact]
    public void PromptShowsMyOwnedRoutes()
    {
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "芝加哥", "纽约", 3));

        var mine = new Dictionary<int, string> { [1] = "芝加哥-纽约(3节蓝)" };
        var prompt = PromptBuilder.BuildUserPrompt(snap, myRoutes: mine);

        Assert.Contains("我已经修好的路", prompt);
        Assert.Contains("芝加哥-纽约", prompt);
    }

    [Fact]
    public void MyRoutesNotDuplicatedAsOpponent()
    {
        var snap = SnapWith(2);
        snap.Routes.Add(R(1, "芝加哥", "纽约", 3, owner: 1));
        snap.OccupiedRouteIds.Add(1);

        var mine = new Dictionary<int, string> { [1] = "芝加哥-纽约(3节蓝)" };
        var prompt = PromptBuilder.BuildUserPrompt(snap, myRoutes: mine);

        // 我修的路不该出现在「对手占用」里
        var idx = prompt.IndexOf("已被对手占用的路", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var section = prompt[idx..];
            Assert.DoesNotContain("id=1 ", section);
        }
    }
}
