using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

public class RouteParsingTests
{
    [Fact]
    public void ParsesColoredRoute()
    {
        var r = Route.Parse("亚特兰大—迈阿密，5节蓝", 2);
        Assert.NotNull(r);
        Assert.Equal("亚特兰大", r!.CityA);
        Assert.Equal("迈阿密", r.CityB);
        Assert.Equal(5, r.Length);
        Assert.Equal(TrainColor.Blue, r.Color);
        Assert.Equal(10, r.Points);
    }

    [Fact]
    public void ParsesGrayRoute()
    {
        var r = Route.Parse("亚特兰大—查尔斯顿，2节任意同色", 1);
        Assert.NotNull(r);
        Assert.True(r!.IsGray);
        Assert.Equal(2, r.Length);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 7)]
    [InlineData(5, 10)]
    [InlineData(6, 15)]
    public void PointsFollowRulebook(int length, int points)
    {
        var r = new Route
        {
            Id = 1, CityA = "A", CityB = "B", Length = length,
            Color = TrainColor.Red, RawLabel = "A-B"
        };
        Assert.Equal(points, r.Points);
    }
}

public class TicketParsingTests
{
    [Fact]
    public void ParsesTicket()
    {
        var t = Ticket.Parse("tlhy-ticket-7", "丹佛 ↔ 埃尔帕索 4 分", false);
        Assert.NotNull(t);
        Assert.Equal(7, t!.Id);
        Assert.Equal("丹佛", t.CityA);
        Assert.Equal("埃尔帕索", t.CityB);
        Assert.Equal(4, t.Points);
    }
}

public class ActionParsingTests
{
    [Fact]
    public void ParsesClaimRouteJson()
    {
        var a = GameAction.Parse("{\"action\":\"ClaimRoute\",\"routeId\":31,\"useColor\":\"黑\",\"reasoning\":\"打通主线\"}");
        Assert.NotNull(a);
        Assert.Equal(ActionKind.ClaimRoute, a!.Kind);
        Assert.Equal(31, a.RouteId);
        Assert.Equal(TrainColor.Black, a.UseColor);
        Assert.Equal("打通主线", a.Reasoning);
    }

    [Fact]
    public void ParsesFromMarkdownFence()
    {
        var text = "```json\n{\"action\":\"TakeFaceUp\",\"color\":\"蓝\"}\n```";
        var a = GameAction.Parse(text);
        Assert.NotNull(a);
        Assert.Equal(ActionKind.TakeFaceUp, a!.Kind);
        Assert.Equal(TrainColor.Blue, a.Color);
    }

    [Fact]
    public void ParsesKeepTickets()
    {
        var a = GameAction.Parse("{\"action\":\"KeepTickets\",\"ticketIds\":[7,12]}");
        Assert.NotNull(a);
        Assert.Equal(ActionKind.KeepTickets, a!.Kind);
        Assert.Equal(new List<int> { 7, 12 }, a.TicketIds);
    }

    [Fact]
    public void UnknownActionReturnsNull()
    {
        Assert.Null(GameAction.Parse("{\"action\":\"Dance\"}"));
        Assert.Null(GameAction.Parse("not json at all"));
    }

    [Fact]
    public void ExtractsJsonFromChatter()
    {
        var text = "我想了想，决定这样走：{\"action\":\"TakeBlind\"} 就这样。";
        var a = GameAction.Parse(text);
        Assert.NotNull(a);
        Assert.Equal(ActionKind.TakeBlind, a!.Kind);
    }
}

public class NicknameTests
{
    [Theory]
    [InlineData(0, 1, "AI")]
    [InlineData(0, 2, "AI")]
    [InlineData(1, 2, "ai")]
    [InlineData(0, 3, "A1")]
    [InlineData(1, 3, "A2")]
    [InlineData(2, 3, "A3")]
    [InlineData(3, 5, "A4")]
    public void AllocatesPerRule(int index, int total, string expected)
        => Assert.Equal(expected, NicknameAllocator.ForIndex(index, total));

    [Theory]
    [InlineData("AI", true)]
    [InlineData("ai", true)]
    [InlineData("A1", true)]
    [InlineData("我", true)]
    [InlineData("ABC", false)]
    [InlineData("", false)]
    public void ValidatesLengthRule(string name, bool expected)
        => Assert.Equal(expected, NicknameAllocator.IsValid(name));
}

public class ClaimableTests
{
    [Fact]
    public void FindsClaimableWithLocomotive()
    {
        var snap = new GameSnapshot
        {
            Hand =
            {
                new HandCard { Color = TrainColor.Red, Count = 2 },
                new HandCard { Color = TrainColor.Locomotive, Count = 1 }
            },
            Routes =
            {
                new Route { Id = 1, CityA = "A", CityB = "B", Length = 3, Color = TrainColor.Red, RawLabel = "x" },
                new Route { Id = 2, CityA = "C", CityB = "D", Length = 5, Color = TrainColor.Blue, RawLabel = "y" }
            }
        };

        var claimable = RailwayTour.Core.Ai.PromptBuilder.ComputeClaimable(snap);
        Assert.Single(claimable);
        Assert.Equal(1, claimable[0].Route.Id);
    }

