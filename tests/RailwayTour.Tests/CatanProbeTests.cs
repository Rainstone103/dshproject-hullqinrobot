using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 卡坦岛探测与交易能力。
///
/// 这几个测试锁住踩过的真实坑：
///  1. bank 从来没被赋值 → AI 一直以为「银行资源全空」，放弃交易空转；
///  2. 交易比例 4:1，手里不足 4 张时点「交易」毫无反应；
///  3. view 里没有「我是谁」的字段，不能拿它覆盖手牌。
/// </summary>
public class CatanProbeTests
{
    [Fact]
    public void ProbeParsesBankFromPage()
    {
        // 页面底部「🏦 🌲 16 🧱 19 🐑 17 🌾 19 🪨 17 🔨 25」
        var json = """
        {
          "phase": "Playing",
          "resources": { "lumber": 1, "brick": 0, "wool": 0, "grain": 0, "ore": 2 },
          "bank": { "lumber": 16, "brick": 19, "wool": 17, "grain": 19, "ore": 17, "dev": 25 },
          "bankDev": 25
        }
        """;

        var p = CatanProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.Equal(16, p!.Bank.Lumber);
        Assert.Equal(19, p.Bank.Brick);
        Assert.Equal(25, p.BankDev);
    }

    [Fact]
    public void ProbeReadsTradeCapability()
    {
        // 手里 4 张木头 → 够 4:1，可以换
        var json = """
        {
          "phase": "Playing",
          "resources": { "lumber": 4, "brick": 0, "wool": 1, "grain": 0, "ore": 0 },
          "tradeRatio": 4,
          "tradableResources": ["lumber"],
          "canTradeNow": true
        }
        """;

        var p = CatanProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.True(p!.CanTradeNow);
        Assert.Equal(4, p.TradeRatio);
        Assert.Single(p.TradableResources);
        Assert.Equal("lumber", p.TradableResources[0]);
    }

    [Fact]
    public void NotTradableWithOnlyThreeCards()
    {
        // 3 张同种不够 4:1 —— 这正是 AI 之前反复点交易却毫无反应的原因
        var json = """
        {
          "phase": "Playing",
          "resources": { "lumber": 3, "brick": 0, "wool": 0, "grain": 0, "ore": 0 },
          "tradeRatio": 4,
          "tradableResources": [],
          "canTradeNow": false
        }
        """;

        var p = CatanProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.False(p!.CanTradeNow);
        Assert.Empty(p.TradableResources);
    }

    [Fact]
    public void ProbeReadsRobberTileIndex()
    {
        var json = """{ "phase": "Playing", "robber": 1, "statusText": "等待你移动强盗" }""";

        var p = CatanProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.Equal(1, p!.Robber);
        Assert.Contains("移动强盗", p.StatusText);
    }

    [Fact]
    public void RobberTargetsSkipCurrentTile()
    {
        // 坑：原来永远取 targets[0]，而强盗本来就在那块地上，
        // 点它等于没点，页面状态不变 → 无限循环刷「移动强盗 → 已点击」。
        var script = CatanScripts.RobberTargets();

        Assert.Contains("#rob", script);
        Assert.Contains("robRect", script);
        // 必须用「强盗中心落在地块矩形内」判断，不能靠坐标差
        Assert.Contains("robRect.cx >= r.left", script);
    }

    [Fact]
    public void RobberScriptFindsRealInstanceNotDefsTemplate()
    {
        // 坑：#rob 是 <defs> 里的模板（宽高 0，x/y 是模板坐标），
        // 量它得到假坐标。真实实例是 <use xlink:href="#rob">。
        var script = CatanScripts.RobberTargets();

        Assert.Contains("xlink:href", script);
        Assert.Contains("querySelectorAll('use')", script);
        // 不能再出现直接量 #rob 的写法
        Assert.DoesNotContain("document.querySelector('#rob')", script);
    }

    [Fact]
    public void GameStateScriptAvoidsPositionField()
    {
        // view 是服务端下发的公共视图，没有「我是谁」的字段。
        // 用 view.position 取 playerData 下标会拿到 undefined。
        var script = CatanScripts.GameState();

        Assert.Contains("bankData", script);
        Assert.Contains("playerData", script);
    }

    [Fact]
    public void ProbeDoesNotOverwriteHandFromPublicView()
    {
        // 手牌必须从 DOM 读；view.playerData 是全部玩家，无法确定哪个是我
        var script = CatanProbe.ProbeScript;

        Assert.Contains("不要", script);
        Assert.DoesNotContain("var myIdx = (typeof gameView.position", script);
    }

    [Fact]
    public void ProbeFindsFiberByScanningElements()
    {
        // 第一个 button 不一定挂得上 fiber，要遍历找
        var script = CatanProbe.ProbeScript;

        Assert.Contains("__reactFiber", script);
        Assert.Contains("querySelectorAll('button, div, svg')", script);
    }
}
