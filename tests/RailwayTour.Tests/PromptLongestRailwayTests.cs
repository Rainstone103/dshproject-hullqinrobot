using System.Diagnostics;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// Prompt 里必须告诉模型「我 vs 对手」的最长铁路差距。
///
/// 只写「最长铁路 +10 分」模型不会主动去抢（实战已证明：
/// 本地 AI 最长 21 节、奖励 0，真人 33 节拿满 10 分）。
/// 必须给出具体差距和「那 10 分在谁手里」，模型才会行动。
/// </summary>
public class PromptLongestRailwayTests
{
    [Fact]
    public void PromptShowsMyChainAndOpponentChain()
    {
        var snap = NewSnap();
        // 我：A-B-C = 4 节
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 1);
        // 对手：X-Y-Z-W = 9 节
        AddRoute(snap, 3, "X", "Y", 3, owner: 2);
        AddRoute(snap, 4, "Y", "Z", 3, owner: 2);
        AddRoute(snap, 5, "Z", "W", 3, owner: 2);

        var prompt = PromptBuilder.BuildUserPrompt(snap, myRoutes: MyRouteDict(snap));

        Assert.Contains("【最长铁路】", prompt);
        Assert.Contains("我的最长连续铁路：4 节", prompt);
        Assert.Contains("对手最长：9 节", prompt);
        Assert.Contains("落后", prompt);
    }

    [Fact]
    public void PromptTellsToDefendWhenLeading()
    {
        var snap = NewSnap();
        AddRoute(snap, 1, "A", "B", 3, owner: 1);
        AddRoute(snap, 2, "B", "C", 3, owner: 1);
        AddRoute(snap, 3, "X", "Y", 1, owner: 2);

        var prompt = PromptBuilder.BuildUserPrompt(snap, myRoutes: MyRouteDict(snap));

        Assert.Contains("领先", prompt);
        Assert.Contains("守住", prompt);
    }

    [Fact]
    public void PromptGivesConcreteGapWhenBehind()
    {
        var snap = NewSnap();
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 3, "X", "Y", 5, owner: 2);
        AddRoute(snap, 4, "Y", "Z", 5, owner: 2);

        var prompt = PromptBuilder.BuildUserPrompt(snap, myRoutes: MyRouteDict(snap));

        // 必须说出具体差几节，否则模型不知道要修多少
        Assert.Contains("落后 8 节", prompt);
    }

    [Fact]
    public void SystemPromptDemandsActivelyChasingBonus()
    {
        var sys = PromptBuilder.SystemPrompt;

        Assert.Contains("主动争取", sys);
        Assert.Contains("10 分", sys);
        // 要明确「车票规划完之后继续延伸」
        Assert.Contains("延伸", sys);
    }

    [Fact]
    public void PromptComputesChainsFast()
    {
        // 40 条长链 + 60 条干扰，Prompt 生成不能卡
        var snap = NewSnap();
        for (var i = 0; i < 39; i++)
            AddRoute(snap, i + 1, $"C{i}", $"C{i + 1}", 3, owner: 1);
        for (var i = 0; i < 60; i++)
            AddRoute(snap, 1000 + i, $"N{i}", $"N{i + 1}", 2, owner: 2);

        var sw = Stopwatch.StartNew();
        var prompt = PromptBuilder.BuildUserPrompt(snap, myRoutes: MyRouteDict(snap));
        sw.Stop();

        Assert.Contains("【最长铁路】", prompt);
        Assert.True(sw.ElapsedMilliseconds < 2000,
            $"Prompt 生成耗时 {sw.ElapsedMilliseconds}ms，AI 会卡");
    }

    // ---------- 辅助 ----------

    private static GameSnapshot NewSnap()
    {
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true, Occupied = true, HandCount = 10, TrainCars = 40 });
        snap.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true, HandCount = 10, TrainCars = 40 });
        return snap;
    }

    private static Dictionary<int, string> MyRouteDict(GameSnapshot snap)
        => snap.Routes
            .Where(r => r.OwnerSeat == 1)
            .ToDictionary(r => r.Id, r => r.ToString());

    private static void AddRoute(GameSnapshot snap, int id, string a, string b, int len, int owner)
    {
        snap.Routes.Add(new Route
        {
            Id = id,
            CityA = a,
            CityB = b,
            Length = len,
            Color = TrainColor.Unknown,
            RawLabel = $"{a}—{b}",
            OwnerSeat = owner,
            ParallelCount = 1
        });
    }
}
