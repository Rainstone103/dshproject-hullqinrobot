using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「AI 太弱智」的两个根因回归测试。
///
/// 现场故障：第 113 回合，手牌 20 / 23 张，两边每 2 秒「摸一张牌」，
/// 满屏「已摸一张牌」，牌堆空了还在点，游戏原地不动。
///
/// 根因一：破冰状态判断写错，导致接牌功能整体失效。
///   原来 hasBrokenIce = 没有「未破冰」 && 有「已摸 N 张牌」。
///   破冰之后页面**不再显示「已摸 N 张牌」**，于是永远判成未破冰，
///   FindAttachOptions 一进门就 return 空列表 —— 手里有 8红 能接
///   场上 9红 10红 11红 也接不上，只能一直摸牌。
///
/// 根因二：牌堆空了以后「摸一张牌」按钮仍然可点，
///   点了只弹「牌堆已经空了，无法摸牌」，回合不推进。
/// </summary>
public class LmBrokenIceRegressionTests
{
    [Fact]
    public void BrokenIceDoesNotDependOnDrawnText()
    {
        var js = LmProbe.ProbeScript;

        // 不能再把「已摸 N 张牌」当成破冰的判据
        Assert.DoesNotContain(@"indexOf('未破冰') < 0 && /已摸", js);

        // 破冰应该看桌面上有没有牌
        Assert.Contains("hasBrokenIce", js);
        Assert.Contains("boardGroups.length > 0", js);
    }

    [Fact]
    public void ProbeReportsDeckEmpty()
    {
        var js = LmProbe.ProbeScript;

        Assert.Contains("牌堆已经空了", js);
        Assert.Contains("deckEmpty", js);
    }

    [Fact]
    public void BrokenIceEnablesAttaching()
    {
        // 这是现场那个局面：手里有 8红，场上有 9红 10红 11红。
        // 破冰之后必须能接上去，而不是摸牌。
        var snap = new LmSnapshot
        {
            RoomId = "lm",
            Phase = "Playing",
            MyTurn = true,
            HasBrokenIce = true
        };

        snap.Hand.Add(Tile(8, LmColor.Red));
        snap.Hand.Add(Tile(1, LmColor.Black));
        snap.Hand.Add(Tile(5, LmColor.Blue));

        snap.Board.Add(Group(0, 10,
            Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red)));

        var attach = LmRules.FindAttachOptions(snap);

        // 8红 应该能接到 9红 前面
        // 注意：9红 在 x=20，左边 x=10 还空着，8红 放得下
        Assert.Contains(attach, x =>
            x.Tile.Num == 8 && x.Tile.Color == LmColor.Red && x.AtEnd == false);

        var plan = LmRules.PlanPlay(snap);
        Assert.NotEmpty(plan);
    }

    [Fact]
    public void NotBrokenIceCannotAttach()
    {
        // 没破冰时不许接牌，这是规则
        var snap = new LmSnapshot { RoomId = "lm", Phase = "Playing", HasBrokenIce = false };
        snap.Hand.Add(Tile(8, LmColor.Red));
        snap.Board.Add(Group(0, 10,
            Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red)));

        Assert.Empty(LmRules.FindAttachOptions(snap));
    }

    [Fact]
    public void DeckEmptyIsCarriedOnSnapshot()
    {
        var snap = new LmSnapshot { DeckEmpty = true };

        Assert.True(snap.DeckEmpty);
    }

    // ---------- 辅助 ----------

    private static LmTile Tile(int n, LmColor c) => new()
    {
        Num = n,
        Color = c,
        Label = n.ToString(),
        WildKind = LmWildKind.None
    };

    private static LmBoardGroup Group(int idx, int y, params LmTile[] tiles)
    {
        var g = new LmBoardGroup { Index = idx, Y = y };
        for (var i = 0; i < tiles.Length; i++)
        {
            // 从 x=20 起排，左边留一格 —— 接牌才放得下（棋盘最左是 x=10）
            tiles[i].X = 20 + i * 10;
            tiles[i].Y = y;
            g.Tiles.Add(tiles[i]);
        }
        return g;
    }
}
