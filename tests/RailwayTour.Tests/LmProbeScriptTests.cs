using RailwayTour.Core.Automation;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 拉密探测脚本的静态检查。
///
/// 这块出过一个非常隐蔽的 bug：board.tiles 里漏了 y 字段，
/// 导致每张棋盘牌的 Y 都是 0。后果不是报错，而是「找空位」算错 ——
/// Bot 以为 (10,10) 空着，把新牌摞到已有的牌上，
/// 页面判定落点无效、牌弹回来，表现是「怎么拖都拖不上去」。
///
/// 这类「字段漏序列化」的问题单元测试很难从行为上抓到，
/// 所以直接对脚本文本做断言。
/// </summary>
public class LmProbeScriptTests
{
    [Fact]
    public void ProbeScriptEmbedsBoardTileY()
    {
        var js = LmProbe.ProbeScript;

        Assert.False(string.IsNullOrWhiteSpace(js));

        // 棋盘牌的序列化必须同时带 x 和 y
        Assert.Contains("board: boardGroups.map", js);

        var boardSection = ExtractSection(js, "board: boardGroups.map", "seats:");
        Assert.Contains("x: t.x", boardSection);
        Assert.Contains("y: t.y", boardSection);
    }

    [Fact]
    public void ProbeScriptEmbedsHandTileCoordinates()
    {
        var js = LmProbe.ProbeScript;

        var handSection = ExtractSection(js, "hand: handTiles.map", "board: boardGroups.map");
        Assert.Contains("x: t.x", handSection);
        Assert.Contains("y: t.y", handSection);
    }

    [Fact]
    public void ProbeScriptDetectsTurnByDrawButton()
    {
        // myTurn 靠「摸一张牌」按钮的禁用态判断。
        // 不能用 ⏰️ —— 那是计时图标，多个座位都会显示。
        var js = LmProbe.ProbeScript;

        Assert.Contains("cursor-not-allowed", js);
        Assert.Contains("aria-disabled", js);
    }

    [Fact]
    public void ProbeScriptReportsDeckMode()
    {
        // 版本必须读「选中」的那个 radio，
        // 不能按文字找 —— 两个版本名在页面上同时存在。
        var js = LmProbe.ProbeScript;

        Assert.Contains("deckMode", js);
        Assert.Contains("checked", js);
    }

    [Fact]
    public void ProbeScriptDistinguishesFourWildKinds()
    {
        // 豪华版四种百搭规则完全不同，必须分开识别：
        //   🌝 传统、⏩ 双重、🌓 变色、🪞 镜像
        // 混成一类会算出非法牌组（现场 5 6 7 8 10 11 🪞 🪞 被红框拒绝）。
        var js = LmProbe.ProbeScript;

        Assert.Contains("wildKind", js);
        Assert.Contains("mirror", js);
        Assert.Contains("double", js);
        Assert.Contains("colorChange", js);

        // 四个图标本身都要在脚本里（注意 🪞 是代理对，不能用单 char 比较）
        Assert.Contains("🪞", js);
        Assert.Contains("⏩", js);
        Assert.Contains("🌓", js);
        Assert.Contains("🌝", js);
    }

    [Fact]
    public void ProbeScriptSerializesWildKindForBothHandAndBoard()
    {
        // 手牌和棋盘的牌都要带上 wildKind，
        // 漏掉的话 C# 侧会全部退化成「传统百搭」。
        var js = LmProbe.ProbeScript;

        var handSection = ExtractSection(js, "hand: handTiles.map", "board: boardGroups.map");
        Assert.Contains("wildKind: t.wildKind", handSection);

        var boardSection = ExtractSection(js, "board: boardGroups.map", "seats:");
        Assert.Contains("wildKind: t.wildKind", boardSection);
    }

    /// <summary>截取 [startMarker, endMarker) 之间的脚本片段。</summary>
    private static string ExtractSection(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"脚本里找不到 {startMarker}");

        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        if (end < 0) end = text.Length;

        return text[start..end];
    }
}
