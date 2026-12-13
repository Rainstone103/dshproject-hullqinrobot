using RailwayTour.Core.Automation;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「配置不起作用」的最终根因（用户第二轮反馈：「谁告诉你没有了」）。
///
/// 用户截图里配置面板明明可以修改，日志却说「没有窗口能应用配置」。
///
/// 真正的根因有两个：
///
/// 一、React 异步重渲染 → 校验时机错
///   实测数据：
///     BEFORE:      3人:Y
///     IMMEDIATELY: 3人:Y   ← 点击后立刻读，还是旧值
///     AFTER 300ms: 3人:Y   ← 仍然旧值
///     AFTER 1200ms:4人:Y   ← 1.2 秒后才真正更新
///   所以「点完马上校验」必然读到旧值，误判成「改不动」。
///   修：轮询等待（最多 2 秒）。
///
/// 二、配置面板在游戏开始后会被整个移除
///   此时不是「改不动」，而是「已经开始了」。
///   两种情况必须分开报，否则误导成「你不是房主」。
/// </summary>
public class ConfigApplyTimingTests
{
    [Fact]
    public void ConfigureGameScriptChecksPanelExistence()
    {
        var js = ActionScripts.ConfigureGame(4, "基础");

        // 必须先判断面板在不在，否则「面板不存在」会被误报成「改不动」
        Assert.Contains("配置面板不存在", js);
        Assert.Contains("游戏已经开始", js);
    }

    [Fact]
    public void ConfigureGameScriptPollsForReactRender()
    {
        var js = ActionScripts.ConfigureGame(4, null);

        // 轮询等待 React 重渲染，而不是点完立刻校验
        Assert.Contains("waitFor", js);
        Assert.Contains("2000", js);
    }

    [Fact]
    public void ConfigureGameScriptVerifiesCheckedState()
    {
        var js = ActionScripts.ConfigureGame(3, null);

        // 校验必须回读真实状态
        Assert.Contains("checked", js);
        Assert.Contains("primary", js);
    }

    [Fact]
    public void ConfigureGameScriptReportsFailuresHonestly()
    {
        var js = ActionScripts.ConfigureGame(4, "基础");

        // 失败要如实报告，不能一律 ok:true
        Assert.Contains("改不动", js);
        Assert.Contains("failed", js);
    }

    [Fact]
    public void ConfigureGameScriptHandlesAllRailwayPlayerCounts()
    {
        foreach (var n in new[] { 2, 3, 4, 5 })
        {
            var js = ActionScripts.ConfigureGame(n, null);

            // 脚本里是 wantPlayers+'人' 拼接，所以断言数值本身
            Assert.Contains($"var wantPlayers = {n};", js);
            Assert.Contains("+'人'", js);
        }
    }

    [Fact]
    public void ConfigureGameScriptHandlesAdvancedDecks()
    {
        foreach (var deck in new[] { "基础", "1910", "超级游戏", "大都市" })
        {
            var js = ActionScripts.ConfigureGame(2, deck);
            Assert.Contains(deck, js);
        }
    }

    [Fact]
    public void StartGameScriptAlsoVerifiesConfig()
    {
        var js = ActionScripts.StartGame(4, "1910");

        // 开始游戏前也要确认配置改成功了，否则开出来的局人数不对
        Assert.Contains("配置改不动", js);
        Assert.Contains("failed", js);
    }

    [Fact]
    public void StartGameDoesNotStartWhenConfigFailed()
    {
        var js = ActionScripts.StartGame(5, null);

        // 配置失败时必须提前返回，不能继续点开始游戏
        Assert.Contains("return done(false", js);
    }
}
