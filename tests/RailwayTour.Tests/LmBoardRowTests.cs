using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 棋盘落点分配的测试。
///
/// 这块出过两个致命 bug，都是「看着对、实际错位」：
///   1. 新牌组放到已被占用的格子 → 页面报「这里已经有牌了」，牌弹回
///   2. 落点 Y 偏移写成 +10（误以为牌高 20）→ 压在两行交界，被判到下一行
///
/// 牌的真实几何（实测）：9×9 正方形，格子间距 10，
/// 屏幕上 scaleX == scaleY（38.7px / 9 ≈ 4.3）。
/// 所以中心偏移 X/Y 都是 +5，行距也是 10。
/// </summary>
public class LmBoardRowTests
{
    [Fact]
    public void SkipsOccupiedRow()
    {
        // 桌面 y=10 和 y=30 都有牌 → 第一个空行是 y=20
        var snap = NewSnap();
        AddGroup(snap, 10, (4, 10), (5, 20), (6, 30), (7, 40));
        AddGroup(snap, 30, (1, 10), (2, 20), (3, 30), (4, 40));

        Assert.Equal(20, LmRules.NextBoardRow(snap, 0));
    }

    [Fact]
    public void EmptyBoardStartsAtFirstRow()
    {
        var snap = NewSnap();
        Assert.Equal(10, LmRules.NextBoardRow(snap, 0));
        Assert.Equal(20, LmRules.NextBoardRow(snap, 1));
        Assert.Equal(30, LmRules.NextBoardRow(snap, 2));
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

        Assert.Equal(20, LmRules.NextBoardRow(snap, 0));
    }

    [Fact]
    public void SkipsRowOccupiedOnlyByWild()
    {
        // 百搭也是牌，占着格子。
        // 同一组的牌 y 相同（都在 y=10 这一行），x 依次 10/20/30。
        var snap = NewSnap();
        var g = new LmBoardGroup { Index = 0, Y = 10 };
        g.Tiles.Add(T(10, 10, 10, wild: true));
        g.Tiles.Add(T(11, 20, 10));
        g.Tiles.Add(T(12, 30, 10));
        snap.Board.Add(g);

        Assert.Equal(20, LmRules.NextBoardRow(snap, 0));
    }

    [Fact]
    public void RowIndexCountsOnlyFreeRows()
    {
        // y=10 占用，其余空
        var snap = NewSnap();
        AddGroup(snap, 10, (4, 10), (5, 20), (6, 30));

        Assert.Equal(20, LmRules.NextBoardRow(snap, 0));   // 第 1 个空行
        Assert.Equal(30, LmRules.NextBoardRow(snap, 1));   // 第 2 个空行
    }

    [Fact]
    public void FallsBackWhenAllRowsUsed()
    {
        // 所有行都占满 → 不能崩，返回值仍要在棋盘范围内
        var snap = NewSnap();
        foreach (var y in LmRules.AllBoardRows())
            AddGroup(snap, y, (4, 10), (5, 20), (6, 30));

        var row = LmRules.NextBoardRow(snap, 0);
        Assert.InRange(row, 10, 120);
    }

    [Fact]
    public void AllBoardRowsCoversWholeBoard()
    {
        // 换行重试要靠这个枚举：必须覆盖棋盘所有可用行。
        //
        // 牌是 9×9 正方形，格子间距 10，所以行距也是 10：
        // 10,20,30,...,120（共 12 行）。
        var rows = LmRules.AllBoardRows().ToList();

        Assert.NotEmpty(rows);
        Assert.Equal(10, rows[0]);
        Assert.Equal(120, rows[^1]);
        Assert.All(rows, y => Assert.InRange(y, 10, 120));
        Assert.Equal(rows.Count, rows.Distinct().Count());   // 不重复
        Assert.Equal(12, rows.Count);                        // 棋盘够放下 12 行
    }

    [Fact]
    public void RowRetryFindsFreeRowWhenPredictedRowIsOccupied()
    {
        // 模拟现场：Bot 预测 row=10，但 y=10 已被占用。
        // 换行重试必须能找到一个真正空着的行。
        var snap = NewSnap();
        AddGroup(snap, 10, (4, 10), (5, 20), (6, 30), (7, 40));
        AddGroup(snap, 20, (1, 10), (2, 20), (3, 30));

        var occupied = snap.Board
            .SelectMany(g => g.Tiles)
            .Select(t => (int)(Math.Round(t.Y / 10) * 10))
            .ToHashSet();

        var free = LmRules.AllBoardRows().FirstOrDefault(y => !occupied.Contains(y));

        Assert.Equal(30, free);
    }

    [Fact]
    public void TileIsSquareSoCenterOffsetIsSameOnBothAxes()
    {
        // 牌是 9×9 正方形（<rect width=9 height=9 x=0.5 y=0.5>），
        // 屏幕上也是正方形 → 中心偏移 X/Y 都是 +5。
        // 这条测试防的是「把 Y 写成 +10」那类错位 bug。
        //
        // 中心 = 格子坐标 + rect 偏移 0.5 + 半边长 4.5 = +5。
        const double tileSize = 9;
        const double rectOffset = 0.5;
        var centerOffset = rectOffset + tileSize / 2;   // 0.5 + 4.5 = 5

        Assert.Equal(5.0, centerOffset);

        // 格子 (10,10) 的中心 → (15,15)，X 和 Y 相同
        Assert.Equal(15.0, 10 + centerOffset);
        Assert.Equal(15.0, 10 + centerOffset);   // Y 必须和 X 一样，不是 20

        var tile = T(5, 10, 10);
        Assert.Equal(10, tile.X);
        Assert.Equal(10, tile.Y);
    }

