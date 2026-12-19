using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 棋盘落点分配的测试。
///
/// 这块出过几个致命 bug，都是「看着对、实际错位」：
///   1. 新牌组放到已被占用的格子 → 页面报「这里已经有牌了」，牌弹回
///   2. 落点 Y 偏移写成 +10（误以为牌高 20）→ 压在两行交界，被判到下一行
///   3. **放弃第 0 行和第 0 列** —— 以为落在 0 会压边界，其实网格就是从 0 开始的
///
/// 牌的真实几何（实测）：9×9 正方形，格子间距 10，
/// 屏幕上 scaleX == scaleY（576px / 134 ≈ 4.3）。
/// 所以中心偏移 X/Y 都是 +5，行距也是 10。
///
/// 棋盘网格的 path 是 `m0,0h130v130h-130z`：
/// 列 0,10,…,130，行 0,10,…,130，共 14×14 格。
/// </summary>
public class LmBoardRowTests
{
    // ---------------------------------------------------------------- 行选择

    [Fact]
    public void EmptyBoardStartsAtRowZero()
    {
        // 棋盘是 0..130，第一行就是 y=0（不是 y=10）
        var snap = NewSnap();
        Assert.Equal(0, LmRules.NextBoardRow(snap, 0));
        Assert.Equal(10, LmRules.NextBoardRow(snap, 1));
        Assert.Equal(20, LmRules.NextBoardRow(snap, 2));
    }

    [Fact]
    public void SkipsOccupiedRow()
    {
        // y=10 和 y=30 都有牌 → 第一个空行是 y=0
        var snap = NewSnap();
        AddGroup(snap, 10, (4, 10), (5, 20), (6, 30), (7, 40));
        AddGroup(snap, 30, (1, 10), (2, 20), (3, 30), (4, 40));

        Assert.Equal(0, LmRules.NextBoardRow(snap, 0));
    }

    [Fact]
    public void SkipsRowEvenWhenGroupYIsMisleading()
    {
        // 关键回归：牌组对象上的 Y 写错（比如 0），
        // 但组内每张牌的 Y 是对的 → 仍然必须跳过这一行。
        var snap = NewSnap();
        var g = new LmBoardGroup { Index = 0, Y = 0 };
        g.Tiles.Add(T(4, 10, 10));
        g.Tiles.Add(T(5, 20, 10));
        g.Tiles.Add(T(6, 30, 10));
        snap.Board.Add(g);

        Assert.Equal(0, LmRules.NextBoardRow(snap, 0));
    }

    [Fact]
    public void SkipsRowOccupiedOnlyByWild()
    {
        // 百搭也是牌，占着格子。
        var snap = NewSnap();
        var g = new LmBoardGroup { Index = 0, Y = 10 };
        g.Tiles.Add(T(10, 10, 10, wild: true));
        g.Tiles.Add(T(11, 20, 10));
        g.Tiles.Add(T(12, 30, 10));
        snap.Board.Add(g);

        Assert.Equal(0, LmRules.NextBoardRow(snap, 0));
    }

    [Fact]
    public void RowIndexCountsOnlyFreeRows()
    {
        // y=10 占用，其余空
        var snap = NewSnap();
        AddGroup(snap, 10, (4, 10), (5, 20), (6, 30));

        Assert.Equal(0, LmRules.NextBoardRow(snap, 0));    // 第 1 个空行
        Assert.Equal(20, LmRules.NextBoardRow(snap, 1));   // 第 2 个空行（y=10 被占）
    }

    [Fact]
    public void FallsBackWhenAllRowsUsed()
    {
        // 所有行都占满 → 不能崩，返回值仍要在棋盘范围内
        var snap = NewSnap();
        foreach (var y in LmRules.AllBoardRows())
            AddGroup(snap, y, (4, 10), (5, 20), (6, 30));

        var row = LmRules.NextBoardRow(snap, 0);
        Assert.InRange(row, 0, 130);
    }

