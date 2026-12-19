using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 拉密规则引擎测试。
///
/// 规则要点（决定这些用例）：
///   · 顺组：≥3 张、同色、连续；1 只能接 2
///   · 群组：3~4 张、同数字、颜色互异
///   · 百搭可代替任意牌
///   · 破冰：首次出牌合计 ≥30 分，只能用自己手牌
///   · 先出完手牌者胜
/// </summary>
public class LmRulesTests
{
    // ---------- 顺组 ----------

    [Fact]
    public void ValidRunIsAccepted()
    {
        var tiles = new[] { T(3, LmColor.Red), T(4, LmColor.Red), T(5, LmColor.Red) };
        Assert.True(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void RunWithGapIsRejected()
    {
        // 3,4,6 不连续
        var tiles = new[] { T(3, LmColor.Red), T(4, LmColor.Red), T(6, LmColor.Red) };
        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("不连续", why);
    }

    [Fact]
    public void RunWithMixedColorsIsRejected()
    {
        var tiles = new[] { T(3, LmColor.Red), T(4, LmColor.Blue), T(5, LmColor.Red) };
        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void RunCannotWrapFrom13To1()
    {
        // 12,13,1 不是顺组
        var tiles = new[] { T(12, LmColor.Red), T(13, LmColor.Red), T(1, LmColor.Red) };
        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void TwoTilesAreNotEnough()
    {
        var tiles = new[] { T(3, LmColor.Red), T(4, LmColor.Red) };
        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("至少", why);
    }

    // ---------- 群组 ----------

    [Fact]
    public void ValidSetIsAccepted()
    {
        var tiles = new[] { T(7, LmColor.Red), T(7, LmColor.Blue), T(7, LmColor.Black) };
        Assert.True(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void SetWithDuplicateColorIsRejected()
    {
        var tiles = new[] { T(7, LmColor.Red), T(7, LmColor.Red), T(7, LmColor.Blue) };
        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("颜色重复", why);
    }

    [Fact]
    public void SetOfFourIsAccepted()
    {
        var tiles = new[]
        {
            T(7, LmColor.Red), T(7, LmColor.Blue),
            T(7, LmColor.Black), T(7, LmColor.Orange)
        };
        Assert.True(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void SetOfFiveIsRejected()
    {
        // 只有 4 种颜色，5 张同数字不可能
        var tiles = new[]
        {
            T(7, LmColor.Red), T(7, LmColor.Blue),
            T(7, LmColor.Black), T(7, LmColor.Orange),
            T(7, LmColor.Red)
        };
        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    // ---------- 百搭 ----------

    [Fact]
    public void WildFillsRunGap()
    {
        // 3,4,百搭 → 3,4,5
        var tiles = new[] { T(3, LmColor.Red), T(4, LmColor.Red), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void WildFillsSetGap()
    {
        // 7红,7蓝,百搭 → 三色群组
        var tiles = new[] { T(7, LmColor.Red), T(7, LmColor.Blue), W() };
        Assert.True(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void TooManyWildsIsRejected()
    {
        // 3红,百搭,百搭 → 缺 2 个位置但跨度过大，实际是 3,_,_
        // 跨度 3（3..5）需要 2 张百搭，这是合法的
        // 但 3,_,_ 跨到 5 需要确定，这里用 3 和 10 测试不可能
        var tiles = new[] { T(3, LmColor.Red), W(), W(), W() };
        // 3 + 3 百搭 = 4 张，跨度 4（3..6）缺 3 个，刚好合法
        // 所以这个用例改为「全是百搭」
        var allWild = new[] { W(), W(), W() };
        Assert.False(LmRules.IsValidGroup(allWild, out var why));
        Assert.Contains("百搭", why);
    }

    // ---------- 破冰 ----------

    [Fact]
    public void BreakIceNeedsThirtyPoints()
    {
        // 一组 10,11,12 红 = 33 分 → 可以破冰
        var snap = NewSnap(hasBrokenIce: false);
        snap.Hand.Add(T(10, LmColor.Red));
        snap.Hand.Add(T(11, LmColor.Red));
        snap.Hand.Add(T(12, LmColor.Red));

        var play = LmRules.FindBestPlay(snap);

        Assert.NotEmpty(play);
        Assert.True(play.Sum(LmRules.Score) >= LmRules.BreakIceThreshold);
    }

    [Fact]
    public void CannotBreakIceBelowThirty()
    {
        // 1,2,3 红 = 6 分，凑不够 30
        var snap = NewSnap(hasBrokenIce: false);
        snap.Hand.Add(T(1, LmColor.Red));
        snap.Hand.Add(T(2, LmColor.Red));
        snap.Hand.Add(T(3, LmColor.Red));

        var play = LmRules.FindBestPlay(snap);

        Assert.Empty(play);   // 破不了冰 → 应该摸牌
    }

    [Fact]
    public void BreakIceCanUseMultipleGroups()
    {
        // 两组各 15 分左右，合计 ≥ 30
        var snap = NewSnap(hasBrokenIce: false);
        // 5,6,7 红 = 18
        snap.Hand.Add(T(5, LmColor.Red));
        snap.Hand.Add(T(6, LmColor.Red));
        snap.Hand.Add(T(7, LmColor.Red));
        // 4,5,6 蓝 = 15
        snap.Hand.Add(T(4, LmColor.Blue));
        snap.Hand.Add(T(5, LmColor.Blue));
        snap.Hand.Add(T(6, LmColor.Blue));

        var play = LmRules.FindBestPlay(snap);

        Assert.NotEmpty(play);
        Assert.True(play.Sum(LmRules.Score) >= LmRules.BreakIceThreshold);
    }

    // ---------- 破冰后 ----------

    [Fact]
    public void AfterBreakIcePlaysMostTiles()
    {
        // 已破冰：应该尽量多出，不管分数
        var snap = NewSnap(hasBrokenIce: true);
        snap.Hand.Add(T(1, LmColor.Red));
        snap.Hand.Add(T(2, LmColor.Red));
        snap.Hand.Add(T(3, LmColor.Red));

        var play = LmRules.FindBestPlay(snap);

        Assert.NotEmpty(play);
        Assert.Equal(3, play.Sum(g => g.Count));
    }

    [Fact]
    public void AfterBreakIceNoMinimumScore()
    {
        // 已破冰：1,2,3 = 6 分也能出
        var snap = NewSnap(hasBrokenIce: true);
        snap.Hand.Add(T(1, LmColor.Black));
        snap.Hand.Add(T(2, LmColor.Black));
        snap.Hand.Add(T(3, LmColor.Black));

        var play = LmRules.FindBestPlay(snap);

        Assert.NotEmpty(play);
    }

    // ---------- 无牌可出 ----------

    [Fact]
    public void ReturnsEmptyWhenNoValidGroup()
    {
        var snap = NewSnap(hasBrokenIce: true);
        snap.Hand.Add(T(1, LmColor.Red));
        snap.Hand.Add(T(5, LmColor.Blue));
        snap.Hand.Add(T(9, LmColor.Black));

        var play = LmRules.FindBestPlay(snap);

        Assert.Empty(play);
    }

    // ---------- 接桌面 ----------

    [Fact]
    public void CanAttachToRunEnds()
    {
        var snap = NewSnap(hasBrokenIce: true);
        snap.Board.Add(new LmBoardGroup
        {
            Index = 0,
            Tiles = new List<LmTile> { T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red) }
        });
        snap.Hand.Add(T(4, LmColor.Red));   // 接前面
        snap.Hand.Add(T(8, LmColor.Red));   // 接后面

        var opts = LmRules.FindAttachOptions(snap);

        Assert.Equal(2, opts.Count);
    }

    [Fact]
    public void CannotAttachBeforeBreakIce()
    {
        var snap = NewSnap(hasBrokenIce: false);
        snap.Board.Add(new LmBoardGroup
        {
            Index = 0,
            Tiles = new List<LmTile> { T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red) }
        });
        snap.Hand.Add(T(8, LmColor.Red));

        var opts = LmRules.FindAttachOptions(snap);

        Assert.Empty(opts);   // 未破冰不能接桌面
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
        Label = "🌝",
        Wild = true
    };

    private static LmSnapshot NewSnap(bool hasBrokenIce) => new()
    {
        RoomId = "t",
        Phase = "Playing",
        MyTurn = true,
        HasBrokenIce = hasBrokenIce,
        DeckMode = "经典版（2 百搭）"
    };
}
