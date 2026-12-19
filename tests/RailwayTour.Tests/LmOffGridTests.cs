using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「拖动失败的牌落在半格位置」的回归测试。
///
/// 现场故障：一局里 8 次「确认摆放」被拒，全都是
/// 「操作失败，请确保场上所有卡牌均为绿色的牌组」，
/// 同时有 51 次「没拖上去」。
///
/// 实测棋盘：
///   组1 y=10: 7@10,10  8@20,10  2@22.378,11.620  9@30,10  10@40,10  🌝@50,10
///
/// 中间那张 `2` 落在 (22.378, 11.620) —— 拖动失败停在半路。
/// 探针按「同 y 且 x 间距 ≤11」分组，把它并进了旁边那个合法组，
/// 于是整组变成 `7 8 2 9 10 🌝`，非法。
///
/// 只按「整组是否合法」判断是不够的：这种组会被当成正常组放过，
/// 然后每次确认都被拒。必须额外查「牌是否落在整格上」。
/// </summary>
public class LmOffGridTests
{
    [Fact]
    public void NormalTileOnGridIsNotOffGrid()
    {
        // 正常摆牌一定落在 10 的整数倍
        foreach (var (x, y) in new[] { (0.0, 0.0), (10.0, 10.0), (130.0, 120.0), (50.0, 0.0) })
        {
            var t = new LmTile { Num = 5, X = x, Y = y };
            Assert.False(IsOffGrid(t), $"({x},{y}) 是整格，不该被判成散牌");
        }
    }

    [Fact]
    public void HalfCellTileIsOffGrid()
    {
        // 实测值：拖动失败停在半格
        var t = new LmTile { Num = 2, X = 22.378027054375472, Y = 11.620372319012017 };

        Assert.True(IsOffGrid(t), "半格位置一定是拖动失败留下的，必须能识别");
    }

    [Fact]
    public void SlightlyOffTileIsOffGrid()
    {
        // 差 2px 也算 —— 探针会把它并进旁边那一组，导致整组非法
        Assert.True(IsOffGrid(new LmTile { X = 22, Y = 10 }));
        Assert.True(IsOffGrid(new LmTile { X = 20, Y = 12 }));
        Assert.True(IsOffGrid(new LmTile { X = 18, Y = 10 }));
    }

    [Fact]
    public void SmallRoundingNoiseIsNotOffGrid()
    {
        // 渲染误差 1px 以内是正常的，不能误判成散牌
        Assert.False(IsOffGrid(new LmTile { X = 20.4, Y = 10.3 }));
        Assert.False(IsOffGrid(new LmTile { X = 19.7, Y = 9.8 }));
    }

    [Fact]
    public void ZeroCoordsMeanNoDataNotOffGrid()
    {
        // 坐标全 0 表示探针没给坐标（单元测试场景），不能当成散牌
        Assert.False(IsOffGrid(new LmTile { X = 0, Y = 0 }));
    }

    [Fact]
    public void SingleTileGroupIsIllegal()
    {
        // 现场 `1@0,0` 单独一张留在棋盘上，也是非法的
        var tiles = new List<LmTile> { new() { Num = 1, X = 0, Y = 0 } };

        Assert.False(LmRules.IsValidGroup(tiles, out var reason));
        Assert.NotEmpty(reason);
    }

    [Fact]
    public void ContaminatedRunIsIllegal()
    {
        // 现场那一组：7 8 2 9 10 🌝 —— 混进一张 2，非法
        var tiles = new List<LmTile>
        {
            new() { Num = 7, X = 10, Y = 10 },
            new() { Num = 8, X = 20, Y = 10 },
            new() { Num = 2, X = 22.378, Y = 11.620 },   // 拖失败留下的
            new() { Num = 9, X = 30, Y = 10 },
            new() { Num = 10, X = 40, Y = 10 },
        };

        Assert.False(LmRules.IsValidGroup(tiles, out _));
    }

    [Fact]
    public void CleanRunIsLegal()
    {
        // 对照组：去掉那张脏牌就是合法顺组
        var tiles = new List<LmTile>
        {
            new() { Num = 7, X = 10, Y = 10 },
            new() { Num = 8, X = 20, Y = 10 },
            new() { Num = 9, X = 30, Y = 10 },
            new() { Num = 10, X = 40, Y = 10 },
        };

        Assert.True(LmRules.IsValidGroup(tiles, out _));
    }

    // ---------- 辅助（与 LmBot.IsOffGrid 同逻辑） ----------

    private static bool IsOffGrid(LmTile t)
    {
        static bool OnGrid(double v) => Math.Abs(v - Math.Round(v / 10) * 10) < 1.5;

        if (t.X == 0 && t.Y == 0) return false;
        return !OnGrid(t.X) || !OnGrid(t.Y);
    }
}
