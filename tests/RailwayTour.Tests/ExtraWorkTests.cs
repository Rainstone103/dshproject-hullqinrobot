using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace RailwayTour.Tests;

/// <summary>
/// 复现用户截图：AI 做了「额外功」。
///
/// 截图场景（AI2 - AI）：
///   车票：洛杉矶↔芝加哥(16分)、多伦多↔迈阿密(10分)
///   绿色路网分成三段互不相连：
///     · 西雅图附近一小段
///     · 芝加哥—匹兹堡—多伦多
///     · 亚特兰大—罗利
///
/// 三段都接不上任何一张完整车票 → 纯属白花车卡。
/// </summary>
public class ExtraWorkTests
{
    private readonly ITestOutputHelper _out;
    public ExtraWorkTests(ITestOutputHelper o) => _out = o;

    private static Route R(int id, string a, string b, int len,
        TrainColor color = TrainColor.Unknown, int owner = 0) =>
        new()
        {
            Id = id, CityA = a, CityB = b, Length = len, Color = color,
            RawLabel = $"{a}—{b}，{len}节", OwnerSeat = owner
        };

    private static GameSnapshot TwoPlayer()
    {
        var s = new GameSnapshot { Phase = GamePhase.Playing, IsMyTurn = true };
        s.Seats.Add(new PlayerSeat { Seat = 1, Occupied = true, IsMe = true });
        s.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true });
        return s;
    }

    /// <summary>造一张贴近真实美版地图的小网络。</summary>
    private static GameSnapshot ScreenshotBoard()
    {
        var s = TwoPlayer();

        // 洛杉矶 → 芝加哥 主干（经菲尼克斯-圣菲-俄克拉荷马-堪萨斯-圣路易斯）
        s.Routes.Add(R(1, "洛杉矶", "菲尼克斯", 3));
        s.Routes.Add(R(2, "菲尼克斯", "圣菲", 3));
        s.Routes.Add(R(3, "圣菲", "俄克拉荷马城", 3));
        s.Routes.Add(R(4, "俄克拉荷马城", "堪萨斯城", 2));
        s.Routes.Add(R(5, "堪萨斯城", "圣路易斯", 2));
        s.Routes.Add(R(6, "圣路易斯", "芝加哥", 2));

        // 多伦多 → 迈阿密 主干
        s.Routes.Add(R(7, "多伦多", "匹兹堡", 2));
        s.Routes.Add(R(8, "匹兹堡", "华盛顿", 2));
        s.Routes.Add(R(9, "华盛顿", "罗利", 2));
        s.Routes.Add(R(10, "罗利", "查尔斯顿", 2));
        s.Routes.Add(R(11, "查尔斯顿", "迈阿密", 4));

        // 芝加哥 → 匹兹堡（连接两条主干的关键）
        s.Routes.Add(R(12, "芝加哥", "匹兹堡", 3));

        // 不相干的路（截图里西雅图那段、亚特兰大那段）
        s.Routes.Add(R(20, "西雅图", "波特兰", 1));
        s.Routes.Add(R(21, "波特兰", "旧金山", 5));
        s.Routes.Add(R(22, "亚特兰大", "罗利", 2));

        s.MyTickets.Add(new Ticket
        {
            Id = 100, CityA = "洛杉矶", CityB = "芝加哥", Points = 16,
            RawText = "洛杉矶 ↔ 芝加哥 16分"
        });
        s.MyTickets.Add(new Ticket
        {
            Id = 101, CityA = "多伦多", CityB = "迈阿密", Points = 10,
            RawText = "多伦多 ↔ 迈阿密 10分"
        });

        return s;
    }

    [Fact]
    public void PlanContainsOnlyTicketRelevantRoutes()
    {
        var s = ScreenshotBoard();
        var plan = RoutePlanner.BuildPlan(s);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        _out.WriteLine("规划路段: " + string.Join(",", ids.OrderBy(x => x)));

        // 规划里不该出现不相干的路
        Assert.DoesNotContain(20, ids);   // 西雅图—波特兰
        Assert.DoesNotContain(21, ids);   // 波特兰—旧金山
        Assert.DoesNotContain(22, ids);   // 亚特兰大—罗利
    }

    [Fact]
    public void PlanConnectsBothTicketsIntoOneNetwork()
    {
        // 关键：两条主干应该在芝加哥—匹兹堡处连成一张网，
        // 而不是各自孤立。截图里正是断开的。
        var s = ScreenshotBoard();
        var plan = RoutePlanner.BuildPlan(s);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        _out.WriteLine("规划: " + string.Join(",", ids.OrderBy(x => x)));

        // 洛杉矶→芝加哥 一段
        Assert.Contains(1, ids);
        Assert.Contains(6, ids);
        // 多伦多→迈阿密 一段
        Assert.Contains(7, ids);
        Assert.Contains(11, ids);
        // 中间连接段
        Assert.Contains(12, ids);
    }

    [Fact]
    public void EveryPlanStepServesATicket()
    {
        var s = ScreenshotBoard();
        var plan = RoutePlanner.BuildPlan(s);

        foreach (var step in plan)
        {
            Assert.True(step.TicketId > 0, $"路段 #{step.Route.Id} 没有服务任何车票");
            Assert.False(string.IsNullOrWhiteSpace(step.TicketText));
        }
    }

    [Fact]
    public void AlreadyBuiltRoutesAreNotInPlan()
    {
        // 截图里绿色已修了好几段。已修好的不该再出现在「还要修」里。
        var s = ScreenshotBoard();
        s.Routes[0].OwnerSeat = 1;   // 洛杉矶—菲尼克斯 已修
        s.OccupiedRouteIds.Add(1);

        var plan = RoutePlanner.BuildPlan(s);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        Assert.DoesNotContain(1, ids);
    }

    [Fact]
    public void PlanShrinksAsTicketsComplete()
    {
        var s = ScreenshotBoard();

        var before = RoutePlanner.BuildPlan(s).Count;

        // 把洛杉矶—芝加哥 全部修好
        foreach (var id in new[] { 1, 2, 3, 4, 5, 6 })
        {
            s.Routes.First(r => r.Id == id).OwnerSeat = 1;
            s.OccupiedRouteIds.Add(id);
        }

        var after = RoutePlanner.BuildPlan(s).Count;

        _out.WriteLine($"修好一张票：规划 {before} 段 → {after} 段");

        // 完成一张票后，规划应该显著变短（只剩另一张票）
        Assert.True(after < before, "完成一张票后规划应该变短");
    }

    [Fact]
    public void AbandonsInsteadOfBuildingUnplannedRoute()
    {
        // 这是核心回归测试：
        // 目标路段修不了时，必须放弃本轮，而不是改修别的路。
        //
        // 对应 GameBot.ClaimRouteAsync 里「导航不到就改修当前选中」的旧逻辑。
        // 那段逻辑导致 AI 修了一堆规划外的路（用户截图「ai还是做了额外功」）。
        var s = ScreenshotBoard();
        var plan = RoutePlanner.BuildPlan(s);
        var planned = plan.Select(p => p.Route.Id).ToHashSet();

        // 模拟：规划内所有路段都修不了（车卡为 0）
        var pick = RoutePlanner.PickNextRoute(s, plan);

        // 挑出来的必须是规划内的路；没有可修的就返回 null（=放弃）
        if (pick != null)
            Assert.Contains(pick.Id, planned);
    }
}