    [Fact]
    public void SkipsOccupiedRoutes()
    {
        var snap = new GameSnapshot
        {
            Hand = { new HandCard { Color = TrainColor.Red, Count = 3 } },
            Routes = { new Route { Id = 1, CityA = "A", CityB = "B", Length = 3, Color = TrainColor.Red, RawLabel = "x" } },
            OccupiedRouteIds = { 1 }
        };

        Assert.Empty(RailwayTour.Core.Ai.PromptBuilder.ComputeClaimable(snap));
    }
}

public class SettingsRoundTripTests
{
    [Fact]
    public void SerializesAndRestoresModelPool()
    {
        var s = new AppSettings();
        s.ModelPool.Clear();
        s.ModelPool.Add(new ApiEndpoint
        {
            Name = "测试", Provider = "X", BaseUrl = "http://x/v1",
            Model = "m", Thinking = ThinkingLevel.XHigh, ApiKey = "k"
        });
        s.PlayerModelId = s.ModelPool[0].Id;

        var json = s.ToJson();
        var back = AppSettings.FromJson(json);

        Assert.Single(back.ModelPool);
        Assert.Equal(ThinkingLevel.XHigh, back.ModelPool[0].Thinking);
        Assert.Equal("测试", back.ModelPool[0].Name);
        Assert.Equal("k", back.PlayerModel.ApiKey);
    }

    [Theory]
    [InlineData(ThinkingLevel.None, "")]
    [InlineData(ThinkingLevel.Low, "low")]
    [InlineData(ThinkingLevel.High, "high")]
    [InlineData(ThinkingLevel.XHigh, "xhigh")]
    [InlineData(ThinkingLevel.Max, "max")]
    public void MapsThinkingToWire(ThinkingLevel level, string wire)
        => Assert.Equal(wire, level.ToWire());
}

public class ProbeParsingTests
{
    [Fact]
    public void ParsesProbeJson()
    {
        var json = "{" +
                   "\"url\":\"https://game.hullqin.cn/tlhy/zd20\"," +
                   "\"phase\":\"Playing\",\"isMyTurn\":true,\"mySeat\":1,\"isOwner\":true," +
                   "\"seats\":[{\"seat\":1,\"isMe\":true,\"isOwner\":true,\"trainCars\":45,\"handCount\":4,\"score\":3}]," +
                   "\"hand\":[{\"color\":\"白\",\"count\":1}]," +
                   "\"market\":[\"蓝\",\"绿\"]," +
                   "\"routes\":[{\"id\":3,\"cityA\":\"A\",\"cityB\":\"B\",\"length\":1,\"color\":\"\",\"occupied\":false}]," +
                   "\"availableActions\":[\"TakeBlind\",\"ClaimRoute\"]}";

        var probe = PageProbe.Parse(json);
        Assert.NotNull(probe);
        Assert.Equal(GamePhase.Playing, probe!.ToPhase());
        Assert.True(probe.IsMyTurn);

        var snap = probe.ToSnapshot();
        Assert.Equal(1, snap.MySeatNumber);
        Assert.Equal(3, snap.MyScore);
        Assert.Single(snap.Hand);
        Assert.Equal(TrainColor.White, snap.Hand[0].Color);
        Assert.True(snap.Routes[0].IsGray);
    }

    /// <summary>
    /// 回归：页面脚本里 `x && y` 可能得到 null，反序列化到 bool 会让整个探测失败，
    /// 曾导致对局永久卡在「轮到我了」却不出手。
    /// </summary>
    [Fact]
    public void ToleratesNullBooleans()
    {
        var json = "{" +
                   "\"phase\":\"Playing\",\"isMyTurn\":null,\"isOwner\":null," +
                   "\"canConfirmTickets\":null,\"startEnabled\":null," +
                   "\"seats\":[{\"seat\":1,\"isMe\":null,\"isOwner\":null,\"occupied\":null}]," +
                   "\"routes\":[{\"id\":3,\"cityA\":\"A\",\"cityB\":\"B\",\"length\":1,\"occupied\":null}]," +
                   "\"availableActions\":[]}";

        var probe = PageProbe.Parse(json);
        Assert.NotNull(probe);
        Assert.False(probe!.IsMyTurn);
        Assert.False(probe.IsOwner);
        Assert.False(probe.CanConfirmTickets);
        Assert.Single(probe.Seats);
        Assert.False(probe.Seats[0].IsMe);
        Assert.False(probe.Routes[0].Occupied);
    }

    [Fact]
    public void ReturnsNullForGarbage()
    {
        Assert.Null(PageProbe.Parse("not json"));
        Assert.Null(PageProbe.Parse(""));
        Assert.Null(PageProbe.Parse("[]"));
    }
}
