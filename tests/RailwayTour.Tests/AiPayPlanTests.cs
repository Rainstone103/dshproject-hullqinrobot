using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// AI 自己决定付款组合。
///
/// 用户需求（原话）：
///   「意思是ai可以操作自己花什么卡的组合，而不是一味用默认」
///   「普通的选项也是，让ai自己选」
///
/// 所以两条路径都要能听 AI 的：
///   1. 普通路线（「紫 2 修建」这种按钮）—— 按 AI 的 payPlan 找对应按钮
///   2. 付款面板（颜色格 + 确认修建）—— 按 AI 的 payPlan 填格子
/// 只有 AI 没给、或给的不可行时，才退回启发式。
/// </summary>
public class AiPayPlanTests
{
    [Fact]
    public void ActionParsesPayPlanObject()
    {
        var action = GameAction.Parse("""
        {
          "action": "ClaimRoute",
          "routeId": 12,
          "payPlan": {"蓝": 2, "火车头": 1},
          "payReason": "蓝有6张留4张"
        }
        """);

        Assert.NotNull(action);
        Assert.Equal(ActionKind.ClaimRoute, action!.Kind);
        Assert.NotNull(action.PayPlan);
        Assert.Equal(2, action.PayPlan![TrainColor.Blue]);
        Assert.Equal(1, action.PayPlan[TrainColor.Locomotive]);
        Assert.Equal("蓝有6张留4张", action.PayReason);
    }

    [Fact]
    public void ActionParsesPayPlanArray()
    {
        // 模型有时会用数组形式
        var action = GameAction.Parse("""
        {
          "action": "ClaimRoute",
          "routeId": 5,
          "payPlan": [{"color": "红", "count": 3}]
        }
        """);

        Assert.NotNull(action);
        Assert.NotNull(action!.PayPlan);
        Assert.Equal(3, action.PayPlan![TrainColor.Red]);
    }

    [Fact]
    public void ActionWithoutPayPlanIsFine()
    {
        var action = GameAction.Parse("""{"action":"ClaimRoute","routeId":3}""");

        Assert.NotNull(action);
        Assert.Null(action!.PayPlan);
    }

    [Fact]
    public void PayPlanIgnoresZeroCounts()
    {
        var action = GameAction.Parse("""
        {"action":"ClaimRoute","routeId":1,"payPlan":{"蓝":0,"红":2}}
        """);

        Assert.NotNull(action);
        Assert.NotNull(action!.PayPlan);
        Assert.False(action.PayPlan!.ContainsKey(TrainColor.Blue), "0 张不该进计划");
        Assert.Equal(2, action.PayPlan[TrainColor.Red]);
    }

    [Fact]
    public void ClaimCurrentAcceptsPayPlan()
    {
        var script = ActionScripts.ClaimCurrent("蓝", """{"红":2}""");

        // 脚本要能拿到计划，并优先按计划找按钮
        Assert.Contains("payPlan", script);
        Assert.Contains("按 AI 计划修建", script);
        Assert.Contains("\"红\":2", script.Replace(" ", ""));
    }

    [Fact]
    public void ClaimCurrentWithoutPlanFallsBackToHeuristic()
    {
        var script = ActionScripts.ClaimCurrent(null, null);

        // 没计划时退回「按富余度挑」，不能盲取第一个
        Assert.Contains("bestScore", script);
        Assert.Contains("hand", script);
    }

    [Fact]
    public void PayWithPlanFillsSlotsByName()
    {
        var script = ActionScripts.PayWithPlan("""{"蓝":2,"火车头":1}""");

        Assert.Contains("蓝", script);
        Assert.Contains("火车头", script);
        Assert.Contains("确认修建", script);
        // React 受控输入必须走原生 setter，否则填了不生效
        Assert.Contains("setter", script);
        Assert.Contains("dispatchEvent", script);
    }

    [Fact]
    public void PromptTellsAiToChoosePayment()
    {
        // 提示词必须明确告诉 AI 它可以自己决定花哪几张，
        // 否则模型永远只会用默认方案
        var prompt = PromptBuilder.SystemPrompt;

        Assert.Contains("payPlan", prompt);
        Assert.Contains("payReason", prompt);
        Assert.Contains("富余", prompt);
        Assert.Contains("火车头", prompt);
    }

    [Fact]
    public void PromptExplainsLongRouteReservation()
    {
        // 用户的核心场景：攒 6 张蓝修长路，短途别动蓝
        var prompt = PromptBuilder.SystemPrompt;

        Assert.Contains("留着修长路", prompt);
        Assert.Contains("6 张蓝", prompt);
    }
}