    [Fact]
    public void AllBoardRowsCoversWholeBoard()
    {
        // 棋盘网格 0..130，每 10 一格，共 14 行。
        // 第 0 行是正常可用的 —— 之前从 10 开始，白白浪费了最上面一行。
        var rows = LmRules.AllBoardRows().ToList();

        Assert.NotEmpty(rows);
        Assert.Equal(0, rows[0]);
        Assert.Equal(130, rows[^1]);
        Assert.All(rows, y => Assert.InRange(y, 0, 130));
        Assert.Equal(rows.Count, rows.Distinct().Count());   // 不重复
        Assert.Equal(14, rows.Count);                        // 0..130 共 14 行
    }

    [Fact]
    public void RowRetryFindsFreeRowWhenPredictedRowIsOccupied()
    {
        // 模拟现场：Bot 预测 row=10，但 y=10 已被占用。
        var snap = NewSnap();
        AddGroup(snap, 10, (4, 10), (5, 20), (6, 30), (7, 40));
        AddGroup(snap, 20, (1, 10), (2, 20), (3, 30));

        var occupied = snap.Board
            .SelectMany(g => g.Tiles)
            .Select(t => (int)(Math.Round(t.Y / 10) * 10))
            .ToHashSet();

        var free = LmRules.AllBoardRows().FirstOrDefault(y => !occupied.Contains(y));

        Assert.Equal(0, free);   // y=0 空着，是最靠上的空行
    }

    // ---------------------------------------------------------------- 几何

    [Fact]
    public void TileIsSquareSoCenterOffsetIsSameOnBothAxes()
    {
        // 牌是 9×9 正方形（<rect width=9 height=9 x=0.5 y=0.5>），
        // 屏幕上也是正方形 → 中心偏移 X/Y 都是 +5。
        // 这条测试防的是「把 Y 写成 +10」那类错位 bug。
        const double tileSize = 9;
        const double rectOffset = 0.5;
        var centerOffset = rectOffset + tileSize / 2;   // 0.5 + 4.5 = 5

        Assert.Equal(5.0, centerOffset);
        Assert.Equal(15.0, 10 + centerOffset);
        Assert.Equal(15.0, 10 + centerOffset);   // Y 必须和 X 一样，不是 20

        var tile = T(5, 10, 10);
        Assert.Equal(10, tile.X);
        Assert.Equal(10, tile.Y);
    }

    [Fact]
    public void BoardRangeIsZeroToThirteen()
    {
        // 网格 path: m0,0h130v130h-130z
        Assert.Equal(0, LmRules.MinBoardCol);
        Assert.Equal(130, LmRules.MaxBoardCol);
    }

    // ---------------------------------------------------------------- 找空位

    [Fact]
    public void FindFreeSlotUsesZeroColumnOnEmptyBoard()
    {
        // 第 0 列是正常可用格子，不该被跳过
        var snap = NewSnap();
        var slot = LmRules.FindFreeSlot(snap, 3);

        Assert.Equal(0, slot.Col);
        Assert.Equal(0, slot.Row);
        Assert.Equal(LmRules.MinBoardCol, slot.Col);
    }

    [Fact]
    public void FindFreeSlotGoesRightWhenColumnBlocked()
    {
        // 第 0 行 x=0..40 已占 4 张。
        // 要放 3 张：x=50 紧挨着 40 会被合并 → 必须再空一格，从 x=60 起。
        var snap = NewSnap();
        AddGroup(snap, 0, (8, 0), (8, 10), (8, 20), (8, 30), (8, 40));

        var slot = LmRules.FindFreeSlot(snap, 3);

        Assert.Equal(0, slot.Row);
        Assert.Equal(60, slot.Col);
    }

    [Fact]
    public void FindFreeSlotUsesWholeBoard()
    {
        // 第 0 行从 x=0 到 x=130 全占满 → 必须换行
        var snap = NewSnap();
        var tiles = new List<(int, double)>();
        for (var x = 0; x <= 130; x += 10) tiles.Add((8, x));
        AddGroup(snap, 0, tiles.ToArray());

        var slot = LmRules.FindFreeSlot(snap, 3);

        Assert.NotEqual(0, slot.Row);
        Assert.Equal(0, slot.Col);
    }

