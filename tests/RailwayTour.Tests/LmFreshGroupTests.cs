using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「接牌拿旧坐标去拖」的回归测试。
///
/// 现场故障：14 次接牌被页面拒绝，同一方案反复重试。
/// 日志全是「出牌 [接牌 12黑] + [接牌 10橙] ...」紧跟着
/// 「⚠ 页面拒绝这手牌：操作失败，请确保场上所有卡牌均为绿色的牌组」。
///
/// 根因：算方案时记下的组坐标（X/Y）会过期。
/// 别的组接了牌、组内加了百搭，页面都会重排；
/// 拿旧坐标去接牌，落点就是错的。
///
/// 修法：执行前在最新棋盘上按**牌面内容**重新找回那一组。
/// </summary>
public class LmFreshGroupTests
{
    [Fact]
    public void FindsGroupEvenAfterBoardShifted()
    {
        // 算方案时那一组在 x=10，但棋盘已经重排到 x=50
        var wanted = Group(0, 10, Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red));

        var live = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        live.Board.Add(Group(0, 10, Tile(1, LmColor.Blue), Tile(2, LmColor.Blue), Tile(3, LmColor.Blue)));
        live.Board.Add(Group(1, 30, Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red)));

        var found = LmRules.FindGroupOnBoard(live, wanted);

        Assert.NotNull(found);
        // 必须拿到新坐标那一组
        Assert.Equal(30, found!.Y);
        Assert.Equal(10, found.Tiles[0].X);
    }

    [Fact]
    public void FindsGroupRegardlessOfTileOrder()
    {
        // 组内顺序变了也要能认出来
        var wanted = Group(0, 10, Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red));

        var live = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        live.Board.Add(Group(0, 10, Tile(11, LmColor.Red), Tile(9, LmColor.Red), Tile(10, LmColor.Red)));

        Assert.NotNull(LmRules.FindGroupOnBoard(live, wanted));
    }

    [Fact]
    public void ReturnsNullWhenGroupIsGone()
    {
        // 那一组已经被别人拆掉了
        var wanted = Group(0, 10, Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red));

        var live = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        live.Board.Add(Group(0, 10, Tile(1, LmColor.Blue), Tile(2, LmColor.Blue), Tile(3, LmColor.Blue)));

        Assert.Null(LmRules.FindGroupOnBoard(live, wanted));
    }

    [Fact]
    public void DistinguishesGroupsWithDifferentColors()
    {
        // 数字相同但颜色不同，不能认错
        var wanted = Group(0, 10, Tile(9, LmColor.Red), Tile(10, LmColor.Red), Tile(11, LmColor.Red));

        var live = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        live.Board.Add(Group(0, 10, Tile(9, LmColor.Blue), Tile(10, LmColor.Blue), Tile(11, LmColor.Blue)));

        Assert.Null(LmRules.FindGroupOnBoard(live, wanted));
    }

    [Fact]
    public void HandlesWildInGroup()
    {
        // 组里有百搭也要能匹配（百搭统一按 W 比对）
        var wanted = new LmBoardGroup { Index = 0, Y = 10 };
        wanted.Tiles.Add(Tile(7, LmColor.Orange));
        wanted.Tiles.Add(Wild());
        wanted.Tiles.Add(Tile(9, LmColor.Orange));

        var live = new LmSnapshot { RoomId = "lm", HasBrokenIce = true };
        var g = new LmBoardGroup { Index = 0, Y = 20 };
        g.Tiles.Add(Tile(7, LmColor.Orange));
        g.Tiles.Add(Wild());
        g.Tiles.Add(Tile(9, LmColor.Orange));
        live.Board.Add(g);

        Assert.NotNull(LmRules.FindGroupOnBoard(live, wanted));
    }

    [Fact]
    public void NullInputIsSafe()
    {
        var live = new LmSnapshot();
        Assert.Null(LmRules.FindGroupOnBoard(live, null));
    }

    // ---------- 辅助 ----------

    private static LmTile Tile(int n, LmColor c) => new()
    {
        Num = n,
        Color = c,
        Label = n.ToString(),
        WildKind = LmWildKind.None
    };

    private static LmTile Wild() => new()
    {
        Num = 0,
        Color = LmColor.Wild,
        Label = "🌝",
        Wild = true,
        WildKind = LmWildKind.Normal
    };

    private static LmBoardGroup Group(int idx, int y, params LmTile[] tiles)
    {
        var g = new LmBoardGroup { Index = idx, Y = y };
        for (var i = 0; i < tiles.Length; i++)
        {
            tiles[i].X = 10 + i * 10;
            tiles[i].Y = y;
            g.Tiles.Add(tiles[i]);
        }
        return g;
    }
}
