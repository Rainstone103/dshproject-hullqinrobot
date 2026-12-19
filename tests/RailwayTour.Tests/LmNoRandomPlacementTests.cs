using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「开始瞎放牌」的回归测试。
///
/// 现场截图：棋盘上散着孤零零的 `7`、`12`、`9`、`4`，用户原话「开始瞎放牌了」。
///
/// 根因：接牌接不上时（左边或右边没位置），代码走了
/// 「换个新位置放」的分支 —— 把这一组牌丢到棋盘任意空地上。
/// 但接牌的语义是「接到那一组上」，换个地方放就变成孤立单张，
/// 页面直接判非法，而且会一直留在棋盘上污染整盘。
///
/// 正确行为：接不上就跳过这一组，绝不乱放。
/// </summary>
public class LmNoRandomPlacementTests
{
    [Fact]
    public void AttachToRunAtLeftEdge_HasNoRoomOnLeft()
    {
        // 组从 x=10 开始（棋盘最左），接组头没地方放
        var snap = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        snap.Board.Add(Group(0, 10, 10,
            Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red)));
        snap.Hand.Add(Tile(8, LmColor.Red));

        // 8红 接不到 9红 前面（x=0 不存在）
        var attach = LmRules.FindAttachOptions(snap);

        Assert.DoesNotContain(attach, x =>
            x.Tile.Num == 8 && x.AtEnd == false);
    }

    [Fact]
    public void AttachToRunAtRightEdge_HasNoRoomOnRight()
    {
        // 组到 x=120 结束（棋盘最右），接组尾没地方放
        var snap = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        snap.Board.Add(Group(0, 10, 100,
            Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red)));
        snap.Hand.Add(Tile(12, LmColor.Red));

        var attach = LmRules.FindAttachOptions(snap);

        // x=100,110,120 → 接 12 要到 x=130，超出棋盘
        Assert.DoesNotContain(attach, x =>
            x.Tile.Num == 12 && x.AtEnd == true);
    }

    [Fact]
    public void AttachStillWorksWhenThereIsRoom()
    {
        // 对照组：中间位置应该能正常接
        var snap = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        snap.Board.Add(Group(0, 10, 40,
            Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red)));
        snap.Hand.Add(Tile(8, LmColor.Red));
        snap.Hand.Add(Tile(12, LmColor.Red));

        var attach = LmRules.FindAttachOptions(snap);

        Assert.Contains(attach, x => x.Tile.Num == 8 && x.AtEnd == false);
        Assert.Contains(attach, x => x.Tile.Num == 12 && x.AtEnd == true);
    }

    [Fact]
    public void PlanNeverContainsIsolatedSingleTileAsNewGroup()
    {
        // 关键不变量：新牌组必须是合法牌组。
        // 单张牌单独摆到空地上 → 非法，绝不能出现在方案里。
        var snap = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };

        // 手里凑不成任何组，全是单张
        snap.Hand.Add(Tile(1, LmColor.Red));
        snap.Hand.Add(Tile(5, LmColor.Blue));
        snap.Hand.Add(Tile(9, LmColor.Black));
        snap.Hand.Add(Tile(13, LmColor.Orange));

        var plan = LmRules.PlanPlay(snap);

        foreach (var pg in plan)
        {
            if (pg.AttachTo != null) continue;   // 接牌另算
            Assert.True(pg.Tiles.Count >= 3,
                $"方案里出现了只有 {pg.Tiles.Count} 张的新牌组："
                + string.Join(" ", pg.Tiles.Select(t => t.Label)));
        }
    }

    // ---------- 辅助 ----------

    private static LmTile Tile(int n, LmColor c) => new()
    {
        Num = n,
        Color = c,
        Label = n.ToString(),
        WildKind = LmWildKind.None
    };

    private static LmBoardGroup Group(int idx, int y, int startX, params LmTile[] tiles)
    {
        var g = new LmBoardGroup { Index = idx, Y = y };
        for (var i = 0; i < tiles.Length; i++)
        {
            tiles[i].X = startX + i * 10;
            tiles[i].Y = y;
            g.Tiles.Add(tiles[i]);
        }
        return g;
    }
}
