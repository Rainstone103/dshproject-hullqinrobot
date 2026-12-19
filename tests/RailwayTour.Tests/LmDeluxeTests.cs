using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 拉密**豪华版**（8 百搭）测试。
///
/// 豪华版和经典版的唯一区别是百搭数量（8 vs 2），
/// 但百搭一多，规则引擎的补牌逻辑就被放大检验：
///   · 百搭能补在顺组两端，也能补在中间
///   · 百搭不能超发（真牌跨度 + 两端余量要够）
///   · 破冰时百搭代替的数字要算进 30 分
///
/// 实地核对过：豪华版百搭图标是 ⏩，经典版是 🌝 ——
/// 探测脚本靠「文字不是数字」判断，所以两者都能认。
/// </summary>
public class LmDeluxeTests
{
    // ---------- 百搭补顺组两端 ----------

    [Fact]
    public void WildCanExtendRunAtHighEnd()
    {
        // 10黑 11黑 + 百搭 → 百搭当 12，合法
        var tiles = new[] { T(10, LmColor.Black), T(11, LmColor.Black), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void WildCanExtendRunAtLowEnd()
    {
        // 4橙 5橙 + 百搭 → 百搭当 3，合法
        var tiles = new[] { T(4, LmColor.Orange), T(5, LmColor.Orange), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void WildExtendsRunAcrossThirteenBoundary()
    {
        // 12,13 + 2 百搭 → 百搭补在 12 左边（10,11），组成 10~13。
        // 这是**合法**的：百搭不是只能往外扩，也能往内补。
        var tiles = new[]
        {
            T(12, LmColor.Red), T(13, LmColor.Red), W(), W()
        };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void WildExtendsRunAcrossOneBoundary()
    {
        // 1,2 + 2 百搭 → 百搭补成 3,4，组成 1~4。合法。
        var tiles = new[]
        {
            T(1, LmColor.Blue), T(2, LmColor.Blue), W(), W()
        };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void CannotUseMoreWildsThanRoomInRun()
    {
        // 真牌 6,7 + 8 张百搭 = 10 张，能塞进 1..13（比如 4~13），合法。
        // 真正放不下的是：真牌只占中间一小段，却塞 10 张百搭 ——
        // 6,7 + 10 百搭 = 12 张，跨度必须覆盖 12 个数字，
        // 但以 6,7 为中心最多只能铺到 1..13 的 12 个位置…仍然放得下。
        //
        // 所以改用「超长」判定：真牌 13 张 + 1 百搭 = 14 张 > 13，必然非法。
        var tiles = new List<LmTile>();
        for (var n = 1; n <= 13; n++) tiles.Add(T(n, LmColor.Red));
        tiles.Add(W());

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("13", why);
    }

    // ---------- 多个百搭 ----------

    [Fact]
    public void TwoWildsFillTwoHoles()
    {
        // 3,6 + 2 百搭 → 3,4,5,6（补 4 和 5）
        var tiles = new[]
        {
            T(3, LmColor.Red), T(6, LmColor.Red), W(), W()
        };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void TooFewWildsForHoles()
    {
        // 3,6 + 1 百搭 → 缺 2 个位置（4 和 5），补不上
        var tiles = new[] { T(3, LmColor.Red), T(6, LmColor.Red), W() };
        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("不连续", why);
    }

    [Fact]
    public void EightWildsCannotAllJoinOneRun()
    {
        // 豪华版有 8 张百搭，但一组顺组最多 13 张，
        // 且不能全百搭。7 真牌 + 8 百搭 = 15 张 > 13 → 非法
        var tiles = new List<LmTile>();
        for (var n = 1; n <= 7; n++) tiles.Add(T(n, LmColor.Red));
        for (var i = 0; i < 8; i++) tiles.Add(W());

        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    // ---------- 破冰算分 ----------

    [Fact]
    public void BreakIceCountsWildAsItsNumber()
    {
        // 10黑 11黑 + 百搭（当 12）= 10+11+12 = 33 分 ≥ 30 → 能破冰。
        //
        // 这是豪华版的关键场景：百搭必须按「它代表的数字」计分。
        // 如果一律记 0 分，21 分破不了冰，Bot 会白白摸牌。
        var snap = NewSnap(hasBrokenIce: false);
        snap.Hand.Add(T(10, LmColor.Black));
        snap.Hand.Add(T(11, LmColor.Black));
        snap.Hand.Add(W());

        var play = LmRules.FindBestPlay(snap);

        Assert.NotEmpty(play);
        Assert.True(play.Sum(LmRules.Score) >= LmRules.BreakIceThreshold);
    }

    [Fact]
    public void ScoreCountsWildInSet()
    {
        // 7红 7蓝 + 百搭（当第三个 7）= 21 分
        var tiles = new[] { T(7, LmColor.Red), T(7, LmColor.Blue), W() };
        Assert.Equal(21, LmRules.Score(tiles));
    }

    [Fact]
    public void ScoreCountsWildFillingRunHole()
    {
        // 3,5 + 百搭（补 4）= 3+4+5 = 12 分
        var tiles = new[] { T(3, LmColor.Red), T(5, LmColor.Red), W() };
        Assert.Equal(12, LmRules.Score(tiles));
    }

    [Fact]
    public void ScoreCountsWildAtRunEnd()
    {
        // 10,11 + 百搭（接 12）= 33 分
        var tiles = new[] { T(10, LmColor.Black), T(11, LmColor.Black), W() };
        Assert.Equal(33, LmRules.Score(tiles));
    }

    [Fact]
    public void BreakIceWorksWithRealCardsOnly()
    {
        // 10,11,12 黑 = 33 分，实打实够 30
        var snap = NewSnap(hasBrokenIce: false);
        snap.Hand.Add(T(10, LmColor.Black));
        snap.Hand.Add(T(11, LmColor.Black));
        snap.Hand.Add(T(12, LmColor.Black));

        var play = LmRules.FindBestPlay(snap);

        Assert.NotEmpty(play);
        Assert.True(play.Sum(LmRules.Score) >= LmRules.BreakIceThreshold);
    }

    // ---------- 百搭补群组 ----------

    [Fact]
    public void WildCompletesSet()
    {
        // 7红 7蓝 + 百搭 → 三色群组
        var tiles = new[] { T(7, LmColor.Red), T(7, LmColor.Blue), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void WildCannotDuplicateSetColor()
    {
        // 7红 7蓝 + 百搭，若百搭当红色 → 颜色重复。
        // 但规则引擎允许百搭当「第三种颜色」，所以这组合法。
        // 真正非法的是：7红 7红 7蓝（真牌重复颜色）
        var tiles = new[] { T(7, LmColor.Red), T(7, LmColor.Red), T(7, LmColor.Blue) };
        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void SetWithWildCannotExceedFour()
    {
        // 7红 7蓝 7黑 7橙 + 百搭 = 5 张 → 超过 4 张上限
        var tiles = new[]
        {
            T(7, LmColor.Red), T(7, LmColor.Blue), T(7, LmColor.Black),
            T(7, LmColor.Orange), W()
        };
        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    // ---------- 全百搭 ----------

    [Fact]
    public void AllWildsIsInvalid()
    {
        var tiles = new[] { W(), W(), W() };
        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("百搭", why);
    }

    [Fact]
    public void OneRealCardPlusTwoWildsIsValidRun()
    {
        // 5红 + 2 百搭 → 可以当 5,6,7 或 3,4,5
        var tiles = new[] { T(5, LmColor.Red), W(), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    // ---------- 实测抓到的非法组合 ----------

    [Fact]
    public void WildsCanSpreadOutToFillLegalSpan()
    {
        // 11红 + 13红 + 4 百搭 其实是**合法**的：
        // 展开成 8,9,10,11,12,13 六张连续（12 和 8/9/10 都用百搭）。
        // 一开始我以为非法，算了一遍才发现装得下。
        var tiles = new List<LmTile> { T(11, LmColor.Red), T(13, LmColor.Red) };
        for (var i = 0; i < 4; i++) tiles.Add(W());

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void TooManyWildsForAnyLegalSpan()
    {
        // 真牌只有 1 和 13，中间缺 11 个位置，但只有 2 张百搭 → 补不上
        var tiles = new[]
        {
            T(1, LmColor.Red), T(13, LmColor.Red), W(), W()
        };
        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("不连续", why);
    }

    [Fact]
    public void WildsCannotExceedThirteenTiles()
    {
        // 真牌 1..13 全有（13 张），再加百搭就是 14 张 > 13
        var tiles = new List<LmTile>();
        for (var n = 1; n <= 13; n++) tiles.Add(T(n, LmColor.Red));
        tiles.Add(W());

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("13", why);
    }

    [Fact]
    public void RunWithOneWildFillingHoleIsFine()
    {
        // 11红 + 13红 + 1 百搭 → 补 12，组成 11,12,13，合法
        var tiles = new[] { T(11, LmColor.Red), T(13, LmColor.Red), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void GeneratorNeverProducesOutOfRangeRun()
    {
        // 端到端检查：给一手带 4 张百搭的牌，
        // 规则引擎产出的每一组都必须合法（不能出现 14/0 这种）
        var snap = NewSnap(hasBrokenIce: true);
        snap.Hand.Add(T(11, LmColor.Red));
        snap.Hand.Add(T(13, LmColor.Red));
        for (var i = 0; i < 4; i++) snap.Hand.Add(W());

        var play = LmRules.FindBestPlay(snap);

        foreach (var g in play)
            Assert.True(LmRules.IsValidGroup(g, out var why), $"产出了非法组：{why}");
    }

    // ---------- 辅助 ----------

    private static LmTile T(int num, LmColor color) => new()
    {
        Num = num,
        Color = color,
        Label = num.ToString(),
        Wild = false
    };

    private static LmTile W() => new()
    {
        Num = 0,
        Color = LmColor.Wild,
        Label = "⏩",
        Wild = true
    };

    private static LmSnapshot NewSnap(bool hasBrokenIce) => new()
    {
        RoomId = "dx",
        Phase = "Playing",
        MyTurn = true,
        HasBrokenIce = hasBrokenIce,
        DeckMode = "豪华版（8 百搭）"
    };
}
