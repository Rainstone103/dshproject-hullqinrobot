using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 动态格距 + 兜底。
///
/// 用户要求：改成按六边形格距动态计算，原方案（34px 写死）兜底。
///
/// 为什么需要：卡坦棋盘可以缩放。写死 34px 在大棋盘上会把相邻的路
/// 判成不相连（最长链算短），在小棋盘上会把隔一格的路判成相连
/// （最长链算长）。两种都会让「+2 分」的规划跑偏。
/// </summary>
public class CatanGridSpacingTests
{
    private static CatanBuilding Road(int x, int y, bool mine = true) =>
        new() { X = x, Y = y, IsMine = mine };

    private static CatanSnapshot Empty() => new() { Phase = "Playing" };

    /// <summary>沿直线摆 n 条路，指定间距。</summary>
    private static void AddChain(CatanSnapshot s, int n, int spacing, int startX = 0, int y = 0, bool mine = true)
    {
        for (var i = 0; i < n; i++)
            s.Roads.Add(Road(startX + i * spacing, y, mine));
    }

    [Fact]
    public void SmallBoardUsesSmallerSpacing()
    {
        // 小棋盘：格距 15px
        var s = Empty();
        AddChain(s, 5, spacing: 15);

        // 写死 34px 会把 15px 间距的路正确判为相连，但
        // 如果相邻但隔一格（30px）也会被误判为相连。
        // 动态格距 = 15 * 1.45 = 21.75，30px 不会被误判。
        Assert.Equal(5, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void SmallBoardDoesNotMergeSkippedTiles()
    {
        var s = Empty();
        // 间距 30px（隔一格），格距 30
        AddChain(s, 3, spacing: 30);

        // 动态格距 = 30 * 1.45 = 43.5，三条相邻，最长 3
        Assert.Equal(3, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void LargeBoardDetectsAdjacency()
    {
        // 大棋盘：格距 50px
        var s = Empty();
        AddChain(s, 6, spacing: 50);

        // 写死 34px 会全部判成不相连 → 最长 1。
        // 动态格距 = 50 * 1.45 = 72.5 → 正确算出 6。
        Assert.Equal(6, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void LargeBoardStillSeparatesFarSegments()
    {
        var s = Empty();
        AddChain(s, 3, spacing: 50, startX: 0);
        AddChain(s, 2, spacing: 50, startX: 600);   // 远处另一段

        Assert.Equal(3, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void SingleRoadFallsBackToDefault()
    {
        var s = Empty();
        s.Roads.Add(Road(100, 100));

        // 只有 1 条路，推不出格距 → 兜底 34px，仍然算 1
        Assert.Equal(1, CatanLongestRoad.Length(s));
        Assert.Equal(34, CatanLongestRoad.NearDistance(s), 3);
    }

    [Fact]
    public void EmptyBoardFallsBackToDefault()
    {
        var s = Empty();
        Assert.Equal(34, CatanLongestRoad.NearDistance(s), 3);
    }

    [Fact]
    public void DuplicateCoordinatesFallBack()
    {
        var s = Empty();
        // 坐标全相同（探测异常）→ 距离都是 0 → 兜底
        s.Roads.Add(Road(50, 50));
        s.Roads.Add(Road(50, 50));

        Assert.Equal(34, CatanLongestRoad.NearDistance(s), 3);
    }

    [Fact]
    public void AbsurdCoordinatesFallBack()
    {
        var s = Empty();
        // 间距 500px，远超卡坦合理格距 → 兜底 34
        s.Roads.Add(Road(0, 0));
        s.Roads.Add(Road(500, 0));

        Assert.Equal(34, CatanLongestRoad.NearDistance(s), 3);
    }

    [Fact]
    public void GainWorksAcrossScales()
    {
        foreach (var spacing in new[] { 15, 25, 40, 55 })
        {
            var s = Empty();
            AddChain(s, 3, spacing);

            var endX = spacing * 3;
            Assert.Equal(1, CatanLongestRoad.GainFrom(s, endX, 0));      // 接末端 → 延长
            Assert.Equal(0, CatanLongestRoad.GainFrom(s, 5000, 5000));   // 远处 → 不延长
        }
    }

    [Fact]
    public void IsNearRespectsSpacing()
    {
        var s = Empty();
        AddChain(s, 3, spacing: 40);   // x = 0,40,80

        Assert.True(CatanLongestRoad.IsNear(s, 120, 0));    // 紧邻末端
        Assert.False(CatanLongestRoad.IsNear(s, 900, 900)); // 远处
    }

    [Fact]
    public void BonusStillNeedsFiveAcrossScales()
    {
        foreach (var spacing in new[] { 20, 35, 50 })
        {
            var s = Empty();
            AddChain(s, 4, spacing);
            Assert.False(CatanLongestRoad.HasBonus(s), $"间距 {spacing}：4 条不该拿奖");

            s.Roads.Add(Road(spacing * 4, 0));
            Assert.True(CatanLongestRoad.HasBonus(s), $"间距 {spacing}：5 条该拿奖");
        }
    }
}
