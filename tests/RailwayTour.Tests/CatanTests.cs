using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 卡坦岛的模型与本地算法。
/// 重点是：枚举值和页面协议一致、建造消耗正确、决策永远合法。
/// </summary>
public class CatanTests
{
    // ------------------------------------------------------------ 枚举协议

    [Fact]
    public void ResourceEnumMatchesPageProtocol()
    {
        // 页面：e[e.Lumber=0] ... e[e.Ore=4], e[e.None=7]
        Assert.Equal(0, (int)CatanResource.Lumber);
        Assert.Equal(1, (int)CatanResource.Brick);
        Assert.Equal(2, (int)CatanResource.Wool);
        Assert.Equal(3, (int)CatanResource.Grain);
        Assert.Equal(4, (int)CatanResource.Ore);
        Assert.Equal(7, (int)CatanResource.None);
    }

    [Fact]
    public void DevCardEnumMatchesPageProtocol()
    {
        Assert.Equal(0, (int)CatanDevCard.Knight);
        Assert.Equal(1, (int)CatanDevCard.RoadBuilding);
        Assert.Equal(2, (int)CatanDevCard.YearOfPlenty);
        Assert.Equal(3, (int)CatanDevCard.Monopoly);
        Assert.Equal(4, (int)CatanDevCard.Vp);
    }

    [Fact]
    public void OpEnumMatchesPageProtocol()
    {
        Assert.Equal(1, (int)CatanOp.PutHouse);
        Assert.Equal(2, (int)CatanOp.PutRoad);
        Assert.Equal(3, (int)CatanOp.RollDice);
        Assert.Equal(10, (int)CatanOp.BuyHouse);
        Assert.Equal(11, (int)CatanOp.BuyRoad);
        Assert.Equal(12, (int)CatanOp.BuyDevCard);
        Assert.Equal(13, (int)CatanOp.BuyCity);
        Assert.Equal(14, (int)CatanOp.ExchangeWithBank);
        Assert.Equal(15, (int)CatanOp.ExchangeWithPlayer);
    }

    [Fact]
    public void AppLevelOpsDoNotCollideWithPageOps()
    {
        // EndTurn/Trade 是应用层动作，不能占用页面的 0..15
        Assert.True((int)CatanOp.EndTurn >= 100);
        Assert.True((int)CatanOp.Trade >= 100);
        Assert.True((int)CatanOp.StartGame >= 100);
        Assert.True((int)CatanOp.Wait >= 100);
    }

    // ------------------------------------------------------------ 建造消耗

    [Fact]
    public void BuildCostsAreCorrect()
    {
        var house = CatanResourceExtensions.CostOf(CatanOp.BuyHouse)!;
        Assert.Equal(1, house[CatanResource.Lumber]);
        Assert.Equal(1, house[CatanResource.Brick]);
        Assert.Equal(1, house[CatanResource.Wool]);
        Assert.Equal(1, house[CatanResource.Grain]);

        var city = CatanResourceExtensions.CostOf(CatanOp.BuyCity)!;
        Assert.Equal(2, city[CatanResource.Grain]);
        Assert.Equal(3, city[CatanResource.Ore]);

        var road = CatanResourceExtensions.CostOf(CatanOp.BuyRoad)!;
        Assert.Equal(1, road[CatanResource.Lumber]);
        Assert.Equal(1, road[CatanResource.Brick]);

        var dev = CatanResourceExtensions.CostOf(CatanOp.BuyDevCard)!;
        Assert.Equal(1, dev[CatanResource.Wool]);
        Assert.Equal(1, dev[CatanResource.Grain]);
        Assert.Equal(1, dev[CatanResource.Ore]);
    }

    [Fact]
    public void FreePlacementHasNoCost()
    {
        Assert.Null(CatanResourceExtensions.CostOf(CatanOp.PutHouse));
        Assert.Null(CatanResourceExtensions.CostOf(CatanOp.PutRoad));
    }

