using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// LLM 也必须按车票规划修路。
///
/// 用户反馈：「我明明用的是 deepseek 的 llm api，它还在地图上随机找路建」。
///
/// 根因：RoutePlanner 只接进了本地算法（LocalBrain），
/// LLM 路径完全没用它；而且 prompt 里还列了「地图上还空着的路线（节选）」
/// 60 条随机路线，模型就从里面随便挑一条。
///
/// 修法：
///   1. prompt 改成显示「车票路径规划」，不再列随机空路线
///   2. GameBot 加硬校验 EnforceRoutePlanAsync：
///      模型选了计划外的路就换成计划里最该修的那条
/// </summary>
public class LlmRoutePlanEnforcementTests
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

    private static GameSnapshot MainLine()
    {
        var s = new GameSnapshot { Phase = GamePhase.Playing, IsMyTurn = true };

        s.Routes.Add(R(1, "洛杉矶", "菲尼克斯", 2));
        s.Routes.Add(R(2, "菲尼克斯", "圣菲", 2));
        s.Routes.Add(R(3, "圣菲", "芝加哥", 3));
        s.Routes.Add(R(4, "芝加哥", "纽约", 3));

        // 不相干的路
        s.Routes.Add(R(20, "洛杉矶", "拉斯维加斯", 2));
        s.Routes.Add(R(21, "艾尔帕索", "圣菲", 2));

        s.MyTickets.Add(new Ticket
        {
            Id = 100, CityA = "洛杉矶", CityB = "纽约", Points = 20, RawText = "洛杉矶 ↔ 纽约 20 分"
        });

        return s;
    }

    [Fact]
    public void PromptShowsTicketPlanInsteadOfRandomRoutes()
    {
        var snap = MainLine();
        var prompt = PromptBuilder.BuildUserPrompt(snap);

        // 必须显示规划
        Assert.Contains("车票路径规划", prompt);

        // 不能再出现「随机空路线节选」这个误导性小节
        Assert.DoesNotContain("地图上还空着的路线", prompt);
    }

    [Fact]
    public void PromptPlanContainsMainLineRouteIds()
    {
        var snap = MainLine();
        var prompt = PromptBuilder.BuildUserPrompt(snap);

        // 规划路径上的 id 应该出现在 prompt 里
        Assert.Contains("id=1", prompt);
        Assert.Contains("id=4", prompt);
    }

    [Fact]
    public void PromptTellsModelNotToPickIrrelevantRoutes()
    {
        var prompt = PromptBuilder.BuildUserPrompt(MainLine());

        Assert.Contains("不要在地图上随便挑", prompt);
    }

    [Fact]
    public void PlannerRejectsIrrelevantRoute()
    {
        // 模拟模型选了「洛杉矶→拉斯维加斯」(#20)，规划里不该有它
        var snap = MainLine();
        var plan = RoutePlanner.BuildPlan(snap);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        Assert.DoesNotContain(20, ids);
        Assert.DoesNotContain(21, ids);

        // 规划里应该有的是主干线
        Assert.Contains(1, ids);
        Assert.Contains(2, ids);
        Assert.Contains(3, ids);
        Assert.Contains(4, ids);
    }

    [Fact]
    public void PickNextReturnsAPlannedRoute()
    {
        var snap = MainLine();
        snap.Hand.Add(new HandCard { Color = TrainColor.Blue, Count = 3 });

        var plan = RoutePlanner.BuildPlan(snap);
        var pick = RoutePlanner.PickNextRoute(snap, plan);

        Assert.NotNull(pick);
        Assert.Contains(pick!.Id, plan.Select(p => p.Route.Id));
    }

    [Fact]
    public void PlanIsEmptyWhenNoTickets()
    {
        var snap = MainLine();
        snap.MyTickets.Clear();

        // 没票就没有规划，此时应允许模型自由发挥（不硬干预）
        Assert.Empty(RoutePlanner.BuildPlan(snap));
    }

    [Fact]
    public void PlanSkipsOccupiedRoutes()
    {
        var snap = MainLine();
        snap.OccupiedRouteIds.Add(20);   // 不相干的路被占，不影响主干线

        var plan = RoutePlanner.BuildPlan(snap);
        var ids = plan.Select(p => p.Route.Id).ToHashSet();

        Assert.Contains(1, ids);
        Assert.DoesNotContain(20, ids);
    }

    [Fact]
    public void OccupiedSegmentOnOnlyPathYieldsNoPlan()
    {
        // 主干线是唯一通路，中间被占就真的走不通了 →
        // 规划为空是正确的（此时应改抽新票或绕远，不该硬修）
        var snap = MainLine();
        snap.OccupiedRouteIds.Add(2);   // 菲尼克斯—圣菲被占

        var plan = RoutePlanner.BuildPlan(snap);

        Assert.Empty(plan);
    }
}
