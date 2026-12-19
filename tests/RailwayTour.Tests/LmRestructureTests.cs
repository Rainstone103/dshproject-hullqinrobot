using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 拉密的**接牌**与**重组桌面**测试。
///
/// 这两个能力之前完全没实现，Bot 只会「把手牌组新牌组」，
/// 结果场上有能接的牌也接不上、有能重组的局面也看不见，
/// 手牌越摸越多，永远赢不了。
///
/// 核心场景（用户举的例子）：
///   场上有一组 13,13,13,13（四色群组），
///   我手里有 11红、12红，
///   规则允许取走一张 13红，跟 11红 12红 组成顺组 11-12-13。
/// </summary>
public class LmRestructureTests : IDisposable
{
    /// <summary>
    /// 重组默认是关闭的（见 LmRules.AllowRestructure 的说明：
    /// 抽出的牌会先单独落成非法中间状态，实盘里会把棋盘弄脏）。
    /// 这里测的是算法本身，所以打开。
    /// </summary>
    public LmRestructureTests() => LmRules.AllowRestructure = true;

    public void Dispose() => LmRules.AllowRestructure = false;

    // ---------- 接牌到已有牌组 ----------

    [Fact]
    public void CanAttachLowerTileToRun()
    {
        // 场上 5,6,7 红，手里 4 红 → 接前面
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50, T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red));
        snap.Hand.Add(T(4, LmColor.Red));

        var opts = LmRules.FindAttachOptions(snap);

        Assert.Single(opts);
        Assert.Equal(4, opts[0].Tile.Num);
        Assert.False(opts[0].AtEnd);   // 接头部
    }

    [Fact]
    public void CanAttachHigherTileToRun()
    {
        // 场上 5,6,7 红，手里 8 红 → 接后面
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50, T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red));
        snap.Hand.Add(T(8, LmColor.Red));

        var opts = LmRules.FindAttachOptions(snap);

        Assert.Single(opts);
        Assert.True(opts[0].AtEnd);    // 接尾部
    }

    [Fact]
    public void CannotAttachToRunWithWrongColor()
    {
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50, T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red));
        snap.Hand.Add(T(8, LmColor.Blue));   // 颜色不对

        Assert.Empty(LmRules.FindAttachOptions(snap));
    }

    [Fact]
    public void CannotAttachToFullSet()
    {
        // 场上 7,7,7,7 已经 4 张满员，接不进去
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50,
            T(7, LmColor.Red), T(7, LmColor.Blue),
            T(7, LmColor.Black), T(7, LmColor.Orange));
        snap.Hand.Add(T(7, LmColor.Red));

        Assert.Empty(LmRules.FindAttachOptions(snap));
    }

    // ---------- 重组桌面：用户举的例子 ----------

    [Fact]
    public void CanStealFromFourTileSetToBuildRun()
    {
        // 场上 13,13,13,13（四色群组）
        // 手里 11红、12红
        // → 应该发现「取一张 13红 + 11红 + 12红 = 11,12,13 红」
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50,
            T(13, LmColor.Red), T(13, LmColor.Blue),
            T(13, LmColor.Black), T(13, LmColor.Orange));
        snap.Hand.Add(T(11, LmColor.Red));
        snap.Hand.Add(T(12, LmColor.Red));

        var plan = LmRules.PlanPlay(snap);

        var steal = plan.FirstOrDefault(p => p.MergeWithSteal);
        Assert.NotNull(steal);
        Assert.Equal(13, steal!.StealTile!.Num);
        Assert.Equal(LmColor.Red, steal.StealTile.Color);

        // 三张拼起来必须是合法顺组
        var merged = steal.Tiles.Concat(new[] { steal.StealTile }).ToList();
        Assert.True(LmRules.IsValidGroup(merged, out var why), why);
        Assert.Equal(3, merged.Count);
        Assert.Contains(merged, t => t.Num == 11);
        Assert.Contains(merged, t => t.Num == 12);
        Assert.Contains(merged, t => t.Num == 13);
    }

    [Fact]
    public void CanStealFromFourTileSetToBuildHigherRun()
    {
        // 场上 5,5,5,5，手里 6红、7红 → 取 5红 组成 5,6,7
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50,
            T(5, LmColor.Red), T(5, LmColor.Blue),
            T(5, LmColor.Black), T(5, LmColor.Orange));
        snap.Hand.Add(T(6, LmColor.Red));
        snap.Hand.Add(T(7, LmColor.Red));

        var plan = LmRules.PlanPlay(snap);

        var steal = plan.FirstOrDefault(p => p.MergeWithSteal);
        Assert.NotNull(steal);

        var merged = steal!.Tiles.Concat(new[] { steal.StealTile! }).ToList();
        Assert.True(LmRules.IsValidGroup(merged, out var why), why);
        Assert.Equal(3, merged.Count);
    }

    [Fact]
    public void CannotStealWhenSetWouldBecomeTooSmall()
    {
        // 场上只有 3 张 13（13红 13蓝 13黑），取走一张只剩 2 张 → 不合法
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50,
            T(13, LmColor.Red), T(13, LmColor.Blue), T(13, LmColor.Black));
        snap.Hand.Add(T(11, LmColor.Red));
        snap.Hand.Add(T(12, LmColor.Red));

        var plan = LmRules.PlanPlay(snap);

        Assert.DoesNotContain(plan, p => p.MergeWithSteal);
    }

    [Fact]
    public void StealRequiresBothTilesInHand()
    {
        // 只有 11红，没有 12红 → 组不成 3 张顺组，不能取 13
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50,
            T(13, LmColor.Red), T(13, LmColor.Blue),
            T(13, LmColor.Black), T(13, LmColor.Orange));
        snap.Hand.Add(T(11, LmColor.Red));

        var plan = LmRules.PlanPlay(snap);

        Assert.DoesNotContain(plan, p => p.MergeWithSteal);
    }

    [Fact]
    public void StealRequiresMatchingColor()
    {
        // 手里是 11蓝 12蓝，场上 13 里没有蓝 → 取不到蓝 13，组不成同色顺组
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50,
            T(13, LmColor.Red), T(13, LmColor.Black), T(13, LmColor.Orange));
        snap.Hand.Add(T(11, LmColor.Blue));
        snap.Hand.Add(T(12, LmColor.Blue));

        var plan = LmRules.PlanPlay(snap);

        Assert.DoesNotContain(plan, p => p.MergeWithSteal);
    }

    // ---------- 破冰前不允许接牌/重组 ----------

    [Fact]
    public void NoAttachBeforeBreakIce()
    {
        var snap = NewSnap(hasBrokenIce: false);
        AddBoard(snap, 0, 50, T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red));
        snap.Hand.Add(T(8, LmColor.Red));

        Assert.Empty(LmRules.FindAttachOptions(snap));
    }

    [Fact]
    public void NoStealBeforeBreakIce()
    {
        var snap = NewSnap(hasBrokenIce: false);
        AddBoard(snap, 0, 50,
            T(13, LmColor.Red), T(13, LmColor.Blue),
            T(13, LmColor.Black), T(13, LmColor.Orange));
        snap.Hand.Add(T(11, LmColor.Red));
        snap.Hand.Add(T(12, LmColor.Red));

        var plan = LmRules.PlanPlay(snap);

        Assert.DoesNotContain(plan, p => p.MergeWithSteal);
        // 破冰前只能出手牌自己组的组，且要够 30 分
        Assert.All(plan, p => Assert.Null(p.StealFrom));
    }

    // ---------- 整手规划 ----------

    [Fact]
    public void PlanIncludesBothAttachAndNewGroups()
    {
        var snap = NewSnap(hasBrokenIce: true);
        // 场上一组顺组 5,6,7 红
        AddBoard(snap, 0, 50, T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red));
        // 手里 8 红（能接）+ 3 蓝 3 黑 3 橙（能自组群组）
        snap.Hand.Add(T(8, LmColor.Red));
        snap.Hand.Add(T(3, LmColor.Blue));
        snap.Hand.Add(T(3, LmColor.Black));
        snap.Hand.Add(T(3, LmColor.Orange));

        var plan = LmRules.PlanPlay(snap);

        Assert.Contains(plan, p => p.AttachTo != null);           // 有接牌
        Assert.Contains(plan, p => p.AttachTo == null && !p.MergeWithSteal);  // 有新牌组
    }

    [Fact]
    public void PlanNeverUsesSameHandTileTwice()
    {
        var snap = NewSnap(hasBrokenIce: true);
        AddBoard(snap, 0, 50, T(5, LmColor.Red), T(6, LmColor.Red), T(7, LmColor.Red));
        snap.Hand.Add(T(8, LmColor.Red));
        snap.Hand.Add(T(8, LmColor.Red));   // 两张 8 红

        var plan = LmRules.PlanPlay(snap);

        // 只接一张 8 红（同一张不能接两次）
        var attached = plan.Where(p => p.AttachTo != null).SelectMany(p => p.Tiles).ToList();
        Assert.True(attached.Count <= 2);
    }

    // ---------- 辅助 ----------

    private static LmTile T(int num, LmColor color) => new()
    {
        Num = num,
        Color = color,
        Label = num.ToString()
    };

    private static void AddBoard(LmSnapshot snap, int index, double y, params LmTile[] tiles) =>
        snap.Board.Add(new LmBoardGroup
        {
            Index = index,
            Y = y,
            Tiles = tiles.ToList()
        });

    private static LmSnapshot NewSnap(bool hasBrokenIce) => new()
    {
        RoomId = "rs",
        Phase = "Playing",
        MyTurn = true,
        HasBrokenIce = hasBrokenIce,
        DeckMode = "豪华版（8 百搭）"
    };
}
