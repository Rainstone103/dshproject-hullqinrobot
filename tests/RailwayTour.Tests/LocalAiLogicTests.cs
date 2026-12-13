using System.Diagnostics;
using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 内置 AI 的「逻辑 + 调度」问题（用户截图：本地 AI 84 分输给真人 102 分）。
///
/// 截图数据：
///   玩家1（本地 AI）：铁路 51，车票 33，奖励 0，总分 84，完成 2，最长 21
///   你（真人）：      铁路 67，车票 25，奖励 10，总分 102，完成 3，最长 33
///
/// 差距拆解：
///   · 铁路分 51 vs 67  → AI 修得少（车卡没花出去）
///   · 车票分 33 vs 25  → AI 车票分反而高，说明选票策略没问题
///   · 奖励 0 vs 10     → **最长铁路奖励完全没拿到**，这是纯亏的 10 分
///   · 完成 2 vs 3      → AI 少完成一张
///
/// 关键结论：AI 输在「最长铁路」这个 10 分奖励上，
/// 而且 LongestChain 是 DFS 穷举，对每条候选路都跑一遍，存在调度性能风险。
/// </summary>
public class LocalAiLogicTests
{
    // ---------- 性能：LongestChain 不能指数爆炸 ----------

    [Fact]
    public void LongestChainIsFastOnRealisticMap()
    {
        // 构造一条长链（40 个城市），模拟真实中后期局面
        var snap = BuildChain(40, owner: 1);

        var sw = Stopwatch.StartNew();
        var len = RoutePlanner.LongestChain(snap);
        sw.Stop();

        Assert.True(len >= 39, $"最长链算错了：{len}");
        Assert.True(sw.ElapsedMilliseconds < 300,
            $"LongestChain 耗时 {sw.ElapsedMilliseconds}ms，太慢（真实地图会更慢）");
    }

    [Fact]
    public void PickNextRouteDoesNotBlowUp()
    {
        // 40 条链 + 60 条干扰路线，模拟 100 条路的真实地图。
        // 关键是**不能卡住**：LongestChainAfter 以前对每条候选路跑一次
        // 完整 DFS 穷举，100 条路会指数爆炸。
        var snap = BuildChain(40, owner: 1);
        AddNoise(snap, 60, owner: 2);

        var sw = Stopwatch.StartNew();
        var plan = RoutePlanner.BuildPlan(snap);
        var elapsed = sw.ElapsedMilliseconds;
        sw.Stop();

        Assert.True(elapsed < 3000,
            $"BuildPlan 耗时 {elapsed}ms，AI 会卡住");

        // 没有车票时 plan 可以为空，这是合法结果（不该崩，也不该卡）
        Assert.NotNull(plan);
    }

    // ---------- 逻辑：要主动争取最长铁路奖励 ----------

    [Fact]
    public void LongestChainCountsOwnRoutesOnly()
    {
        // 对手的路不能算进我的最长链
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true });
        snap.Seats.Add(new PlayerSeat { Seat = 2 });

        AddRoute(snap, 1, "A", "B", 3, owner: 1);
        AddRoute(snap, 2, "B", "C", 3, owner: 1);
        AddRoute(snap, 3, "C", "D", 3, owner: 2);   // 对手的

        var len = RoutePlanner.LongestChain(snap);
        Assert.Equal(6, len);   // 只有 A-B + B-C
    }

    [Fact]
    public void LongestChainHandlesEmpty()
    {
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true });

        Assert.Equal(0, RoutePlanner.LongestChain(snap));
    }

    [Fact]
    public void LongestChainAfterPrefersExtendingRoute()
    {
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true });
        AddRoute(snap, 1, "A", "B", 3, owner: 1);
        AddRoute(snap, 2, "B", "C", 3, owner: 1);

        var baseLen = RoutePlanner.LongestChain(snap);

        // 接在 C 上：能延长
        var extend = new Route { Id = 10, CityA = "C", CityB = "D", Length = 4, Color = TrainColor.Unknown, RawLabel = "C—D" };
        // 孤立的：不能延长
        var isolated = new Route { Id = 11, CityA = "X", CityB = "Y", Length = 4, Color = TrainColor.Unknown, RawLabel = "X—Y" };

        Assert.True(RoutePlanner.LongestChainAfter(snap, extend) > baseLen);
        Assert.Equal(baseLen, RoutePlanner.LongestChainAfter(snap, isolated));
    }

    // ---------- 构造辅助 ----------

    private static GameSnapshot BuildChain(int cityCount, int owner)
    {
        var snap = new GameSnapshot { RoomId = "t" };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true });
        snap.Seats.Add(new PlayerSeat { Seat = 2 });

        for (var i = 0; i < cityCount - 1; i++)
            AddRoute(snap, i + 1, $"C{i}", $"C{i + 1}", 3, owner);

        return snap;
    }

    private static void AddNoise(GameSnapshot snap, int count, int owner)
    {
        var id = 1000;
        for (var i = 0; i < count; i++)
            AddRoute(snap, id++, $"N{i}", $"N{i + 1}", 2, owner);
    }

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
