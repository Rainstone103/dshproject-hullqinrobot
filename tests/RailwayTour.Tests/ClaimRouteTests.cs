using RailwayTour.Core.Automation;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 修路脚本的回归测试。
///
/// 背景：AI 一直只抽牌不修路，根因有三层：
/// 1. 页面不响应「点地图路线」来选中（脚本 click 和真实鼠标点击都试过，aria-pressed 不变）；
/// 2. 真正可点的是普通 button：「上一条可修」「下一条可修」用来切换候选，
///    「火车头 1 紫 1 修建」才是确认修建；
/// 3. SVG 元素没有 .click()，直接调会抛 "el.click is not a function"。
/// </summary>
public class ClaimRouteScriptTests
{
    [Fact]
    public void ClaimRouteScriptExistsAndIsNotTrivial()
    {
        var script = ActionScripts.ClaimRoute(1, "紫", "丹佛—圣菲，2节任意同色");
        Assert.False(string.IsNullOrWhiteSpace(script));
        Assert.True(script.Length > 200);
    }

    [Fact]
    public void ClaimRouteUsesCycleButtonsNotMapClick()
    {
        var script = ActionScripts.ClaimRoute(7, "蓝", null);

        // 必须依赖循环按钮
        Assert.Contains("下一条可修", script);
        Assert.Contains("上一条可修", script);

        // 必须找「修建」按钮
        Assert.Contains("修建", script);
    }

    [Fact]
    public void ClaimRouteDoesNotFailWhenRouteIdIsZero()
    {
        // 模型没给 routeId 时也不能直接失败：应该改修当前选中的那条
        var script = ActionScripts.ClaimRoute(0, null, null);
        Assert.Contains("下一条可修", script);
        Assert.Contains("修建", script);
    }

    [Fact]
    public void ClaimRouteEmbedsColorHint()
    {
        var script = ActionScripts.ClaimRoute(3, "红", null);
        Assert.Contains("红", script);
    }

    [Fact]
    public void ClaimRouteReportsFailureClearly()
    {
        var script = ActionScripts.ClaimRoute(3, null, null);
        Assert.Contains("没有可用的修建按钮", script);
    }

    [Fact]
    public void ClaimRouteEscapesRouteLabel()
    {
        // 城市名里可能有引号，必须被正确转义
        var script = ActionScripts.ClaimRoute(3, null, """他说"这"是路""");
        Assert.False(string.IsNullOrWhiteSpace(script));
        Assert.Contains("下一条可修", script);
    }
}

/// <summary>realClick 必须兼容 SVG（没有 .click 方法）。</summary>
public class RealClickCompatibilityTests
{
    [Fact]
    public void HelpersGuardAgainstMissingClickMethod()
    {
        var script = ActionScripts.ClaimRoute(1, null, null);

        // 必须有 typeof 检查，否则 SVG 路线会抛 "el.click is not a function"
        Assert.Contains("typeof", script);
    }

    [Fact]
    public void ActionScriptsAllCompile()
    {
        // 冒烟：所有动作脚本都能生成非空字符串
        var scripts = new[]
        {
            ActionScripts.TakeBlind(),
            ActionScripts.DrawTickets(),
            ActionScripts.SelectTopTickets(2),
            ActionScripts.KeepTickets(new[] { 1, 2 }),
            ActionScripts.CancelSelection(),
            ActionScripts.ClaimRoute(1, "蓝", null),
            ActionScripts.RouteCenter(1, null),
            ActionScripts.TakeFaceUp("红"),
            ActionScripts.SitDown(1),
            ActionScripts.SetNickname("AI"),
            ActionScripts.StartGame(2, "基础"),
            ActionScripts.ConfigureGame(2, "基础"),
            ActionScripts.EnterRoom("room1"),
            ActionScripts.EndGame()
        };

        foreach (var s in scripts)
        {
            Assert.False(string.IsNullOrWhiteSpace(s));
            Assert.DoesNotContain("{{", s);   // 模板占位符必须都被替换
        }
    }
}