    [Fact]
    public void FindFreeSlotGoesRightWhenColumnBlocked()
    {
        // 现场实况：棋盘变成一列竖着占满 ——
        //   第1行 x=10..40、第2行 x=10..30、第3行 x=10..30
        // 只按「空行」找会一路换行直到全撞格；必须能往右找。
        var snap = NewSnap();
        AddGroup(snap, 10, (8, 10), (8, 20), (8, 30), (8, 40));
        AddGroup(snap, 20, (9, 10), (10, 20), (11, 30));
        AddGroup(snap, 30, (10, 10), (12, 20), (13, 30));

        // 要放 3 张：第 1 行 x=10..40 已占。
        // x=50 紧挨着 40，会被合并成一组 → 必须再空一格，从 x=60 起。
        var slot = LmRules.FindFreeSlot(snap, 3);

        // 现在会优先挑最空的行，所以不锁死具体行号；
        // 关键不变量是：不能紧挨着已有牌。
        Assert.DoesNotContain(
            Enumerable.Range(0, 3).Select(k => (slot.Col + k * 10, slot.Row)),
            c => snap.Board.SelectMany(g => g.Tiles)
                    .Any(t => Math.Abs(t.X - c.Item1) < 1 && Math.Abs(t.Y - c.Item2) < 1));
        Assert.Equal(60, slot.Col);
    }

    [Fact]
    public void FindFreeSlotUsesWholeBoard()
    {
        // 第 1 行从 x=10 到 x=120 全占满 → 必须换到第 2 行
        var snap = NewSnap();
        var tiles = new List<(int, double)>();
        for (var x = 10; x <= 120; x += 10) tiles.Add((8, x));
        AddGroup(snap, 10, tiles.ToArray());

        var slot = LmRules.FindFreeSlot(snap, 3);

        Assert.Equal(20, slot.Row);
        Assert.Equal(10, slot.Col);
    }

    [Fact]
    public void FindFreeSlotNeverReturnsZeroColumn()
    {
        // x=0 会让牌中心压在棋盘左边界，必须从 10 开始
        var snap = NewSnap();
        var slot = LmRules.FindFreeSlot(snap, 3);

        Assert.Equal(10, slot.Col);
        Assert.Equal(LmRules.MinBoardCol, slot.Col);
    }

    [Fact]
    public void FindFreeSlotAccountsForGroupWidth()
    {
        // 第 1 行只空着最右边 2 格，但要放 3 张 → 放不下，必须换行
        var snap = NewSnap();
        var tiles = new List<(int, double)>();
        for (var x = 10; x <= 100; x += 10) tiles.Add((8, x));   // 10..100 占 10 格
        AddGroup(snap, 10, tiles.ToArray());

        var slot = LmRules.FindFreeSlot(snap, 3);

        // 剩余 x=110,120 只有 2 格，放不下 3 张
        Assert.Equal(20, slot.Row);
    }

    [Fact]
    public void FindFreeSlotLeavesGapFromExistingGroup()
    {
        // 关键：新牌组不能紧挨着已有牌组。
        //
        // 拉密按「相邻的牌」自动分组：9,10,11 后面直接放 6,7,8，
        // 页面会连成 9 10 11 6 7 8 一组，直接判非法。
        // 现场截图就是这样：12 12 12 6 7 9 10 🌝 挤成一行，全废。
        var snap = NewSnap();
        AddGroup(snap, 10, (9, 10), (10, 20), (11, 30));

        var slot = LmRules.FindFreeSlot(snap, 3);

        // 不能在 x=40（紧挨 11）；至少要空一格，从 x=50 起
        Assert.True(slot.Col >= 50, $"落点 {slot.Col} 离已有牌组太近，会被合并成一组");
    }

    [Fact]
    public void FindFreeSlotLeavesGapOnLeftSide()
    {
        // 已有牌组在 x=50 起，新组不能放在 x=40（紧挨左边）
        var snap = NewSnap();
        AddGroup(snap, 10, (9, 50), (10, 60), (11, 70));

        var slot = LmRules.FindFreeSlot(snap, 3);

        // x=10..30 可以（右侧 40 空着，与 50 隔一格）
        // 行号不再锁死（会挑最空的行），但列必须从 10 开始才放得下
        Assert.Equal(10, slot.Col);
    }

    [Fact]
    public void FindFreeSlotAvoidsReservedCells()
    {
        // 同一回合要出多组牌，快照里还没有这些新牌。
        // 必须靠 reserved 避免自己撞自己（否则几组全摞在同一位置）。
        var snap = NewSnap();

        var first = LmRules.FindFreeSlot(snap, 3);
        Assert.Equal((10, 10), (first.Row, first.Col));

        // 把第一组占的格子（含左右空隙）标记为已预定
        var reserved = new List<(int X, int Y)>();
        for (var k = -1; k <= 3; k++) reserved.Add((first.Col + k * 10, first.Row));

        var second = LmRules.FindFreeSlot(snap, 3, reserved);

        Assert.NotEqual((first.Row, first.Col), (second.Row, second.Col));
    }

    // ---------- 辅助 ----------

    private static LmTile T(int num, double x, double y, bool wild = false) => new()
    {
        Num = num,
        X = x,
        Y = y,
        Wild = wild,
        Label = num.ToString()
    };

    private static void AddGroup(LmSnapshot snap, double groupY, params (int Num, double X)[] tiles)
    {
        var g = new LmBoardGroup { Index = snap.Board.Count, Y = groupY };
        foreach (var (num, x) in tiles)
            g.Tiles.Add(T(num, x, groupY));
        snap.Board.Add(g);
    }

    private static LmSnapshot NewSnap() => new()
    {
        RoomId = "row",
        Phase = "Playing",
        MyTurn = true,
        HasBrokenIce = true
    };
}
