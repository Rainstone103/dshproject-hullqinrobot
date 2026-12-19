using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「Bot 突然不动了」的回归测试。
///
/// 现场故障：12:41 之后 27 分钟没有任何动作，只剩循环心跳。
/// 根因是判断「本回合是否已做过动作」的 key 只用了
/// 「手牌数 + 桌面组数 + 已摸张数」—— 摸一张又出一张，
/// 手牌数就回到原值，key 与上一回合相同，于是被当成
/// 「这回合已经做过」，之后每个 tick 都直接 return。
///
/// 修法：key 必须带回合号。
/// </summary>
public class LmStuckRegressionTests
{
    [Fact]
    public void ProbeReportsTurnNumber()
    {
        // 探针必须能从「第 49 回合」里读出回合号，
        // 否则 LmBot 拿不到 Turn，key 又退化成不可靠的三个计数
        var js = LmProbe.ProbeScript;

        Assert.Contains("turn", js);
        Assert.Contains(@"第\s*(\d+)\s*回合", js);
    }

    [Fact]
    public void SnapshotHasTurnField()
    {
        var snap = new LmSnapshot { Turn = 49 };

        Assert.Equal(49, snap.Turn);
    }

    [Fact]
    public void TurnDistinguishesRepeatedCounts()
    {
        // 这是现场那个局面：第 48 回合结束时手牌 22、桌面 38 组；
        // 第 49 回合摸一张又出一张，手牌又回到 22、桌面 38 组。
        // 三个计数完全相同 —— 只用计数判断就会永久卡住。
        var a = new LmSnapshot { Turn = 48, Hand = MakeHand(22), Board = MakeBoard(38) };
        var b = new LmSnapshot { Turn = 49, Hand = MakeHand(22), Board = MakeBoard(38) };

        Assert.Equal(a.Hand.Count, b.Hand.Count);
        Assert.Equal(a.Board.Count, b.Board.Count);

        // 带回合号的 key 必须不同
        Assert.NotEqual(KeyOf(a), KeyOf(b));
    }

    [Fact]
    public void SameTurnSameCountsIsSameKey()
    {
        // 同一回合内重复探测，key 应该一致（避免一回合做多次动作）
        var a = new LmSnapshot { Turn = 10, Hand = MakeHand(5), Board = MakeBoard(3) };
        var b = new LmSnapshot { Turn = 10, Hand = MakeHand(5), Board = MakeBoard(3) };

        Assert.Equal(KeyOf(a), KeyOf(b));
    }

    // ---------- 辅助 ----------

    /// <summary>复刻 LmBot 里 key 的构造方式。</summary>
    private static string KeyOf(LmSnapshot s) =>
        $"turn:{s.Turn}:{s.Hand.Count}:{s.Board.Count}:{s.Drawn}";

    private static List<LmTile> MakeHand(int n) =>
        Enumerable.Range(0, n).Select(i => new LmTile
        {
            Num = (i % 13) + 1,
            Color = (LmColor)((i % 4) + 1),
            Label = ((i % 13) + 1).ToString(),
            WildKind = LmWildKind.None
        }).ToList();

    private static List<LmBoardGroup> MakeBoard(int n) =>
        Enumerable.Range(0, n).Select(i => new LmBoardGroup { Index = i, Y = i * 10 }).ToList();
}
