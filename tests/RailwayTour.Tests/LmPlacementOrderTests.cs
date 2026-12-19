using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「摆到棋盘上的牌序」回归测试。
///
/// 现场故障：日志写「出牌 9橙 11橙 12橙 百搭」，棋盘上真的成了
/// `9 11 12 🌝`。引擎认为 🌝 代表 10，这组是 9-10-11-12 合法；
/// 但页面是按位置读牌面的，读到的是 9,11,12,13 —— 非法，整组作废。
///
/// 根因：FindAllGroups 只保证组合合法，不保证顺序。
/// 摆牌前必须按实际数值顺序排，百搭插到它代表的空位。
/// </summary>
public class LmPlacementOrderTests
{
    [Fact]
    public void RunWithWildInMiddle_PlacesWildAtGap()
    {
        // 9, 11, 12 + 百搭 —— 百搭应该排在 9 和 11 之间
        var tiles = new List<LmTile>
        {
            Tile(9, LmColor.Orange),
            Tile(11, LmColor.Orange),
            Tile(12, LmColor.Orange),
            Wild()
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.Equal(4, ordered.Count);
        Assert.Equal(9, ordered[0].Num);
        Assert.True(ordered[1].Wild);      // 百搭填 10 的位置
        Assert.Equal(11, ordered[2].Num);
        Assert.Equal(12, ordered[3].Num);
    }

    [Fact]
    public void RunWithoutWild_SortsAscending()
    {
        var tiles = new List<LmTile>
        {
            Tile(12, LmColor.Orange),
            Tile(9, LmColor.Orange),
            Tile(11, LmColor.Orange),
            Tile(10, LmColor.Orange)
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.Equal(new[] { 9, 10, 11, 12 }, ordered.Select(t => t.Num));
    }

    [Fact]
    public void RunWithTwoWilds_FillsBothGaps()
    {
        // 5, 7, 9 + 两个百搭 → 5 百搭 7 百搭 9
        var tiles = new List<LmTile>
        {
            Tile(5, LmColor.Blue),
            Tile(7, LmColor.Blue),
            Tile(9, LmColor.Blue),
            Wild(), Wild()
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.Equal(5, ordered.Count);
        Assert.Equal(5, ordered[0].Num);
        Assert.True(ordered[1].Wild);
        Assert.Equal(7, ordered[2].Num);
        Assert.True(ordered[3].Wild);
        Assert.Equal(9, ordered[4].Num);
    }

    [Fact]
    public void SetWithWild_KeepsNumbersTogether()
    {
        // 群组 7红 7蓝 + 百搭：数字相同，百搭放末尾即可
        var tiles = new List<LmTile>
        {
            Tile(7, LmColor.Red),
            Wild(),
            Tile(7, LmColor.Blue)
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.Equal(3, ordered.Count);
        // 两张 7 必须相邻，百搭在末尾
        Assert.Equal(7, ordered[0].Num);
        Assert.Equal(7, ordered[1].Num);
        Assert.True(ordered[2].Wild);
    }

    [Fact]
    public void RunWithNoGap_AppendsWildAtEnd()
    {
        // 3,4,5 + 百搭（当 6 用）→ 末尾
        var tiles = new List<LmTile>
        {
            Tile(5, LmColor.Red),
            Tile(3, LmColor.Red),
            Wild(),
            Tile(4, LmColor.Red)
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.Equal(new[] { 3, 4, 5 }, ordered.Where(t => !t.Wild).Select(t => t.Num));
        Assert.True(ordered[^1].Wild);
    }

    [Fact]
    public void RunAtThirteen_PutsWildAtFront()
    {
        // 11,12,13 + 百搭：末尾顶到 13 了，只能往前延伸（当 10 用）
        var tiles = new List<LmTile>
        {
            Tile(11, LmColor.Black),
            Tile(12, LmColor.Black),
            Tile(13, LmColor.Black),
            Wild()
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.True(ordered[0].Wild);
        Assert.Equal(new[] { 11, 12, 13 }, ordered.Skip(1).Select(t => t.Num));
    }

    [Fact]
    public void EmptyAndSingle_AreSafe()
    {
        Assert.Empty(LmRules.OrderForPlacement(new List<LmTile>()));
        Assert.Single(LmRules.OrderForPlacement(new List<LmTile> { Tile(4, LmColor.Red) }));
    }

    [Fact]
    public void OrderedRunIsStillValidGroup()
    {
        // 排序之后必须仍然通过规则校验
        var tiles = new List<LmTile>
        {
            Tile(9, LmColor.Orange),
            Tile(11, LmColor.Orange),
            Tile(12, LmColor.Orange),
            Wild()
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.True(LmRules.IsValidGroup(ordered, out var why), why);
    }

    [Fact]
    public void TwoWildsAtHighEnd_DoNotOverflowPastThirteen()
    {
        // 现场故障：日志「出牌 10橙 12橙 13橙 百搭 百搭」被拒两次。
        // 10,12,13 + 两个百搭，内部空档只有 11 一个，
        // 第二个百搭往后延伸就成了 14 —— 牌面根本没有 14，整组非法。
        // 正确排法：10 百搭 12 13 百搭 → 即 10,11,12,13，另一个百搭只能往前当 9。
        // 但 5 张牌必须覆盖 5 个连续数字，10..13 只够 4 个，所以往前延伸到 9：
        //   9 10 百搭 12 13
        var tiles = new List<LmTile>
        {
            Tile(10, LmColor.Orange),
            Tile(12, LmColor.Orange),
            Tile(13, LmColor.Orange),
            Wild(), Wild()
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        Assert.Equal(5, ordered.Count);

        // 关键：不能有任何一张超出 1..13
        foreach (var t in ordered.Where(t => !t.Wild))
            Assert.InRange(t.Num, 1, 13);

        // 还原成数字序列：从第一个数字牌往前推，百搭按位置补数
        var firstNum = ordered.First(t => !t.Wild).Num;
        var leadingWilds = 0;
        foreach (var t in ordered)
        {
            if (!t.Wild) break;
            leadingWilds++;
        }

        var start = firstNum - leadingWilds;
        var filled = Enumerable.Range(start, ordered.Count).ToList();

        // 整组必须落在 1..13 内
        Assert.InRange(filled[0], 1, 13);
        Assert.InRange(filled[^1], 1, 13);

        // 每个位置上的数字牌必须和还原出来的值一致
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Wild) continue;
            Assert.Equal(filled[i], ordered[i].Num);
        }
    }

    [Fact]
    public void OrderedHighRun_StaysWithinRange()
    {
        // 11,12,13 + 百搭：只能往前当 10
        var tiles = new List<LmTile>
        {
            Tile(11, LmColor.Black),
            Tile(12, LmColor.Black),
            Tile(13, LmColor.Black),
            Wild()
        };

        var ordered = LmRules.OrderForPlacement(tiles);

        var normalNums = ordered.Where(t => !t.Wild).Select(t => t.Num).OrderBy(n => n).ToList();
        var first = ordered[0].Wild ? normalNums[0] - 1 : normalNums[0];
        Assert.True(first + ordered.Count - 1 <= 13,
            "整组越过了 13");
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
}
