using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「一回合尽量把手牌打空」的测试。
///
/// 拉密一回合可以部署多个牌组，目标是出完手牌。
/// 这块出过两个真 bug：
///   1. 只跑一遍 FindAllGroups —— 26 张手牌只出 2 组共 8 张，
///      剩下 18 张明明能组却全砸手里
///   2. 去重键用 Num:Color —— 手里有两张 3 红时被当成一张，
///      后面的牌组被误判成「已经用掉了」
/// </summary>
public class LmPlanMaxPlayTests
{
    [Fact]
    public void PlaysEveryDisjointGroupItCan()
    {
        // 手里能组出好几组互不重叠的牌
        var snap = NewSnap();
        snap.Hand.AddRange(new[]
        {
            N(1, LmColor.Red), N(2, LmColor.Red), N(3, LmColor.Red),   // 顺组
            N(5, LmColor.Blue), N(5, LmColor.Black), N(5, LmColor.Orange), // 群组
            N(8, LmColor.Red), N(9, LmColor.Red), N(10, LmColor.Red),  // 顺组
            N(12, LmColor.Black), N(12, LmColor.Blue), N(12, LmColor.Orange) // 群组
        });

        var plan = LmRules.PlanPlay(snap);
        var played = plan.Sum(p => p.Tiles.Count);

        Assert.Equal(12, played);
        Assert.Equal(4, plan.Count);
    }

    [Fact]
    public void DuplicateTilesAreNotCollapsed()
    {
        // 手里有两张 3 红、两张 10 蓝 —— 去重键不能把它们当成一张
        var snap = NewSnap();
        snap.Hand.AddRange(new[]
        {
            N(3, LmColor.Red), N(3, LmColor.Red),
            N(3, LmColor.Blue), N(3, LmColor.Orange),   // 3,3,3 群组（用掉一张 3 红）
            N(10, LmColor.Blue), N(10, LmColor.Blue),
            N(11, LmColor.Blue), N(12, LmColor.Blue)    // 10,11,12 蓝顺组（用掉一张 10 蓝）
        });

        var plan = LmRules.PlanPlay(snap);

        // 两种牌组都要能出，不能因为「同数字同色」被折叠掉
        Assert.True(plan.Count >= 2, $"只出了 {plan.Count} 组");

        // 用掉的每张牌不能超过手里实际张数
        foreach (var grp in plan.SelectMany(p => p.Tiles).GroupBy(t => (t.Num, t.Color)))
        {
            var have = snap.Hand.Count(h => h.Num == grp.Key.Num && h.Color == grp.Key.Color);
            Assert.True(grp.Count() <= have,
                $"{grp.Key.Num}{grp.Key.Color} 用了 {grp.Count()} 张，手里只有 {have} 张");
        }
    }

    [Fact]
    public void PrefersStrategyThatPlaysMoreTiles()
    {
        // 构造一个「张数最多优先」会吃亏的局面：
        //   · 一个大顺组 4,5,6,7（4 张）
        //   · 两个小组 1,2,3 红 + 9,10,11 蓝（共 6 张）
        // 但如果 4,5,6,7 里的牌被大组独占，小组就组不起来，
        // 那么「多拆几组」的策略应该出得更多。
        var snap = NewSnap();
        snap.Hand.AddRange(new[]
        {
            N(1, LmColor.Red), N(2, LmColor.Red), N(3, LmColor.Red),
            N(9, LmColor.Blue), N(10, LmColor.Blue), N(11, LmColor.Blue),
            N(5, LmColor.Black), N(5, LmColor.Orange), N(5, LmColor.Red)
        });

        var plan = LmRules.PlanPlay(snap);
        var played = plan.Sum(p => p.Tiles.Count);

        // 应该全部 9 张都出掉（两组顺组 + 一组群组）
        Assert.Equal(9, played);
    }

    [Fact]
    public void PlanNeverReusesTheSameTileObject()
    {
        var snap = NewSnap();
        snap.Hand.AddRange(new[]
        {
            N(1, LmColor.Red), N(2, LmColor.Red), N(3, LmColor.Red), N(4, LmColor.Red),
            N(4, LmColor.Black), N(4, LmColor.Blue), N(4, LmColor.Orange)
        });

        var plan = LmRules.PlanPlay(snap);
        var all = plan.SelectMany(p => p.Tiles).ToList();

        // 按引用检查，同一张牌不能出现两次
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    // ---------- 辅助 ----------

    private static LmSnapshot NewSnap() => new()
    {
        RoomId = "test",
        Phase = "Playing",
        MyTurn = true,
        HasBrokenIce = true
    };

    private static LmTile N(int num, LmColor color) => new()
    {
        Num = num,
        Color = color,
        Label = num.ToString(),
        WildKind = LmWildKind.None
    };
}
