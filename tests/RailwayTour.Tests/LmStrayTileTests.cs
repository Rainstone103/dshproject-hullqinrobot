using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「牌掉进棋盘外空隙」的回归测试。
///
/// 现场故障：两个 Bot 全部停住不动，棋盘上只有一张 `13` 在 y=132.6。
/// 日志最后一次动作是「落点 (0,0)」然后「页面拒绝这手牌」，之后 3 分钟没动静。
///
/// 根因：拖拽失败时牌会掉进「棋盘区（≤130）与手牌区（≥140）之间的空隙」。
/// 探针原来按「y&lt;135 就算棋盘」把它当成棋盘牌，于是棋盘上多出一张
/// 孤零零的牌 —— 整盘非法，之后每一手「确认摆放」都被拒。
/// 而「清空本回合操作」清不掉它（它不在任何合法格子上）。
///
/// 修法：
///   1. 探针只把 y ≤ 130 的牌算棋盘，空隙里的单独报 strayCount
///   2. Bot 检测到散牌就先把它拖回手牌
///   3. 落点 y 夹在棋盘范围内，不再拖出界
/// </summary>
public class LmStrayTileTests
{
    [Fact]
    public void ProbeSeparatesStrayTilesFromBoard()
    {
        var js = LmProbe.ProbeScript;

        // 棋盘区只到 y=130
        Assert.Contains("t.y <= 130", js);

        // 空隙里的牌要单独统计
        Assert.Contains("strayTiles", js);
        Assert.Contains("strayCount", js);
        Assert.Contains("t.y > 130 && t.y < 140", js);
    }

    [Fact]
    public void ProbeHasRescueScript()
    {
        var js = LmScripts.RescueStrayTiles();

        Assert.Contains("散牌", js);

        // 手牌区不管
        Assert.Contains("y >= 135", js);

        // 两种散牌都要能识别：
        //   1. 掉进空隙（y > 130）
        //   2. 落在半格（onGrid 检查）
        Assert.Contains("y > 130", js);
        Assert.Contains("onGrid", js);

        // 要返回可拖拽的坐标
        Assert.Contains("sx", js);
        Assert.Contains("dx", js);
    }

    [Fact]
    public void ProbeDeclaresStrayTilesOutsideSvgBlock()
    {
        var js = LmProbe.ProbeScript;

        // ⚠ strayTiles 必须声明在 if (svg) { } 之外。
        //
        // 曾经把它写成块内的 var，返回对象在块外引用它就得到 undefined，
        // 抛 TypeError: Cannot read properties of undefined (reading 'length')。
        // 而 ProbeAsync 是 catch { return null }，异常被吞掉 ——
        // 表现成「探针返回空」，两个 Bot 都活着但一动不动，日志只有心跳。
        var declIdx = js.IndexOf("var strayTiles = [];", StringComparison.Ordinal);
        var ifSvgIdx = js.IndexOf("if (svg) {", StringComparison.Ordinal);
        var useIdx = js.IndexOf("strayCount: strayTiles.length", StringComparison.Ordinal);

        Assert.True(declIdx >= 0, "没有在函数顶部声明 strayTiles");
        Assert.True(ifSvgIdx >= 0, "找不到 if (svg) 块");
        Assert.True(useIdx >= 0, "返回对象里没用 strayCount");

        Assert.True(declIdx < ifSvgIdx,
            "strayTiles 必须声明在 if (svg) 块之前，否则块外引用会拿到 undefined");

        // 块内必须是赋值，不能再用 var（否则又遮蔽成局部变量）
        Assert.DoesNotContain("var strayTiles = all.filter", js);
        Assert.Contains("strayTiles = all.filter", js);
    }

    [Fact]
    public void SnapshotCarriesStrayCount()
    {
        var snap = new LmSnapshot { StrayCount = 2 };
        Assert.Equal(2, snap.StrayCount);
    }

    [Fact]
    public void BoardRowsStopAtOneThirty()
    {
        // 棋盘网格 path 是 m0,0h130v130h-130z
        var rows = LmRules.AllBoardRows().ToList();

        Assert.Equal(0, rows[0]);
        Assert.Equal(130, rows[^1]);
        Assert.DoesNotContain(140, rows);   // 140 是手牌区
    }

    [Fact]
    public void StrayRangeDoesNotOverlapBoardOrHand()
    {
        // 棋盘 ≤130、空隙 131~139、手牌 ≥140，三者不重叠
        var rows = LmRules.AllBoardRows().ToList();

        Assert.All(rows, y => Assert.True(y <= 130, $"y={y} 超出棋盘区"));
        Assert.DoesNotContain(rows, y => y > 130 && y < 140);
        Assert.DoesNotContain(rows, y => y >= 140);
    }
}