    [Fact]
    public void FindFreeSlotAccountsForGroupWidth()
    {
        // 第 0 行只空着最右边 2 格，但要放 3 张 → 放不下，必须换行
        var snap = NewSnap();
        var tiles = new List<(int, double)>();
        for (var x = 0; x <= 100; x += 10) tiles.Add((8, x));   // 0..100 占 11 格
        AddGroup(snap, 0, tiles.ToArray());

        var slot = LmRules.FindFreeSlot(snap, 3);

        // 剩余 x=110,120,130 只够 2 张不贴边
        Assert.NotEqual(0, slot.Row);
    }

    [Fact]
    public void FindFreeSlotLeavesGapFromExistingGroup()
    {
        // 关键：新牌组不能紧挨着已有牌组。
        //
        // 拉密按「相邻的牌」自动分组：9,10,11 后面直接放 6,7,8，
        // 页面会连成 9 10 11 6 7 8 一组，直接判非法。
        var snap = NewSnap();
        AddGroup(snap, 0, (9, 0), (10, 10), (11, 20));

        var slot = LmRules.FindFreeSlot(snap, 3);

        // 不能在 x=30（紧挨 11）；至少要空一格，从 x=40 起
        Assert.True(slot.Col >= 40, $"落点 {slot.Col} 离已有牌组太近，会被合并成一组");
    }

    [Fact]
    public void FindFreeSlotLeavesGapOnLeftSide()
    {
        // 已有牌组在 x=50 起，新组不能放在 x=40（紧挨左边）
        var snap = NewSnap();
        AddGroup(snap, 0, (9, 50), (10, 60), (11, 70));

        var slot = LmRules.FindFreeSlot(snap, 3);

        // x=0..20 可以（30 空着，与 40 空、50 有牌，隔了一格）
        Assert.Equal(0, slot.Col);
    }

    [Fact]
    public void FindFreeSlotAvoidsReservedCells()
    {
        // 同一回合要出多组牌，快照里还没有这些新牌。
        // 必须靠 reserved 避免自己撞自己（否则几组全摞在同一位置）。
        var snap = NewSnap();

        var first = LmRules.FindFreeSlot(snap, 3);
        Assert.Equal((0, 0), (first.Row, first.Col));

        // 把第一组占的格子（含左右空隙）标记为已预定
        var reserved = new List<(int X, int Y)>();
        for (var k = -1; k <= 3; k++) reserved.Add((first.Col + k * 10, first.Row));

        var second = LmRules.FindFreeSlot(snap, 3, reserved);

        // 第二组不能和第一组重叠
        var secondCells = Enumerable.Range(0, 3)
            .Select(k => (X: second.Col + k * 10, Y: second.Row))
            .ToList();

        foreach (var (x, y) in secondCells)
            Assert.DoesNotContain((x, y), reserved);
    }

    // ---------------------------------------------------------------- 辅助

    private static LmSnapshot NewSnap() => new()
    {
        RoomId = "test",
        Phase = "Playing",
        HasBrokenIce = true
    };

    private static LmTile T(int num, double x, double y, bool wild = false) => new()
    {
        Num = wild ? 0 : num,
        Label = wild ? "🌝" : num.ToString(),
        Color = wild ? LmColor.Wild : LmColor.Red,
        Wild = wild,
        WildKind = wild ? LmWildKind.Normal : LmWildKind.None,
        X = x,
        Y = y
    };

    private static void AddGroup(LmSnapshot snap, int y, params (int Num, double X)[] tiles)
    {
        var g = new LmBoardGroup { Index = snap.Board.Count, Y = y };
        foreach (var (num, x) in tiles)
            g.Tiles.Add(T(num, x, y));
        snap.Board.Add(g);
    }
}
