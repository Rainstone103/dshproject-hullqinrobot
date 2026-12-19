using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「同一回合出多组牌时互相撞格」的回归测试。
///
/// 现场故障：日志反复出现
///   「出牌 [接牌 11黑] + 5红 5黑 5橙（拖了 4 张）」
///   「⚠ 页面拒绝这手牌：操作失败，请确保场上所有卡牌均为绿色的牌组」
/// 同一个方案重试了三次都被拒。
///
/// 根因：接牌（AttachTo != null）占用的格子没有记进 reserved。
/// 于是同一回合里后面那组「5红 5黑 5橙」按 FindFreeSlot 算空位时，
/// 算到了接牌刚占的那块地方，两组摞在一起 → 整盘非法。
/// </summary>
public class LmReservedSlotTests
{
    [Fact]
    public void FindFreeSlot_AvoidsAlreadyReservedCells()
    {
        // 空棋盘，第一组占了 10/20/30
        var snap = new LmSnapshot { RoomId = "lm", Phase = "Playing", HasBrokenIce = true };

        var reserved = new List<(int X, int Y)> { (10, 10), (20, 10), (30, 10) };

        var slot = LmRules.FindFreeSlot(snap, 3, reserved);

        // 不能落在被 reserved 占掉的位置上
        for (var k = 0; k < 3; k++)
            Assert.DoesNotContain((slot.Col + k * 10, slot.Row), reserved);
    }

    [Fact]
    public void FindFreeSlot_TwoGroupsDoNotOverlap()
    {
        // 模拟「接牌 11黑（1 张）」+「5红 5黑 5橙（3 张）」同回合
        var snap = new LmSnapshot { RoomId = "lm", Phase = "Playing", HasBrokenIce = true };

        // 第一组（接牌）落在 (10,10)
        var reserved = new List<(int X, int Y)> { (10, 10) };

        var second = LmRules.FindFreeSlot(snap, 3, reserved);

        // 第二组不能压在第一组上
        var secondCells = Enumerable.Range(0, 3)
            .Select(k => (X: second.Col + k * 10, Y: second.Row))
            .ToList();

        Assert.DoesNotContain((10, 10), secondCells);
    }

    [Fact]
    public void FindFreeSlot_LeavesGapAroundGroup()
    {
        // 组与组之间必须留一格空隙，否则页面会把它们连成一大组
        var snap = new LmSnapshot { RoomId = "lm", Phase = "Playing", HasBrokenIce = true };

        // 棋盘上已有 10/20/30 一组
        var g = new LmBoardGroup { Index = 0, Y = 10 };
        for (var i = 0; i < 3; i++)
            g.Tiles.Add(new LmTile { Num = i + 1, Color = LmColor.Red, X = 10 + i * 10, Y = 10 });
        snap.Board.Add(g);

        var slot = LmRules.FindFreeSlot(snap, 3, null);

        // 新组不能紧贴 30 那一格（x=40 会连成一串）
        Assert.False(slot.Row == 10 && slot.Col == 40,
            "新牌组紧贴已有牌组，页面会合并成一大组");
    }

    [Fact]
    public void TwoNewGroups_GetDifferentSlots()
    {
        var snap = new LmSnapshot { RoomId = "lm", Phase = "Playing", HasBrokenIce = true };

        var reserved = new List<(int X, int Y)>();

        var a = LmRules.FindFreeSlot(snap, 3, reserved);
        for (var k = -1; k <= 3; k++) reserved.Add((a.Col + k * 10, a.Row));

        var b = LmRules.FindFreeSlot(snap, 3, reserved);

        Assert.False(a.Row == b.Row && a.Col == b.Col, "两组牌算到了同一个位置");
    }
}