    [Fact]
    public void CanAffordWorks()
    {
        var res = new CatanResources { Lumber = 1, Brick = 1, Wool = 1, Grain = 1 };
        Assert.True(res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyHouse)));
        Assert.False(res.CanAfford(CatanResourceExtensions.CostOf(CatanOp.BuyCity)));

        // 免费放置永远付得起
        Assert.True(res.CanAfford(null));
    }

    [Fact]
    public void MissingTextDescribesShortfall()
    {
        var res = new CatanResources { Grain = 1, Ore = 1 };
        var missing = res.MissingText(CatanResourceExtensions.CostOf(CatanOp.BuyCity));

        Assert.Contains("麦差1", missing);
        Assert.Contains("矿差2", missing);
    }

    // ------------------------------------------------------------ 快照

    private static CatanSnapshot Snap(
        string phase = "Playing",
        bool myTurn = true,
        int targets = 3,
        CatanResources? res = null,
        bool canRoll = false,
        bool canEnd = false,
        bool canHouse = false,
        bool canCity = false,
        bool canRoad = false,
        bool canDev = false)
    {
        var s = new CatanSnapshot
        {
            Phase = phase,
            IsMyTurn = myTurn,
            MySeat = 1,
            Resources = res ?? new CatanResources(),
            CanRoll = canRoll,
            CanEnd = canEnd,
            CanBuildHouse = canHouse,
            CanBuildCity = canCity,
            CanBuildRoad = canRoad,
            CanBuyDev = canDev
        };
        for (var i = 0; i < targets; i++)
            s.PlaceTargets.Add(new CatanTarget { Cx = i, Cy = i, X = 100 + i, Y = 100 + i });
        return s;
    }

    [Fact]
    public void VictoryPointsCountBuildingsAndVpCards()
    {
        var s = Snap();
        // 必须标 IsMine：胜利点只算自己的建筑。
        // 以前把对手的建筑也算进来，AI 会误判自己快赢了。
        s.Villages.Add(new CatanBuilding { Id = "vill0", IsMine = true });
        s.Villages.Add(new CatanBuilding { Id = "vill1", IsMine = true });
        s.Cities.Add(new CatanBuilding { Id = "city0", IsMine = true });
        s.DevCards.Vp = 1;

        // 2 村庄 + 1 城市×2 + 1 分数卡 = 5
        Assert.Equal(5, s.VictoryPoints);
    }

    [Fact]
    public void VictoryPointsIgnoreOpponentBuildings()
    {
        var s = Snap();
        s.Villages.Add(new CatanBuilding { Id = "vill0", IsMine = true });
        // 对手的建筑不该计入我的分
        s.Villages.Add(new CatanBuilding { Id = "vill1", IsMine = false });
        s.Cities.Add(new CatanBuilding { Id = "city0", IsMine = false });

        Assert.Equal(1, s.VictoryPoints);
        Assert.Equal(1, s.MyVillages);
        Assert.Equal(0, s.MyCities);
    }

    [Fact]
    public void BuildingQuotasAreEnforced()
    {
        var s = Snap();

        // 村庄上限 5
        for (var i = 0; i < CatanRules.MaxVillages; i++)
            s.Villages.Add(new CatanBuilding { Id = $"vill{i}", IsMine = true });
        Assert.False(s.CanPlaceMoreVillages);

        // 但城市还能建：5 个村庄都可以升级成城市（升级时村庄名额退回）
        Assert.True(s.CanPlaceMoreCities);

        // 城市名额也用完后就不能再建了
        for (var i = 0; i < CatanRules.MaxCities; i++)
            s.Cities.Add(new CatanBuilding { Id = $"city{i}", IsMine = true });
        Assert.False(s.CanPlaceMoreCities);
    }

    [Fact]
    public void CityNeedsVillageToUpgrade()
    {
        var s = Snap();
        s.Villages.Add(new CatanBuilding { Id = "vill0", IsMine = true });

        // 有村庄、城市名额未满 → 能升级
        Assert.True(s.CanPlaceMoreCities);

        s.Cities.Add(new CatanBuilding { Id = "city0", IsMine = true });
        s.Villages.Clear();   // 村庄升级掉了

        // 没村庄可升级 → 建不了城
        Assert.False(s.CanPlaceMoreCities);
    }

    [Fact]
    public void TwoPlayerWinPointsIsFifteen()
    {
        // 2 人局 15 分获胜，3～4 人局 10 分
        Assert.Equal(15, CatanRules.WinPoints(2));
        Assert.Equal(10, CatanRules.WinPoints(3));
        Assert.Equal(10, CatanRules.WinPoints(4));
    }

    // ------------------------------------------------------------ 本地算法

    [Fact]
    public void SetupHousePicksTarget()
    {
        var s = Snap(phase: "SetupHouse");
        var a = CatanBrain.Decide(s);

        Assert.NotNull(a);
        Assert.Equal(CatanOp.PutHouse, a!.Op);
        Assert.NotNull(a.TargetIndex);
        Assert.InRange(a.TargetIndex!.Value, 0, 2);
    }

    [Fact]
    public void SetupRoadPicksTarget()
    {
        var s = Snap(phase: "SetupRoad");
        var a = CatanBrain.Decide(s);

        Assert.NotNull(a);
        Assert.Equal(CatanOp.PutRoad, a!.Op);
    }

    [Fact]
    public void RollsDiceFirst()
    {
        var s = Snap(canRoll: true, canEnd: true);
        var a = CatanBrain.Decide(s);

        Assert.Equal(CatanOp.RollDice, a!.Op);
    }

    [Fact]
    public void BuildsCityBeforeVillage()
    {
        // 资源够城市（麦2矿3）也够村庄
        var res = new CatanResources { Lumber = 1, Brick = 1, Wool = 1, Grain = 2, Ore = 3 };
        var s = Snap(res: res, canHouse: true, canCity: true, canRoad: true);
        // 城市是把村庄升级来的：没有自己的村庄就建不出来
        s.Villages.Add(new CatanBuilding { Id = "vill0", IsMine = true });

        var a = CatanBrain.Decide(s);

        Assert.Equal(CatanOp.BuyCity, a!.Op);   // 城市产出翻倍，优先
    }

    [Fact]
    public void DoesNotBuildCityWithoutOwnVillage()
    {
        // 资源够城市，但没有自己的村庄可升级 → 不能建城，应该改建村庄
        var res = new CatanResources { Lumber = 1, Brick = 1, Wool = 1, Grain = 2, Ore = 3 };
        var s = Snap(res: res, canHouse: true, canCity: true, canRoad: true);

        var a = CatanBrain.Decide(s);

        Assert.NotEqual(CatanOp.BuyCity, a!.Op);
        Assert.Equal(CatanOp.BuyHouse, a.Op);
    }

    [Fact]
    public void DoesNotBuildWhenQuotaFull()
    {
        // 村庄名额满了就不该再建村（按钮会置灰，点了没反应会死循环）
        var res = new CatanResources { Lumber = 9, Brick = 9, Wool = 9, Grain = 9, Ore = 9 };
        var s = Snap(res: res, canHouse: true, canCity: false, canRoad: false);
        for (var i = 0; i < CatanRules.MaxVillages; i++)
            s.Villages.Add(new CatanBuilding { Id = $"vill{i}", IsMine = true });

        var a = CatanBrain.Decide(s);

        Assert.NotEqual(CatanOp.BuyHouse, a?.Op);
    }

    [Fact]
    public void BuildsVillageWhenNoCityAffordable()
    {
        var res = new CatanResources { Lumber = 1, Brick = 1, Wool = 1, Grain = 1 };
        var s = Snap(res: res, canHouse: true, canRoad: true);

        var a = CatanBrain.Decide(s);

        Assert.Equal(CatanOp.BuyHouse, a!.Op);
    }

    [Fact]
    public void BuildsRoadWhenOnlyRoadAffordable()
    {
        var res = new CatanResources { Lumber = 1, Brick = 1 };
        var s = Snap(res: res, canRoad: true);

        var a = CatanBrain.Decide(s);

        Assert.Equal(CatanOp.BuyRoad, a!.Op);
    }

    [Fact]
    public void EndsTurnWhenNothingToDo()
    {
        var s = Snap(res: new CatanResources(), canEnd: true);
        var a = CatanBrain.Decide(s);

        Assert.Equal(CatanOp.EndTurn, a!.Op);
    }

    [Fact]
    public void ReturnsNullWhenNotMyTurn()
    {
        var s = Snap(myTurn: false, canRoll: true);
        Assert.Null(CatanBrain.Decide(s));
    }

    [Fact]
    public void SkipsFailedTargets()
    {
        var s = Snap(phase: "SetupHouse", targets: 3);
        var a = CatanBrain.Decide(s, recentFailures: new[] { 0 });

        Assert.NotNull(a);
        Assert.NotEqual(0, a!.TargetIndex);
    }

    [Fact]
    public void NeverReturnsNullTargetWhenTargetsExist()
    {
        // 所有目标都失败过 → 仍要给一个（地图可能已经变了）
        var s = Snap(phase: "SetupHouse", targets: 3);
        var a = CatanBrain.Decide(s, recentFailures: new[] { 0, 1, 2 });

        Assert.NotNull(a);
        Assert.NotNull(a!.TargetIndex);
    }

    [Fact]
    public void NoTargetsMeansNoPlacementAction()
    {
        var s = Snap(phase: "SetupHouse", targets: 0);
        Assert.Null(CatanBrain.Decide(s));
    }

    // ------------------------------------------------------------ 动作解析

    [Fact]
    public void ParsesAiJson()
    {
        var a = CatanAction.Parse("""{"op":"BuyHouse","targetIndex":3,"reasoning":"修个村庄"}""");

        Assert.NotNull(a);
        Assert.Equal(CatanOp.BuyHouse, a!.Op);
        Assert.Equal(3, a.TargetIndex);
        Assert.Equal("修个村庄", a.Reasoning);
    }

    [Fact]
    public void ParsesJsonInsideProse()
    {
        var a = CatanAction.Parse("我想了想，应该这样：{\"op\":\"RollDice\"} 就这样");

        Assert.NotNull(a);
        Assert.Equal(CatanOp.RollDice, a!.Op);
    }

    [Fact]
    public void ParsesChineseOp()
    {
        var a = CatanAction.Parse("""{"op":"修城市","targetIndex":1}""");
        Assert.Equal(CatanOp.BuyCity, a!.Op);
    }

    [Fact]
    public void ParsesLowercaseAliases()
    {
        Assert.Equal(CatanOp.EndTurn, CatanAction.Parse("""{"op":"endturn"}""")!.Op);
        Assert.Equal(CatanOp.BuyDevCard, CatanAction.Parse("""{"op":"buydev"}""")!.Op);
    }

    [Fact]
    public void ReturnsNullForGarbage()
    {
        Assert.Null(CatanAction.Parse(""));
        Assert.Null(CatanAction.Parse("完全不是 JSON"));
        Assert.Null(CatanAction.Parse("""{"op":"不存在的动作"}"""));
    }

    [Fact]
    public void ActionToStringIsReadable()
    {
        Assert.Equal("掷骰子", new CatanAction { Op = CatanOp.RollDice }.ToString());
        Assert.Equal("修村庄 #2", new CatanAction { Op = CatanOp.BuyHouse, TargetIndex = 2 }.ToString());
    }

    // ------------------------------------------------------------ 探测解析

    [Fact]
    public void ParsesProbeJson()
    {
        var json = """
        {
          "phase": "SetupRoad",
          "isMyTurn": true,
          "mySeat": 1,
          "isOwner": true,
          "resources": { "lumber": 2, "brick": 2, "wool": 0, "grain": 0, "ore": 0 },
          "resourceTotal": 4,
          "placeTargets": [ { "kind": "vertex", "cx": 173.2, "cy": -600, "x": 731, "y": 216 } ],
          "availableActions": [ "PlaceRoad" ],
          "canEnd": true
        }
        """;

        var probe = RailwayTour.Core.Automation.CatanProbeResult.Parse(json);

        Assert.NotNull(probe);
        Assert.Equal("SetupRoad", probe!.Phase);
        Assert.True(probe.IsMyTurn);
        Assert.Equal(1, probe.MySeat);
        Assert.Equal(2, probe.Resources.Lumber);
        Assert.Single(probe.PlaceTargets);
        Assert.Equal(731, probe.PlaceTargets[0].X);

        var snap = probe.ToSnapshot();
        Assert.Equal("SetupRoad", snap.Phase);
        Assert.Equal(4, snap.Resources.Total);
    }

    [Fact]
    public void ParsesProbeWithNullBools()
    {
        var json = """{"phase":"Playing","isMyTurn":null,"isOwner":null,"canRoll":null}""";

        var probe = RailwayTour.Core.Automation.CatanProbeResult.Parse(json);

        Assert.NotNull(probe);
        Assert.False(probe!.IsMyTurn);
        Assert.False(probe.CanRoll);
    }

    [Fact]
    public void ReturnsNullForNonObjectProbe()
    {
        Assert.Null(RailwayTour.Core.Automation.CatanProbeResult.Parse("[1,2,3]"));
        Assert.Null(RailwayTour.Core.Automation.CatanProbeResult.Parse("nope"));
    }

    // ------------------------------------------------------------ 脚本安全

    [Fact]
    public void EndTurnScriptDoesNotMatchEndGameButton()
    {
        // 曾经出过事故：btnHas('结束') 命中了顶部的「结束游戏」，
        // AI 一回合就把整局掐掉了。必须用去掉 emoji 后的精确匹配。
        var script = RailwayTour.Core.Automation.CatanScripts.EndTurn();

        Assert.Contains("btnExact('结束')", script);
        Assert.DoesNotContain("btnHas('结束')", script);

        // 精确匹配函数本身要存在
        Assert.Contains("function btnExact", script);
        Assert.Contains("function stripEmoji", script);
    }

    [Fact]
    public void AllButtonScriptsAvoidSubstringMatching()
    {
        // 所有动作脚本都不该再用 btnHas（子串匹配太危险）
        var scripts = new[]
        {
            RailwayTour.Core.Automation.CatanScripts.StartGame(),
            RailwayTour.Core.Automation.CatanScripts.RollDice(),
            RailwayTour.Core.Automation.CatanScripts.BuyDevCard(),
            RailwayTour.Core.Automation.CatanScripts.OpenTrade(),
            RailwayTour.Core.Automation.CatanScripts.Cancel(),
            RailwayTour.Core.Automation.CatanScripts.EndTurn()
        };

        foreach (var s in scripts)
            Assert.DoesNotContain("btnHas(", s);
    }

    [Fact]
    public void BuildModeUsesExactButtonNames()
    {
        foreach (var what in new[] { "house", "city", "road" })
        {
            var s = RailwayTour.Core.Automation.CatanScripts.EnterBuildMode(what);
            Assert.Contains("btnExact(label)", s);
        }
    }

    [Fact]
    public void SeatWithSwapButtonCountsAsVacant()
    {
        // 空位的按钮是「加入」或「换位」。
        // 曾经只判「加入」，把「换位」的空位当成已坐，导致
        // 「已坐人数」永远偏大、房主反复点开始游戏（日志刷屏）。
        var json = """
        {
          "phase": "Waiting",
          "mySeat": 1,
          "isOwner": true,
          "seats": [
            { "seat": 1, "occupied": true,  "isMe": true,  "isOwner": true,  "text": "AI 房主 1 我" },
            { "seat": 2, "occupied": false, "isMe": false, "isOwner": false, "text": "换位 2" }
          ],
          "joinableSeats": [ 2 ]
        }
        """;

        var probe = RailwayTour.Core.Automation.CatanProbeResult.Parse(json);

        Assert.NotNull(probe);
        Assert.Equal(1, probe!.Seats.Count(s => s.Occupied));   // 只有我
        Assert.Single(probe.JoinableSeats);
        Assert.Equal(2, probe.JoinableSeats[0]);
    }

    [Fact]
    public void ProbeScriptTreatsSwapButtonAsVacant()
    {
        var script = RailwayTour.Core.Automation.CatanProbe.ProbeScript;

        // 判定空位必须同时认「加入」和「换位」
        Assert.Contains("换位", script);
        Assert.Contains("isVacant", script);
    }

    [Fact]
    public void SetPlayerCountClicksDirectlyAndDefersConfirmation()
    {
        // 曾经报「成功」但人数没变（假成功）：先派发 pointerdown 再 click，
        // 事件被 React Aria 吞掉。
        // 也不能同步读回 checked：React 受控组件要等重渲染，同步读会读到旧值
        // → 误报「没选中」。确认交给 C# 侧下一轮 ReadConfig()。
        var s = RailwayTour.Core.Automation.CatanScripts.SetPlayerCount(3);

        Assert.Contains(".click()", s);
        Assert.DoesNotContain("realClick(radios", s);
        // 不应该在脚本里断言失败
        Assert.DoesNotContain("但没选中", s);
    }

    [Fact]
    public void SetMapClicksDirectlyAndDefersConfirmation()
    {
        var s = RailwayTour.Core.Automation.CatanScripts.SetMap("小");

        Assert.Contains(".click()", s);
        Assert.DoesNotContain("realClick(radios", s);
        Assert.DoesNotContain("但没选中", s);
    }

    [Fact]
    public void RobberTargetsUseRenderedTileRefsNotDefsTemplates()
    {
        // 真正的棋盘地块是 <use href="#trN">，
        // 而 g#trN 在 <defs> 里只是模板（getBoundingClientRect 全 0）。
        // 直接查 g#trN 会一个强盗目标都拿不到。
        var s = RailwayTour.Core.Automation.CatanScripts.RobberTargets();

        Assert.Contains("#tr", s);
        Assert.Contains("querySelectorAll('use')", s);
        Assert.DoesNotContain("g[id^=\"tr\"]", s);
    }

    // ------------------------------------------------------------ 提示词

    [Fact]
    public void PromptMentionsCostsAndActions()
    {
        var s = Snap(res: new CatanResources { Lumber = 1, Brick = 1 }, canHouse: true);
        s.AvailableActions.Add("BuildHouse");

        var p = RailwayTour.Core.Ai.CatanPromptBuilder.BuildUserPrompt(s);

        Assert.Contains("修村庄", p);
        Assert.Contains("木1", p);
        Assert.Contains("可放置目标", p);
        Assert.Contains("[0]", p);
    }

    [Fact]
    public void PromptShowsMissingResources()
    {
        var s = Snap(res: new CatanResources(), canHouse: true);
        var p = RailwayTour.Core.Ai.CatanPromptBuilder.BuildUserPrompt(s);

        Assert.Contains("资源不足", p);
    }

    [Fact]
    public void SystemPromptIsJsonOnly()
    {
        var sp = RailwayTour.Core.Ai.CatanPromptBuilder.SystemPrompt;

        Assert.Contains("JSON", sp);
        Assert.Contains("卡坦岛", sp);
        Assert.Contains("targetIndex", sp);
    }
}
