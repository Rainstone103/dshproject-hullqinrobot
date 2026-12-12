using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 弃牌（掷出 7 且手牌超 7 张）。
///
/// 用户截图里的真实卡死：页面显示「请选择丢弃的资源卡: 0/9」，
/// 但 AI 完全不知道这一步，一直卡在「移动强盗」上刷日志。
///
/// 规则：弃到剩一半（向下取整），也就是弃 ceil(手牌/2) 张。
/// 需求（用户原话）：「ai要选择一半的卡弃牌」。
/// </summary>
public class CatanDiscardTests
{
    private static CatanSnapshot Snap(int lumber, int brick, int wool, int grain, int ore, int need)
    {
        return new CatanSnapshot
        {
            Phase = "Discarding",
            MustDiscard = true,
            DiscardNeed = need,
            IsMyTurn = true,
            Resources = new CatanResources
            {
                Lumber = lumber,
                Brick = brick,
                Wool = wool,
                Grain = grain,
                Ore = ore
            }
        };
    }

    [Fact]
    public void DiscardsExactlyTheRequiredCount()
    {
        // 9 张手牌 → 弃 4 张（9/2 向下取整）
        var snap = Snap(3, 2, 2, 1, 1, need: 4);

        var action = CatanBrain.Decide(snap);

        Assert.NotNull(action);
        Assert.Equal(CatanOp.DiscardResource, action!.Op);
        Assert.NotNull(action.DiscardCounts);
        Assert.Equal(4, action.DiscardCounts!.Sum());
    }

    [Fact]
    public void DiscardsFromMostAbundantFirst()
    {
        // 木 5、砖 1、羊 1、麦 1、矿 1，弃 4 张 → 应该全从木里丢
        var snap = Snap(5, 1, 1, 1, 1, need: 4);

        var action = CatanBrain.Decide(snap);
        var counts = action!.DiscardCounts!;

        Assert.Equal(4, counts[0]);   // 木
        Assert.Equal(0, counts[1]);   // 砖
        Assert.Equal(0, counts[2]);   // 羊
        Assert.Equal(0, counts[3]);   // 麦
        Assert.Equal(0, counts[4]);   // 矿
    }

    [Fact]
    public void NeverDiscardsMoreThanHeld()
    {
        // 各 1 张共 5 张，但要求弃 9 张（异常情况）→ 最多弃 5 张
        var snap = Snap(1, 1, 1, 1, 1, need: 9);

        var action = CatanBrain.Decide(snap);
        var counts = action!.DiscardCounts!;

        Assert.Equal(5, counts.Sum());
        for (var i = 0; i < 5; i++) Assert.Equal(1, counts[i]);
    }

    [Fact]
    public void SpreadsDiscardWhenAllEqual()
    {
        // 各 2 张共 10 张，弃 5 张 → 平均摊开，每种 1 张
        var snap = Snap(2, 2, 2, 2, 2, need: 5);

        var action = CatanBrain.Decide(snap);
        var counts = action!.DiscardCounts!;

        Assert.Equal(5, counts.Sum());
        Assert.All(counts, c => Assert.Equal(1, c));
    }

    [Fact]
    public void DiscardTakesPriorityOverEverything()
    {
        // 即使能掷骰子，也必须先弃牌
        var snap = Snap(4, 4, 2, 1, 0, need: 5);
        snap.CanRoll = true;
        snap.CanEnd = true;
        snap.CanBuildRoad = true;

        var action = CatanBrain.Decide(snap);

        Assert.Equal(CatanOp.DiscardResource, action!.Op);
    }

    [Fact]
    public void NoDiscardActionWhenNotRequired()
    {
        var snap = Snap(1, 1, 0, 0, 0, need: 0);
        snap.MustDiscard = false;
        snap.Phase = "Playing";
        snap.CanRoll = true;

        var action = CatanBrain.Decide(snap);

        Assert.NotEqual(CatanOp.DiscardResource, action?.Op);
    }

    [Fact]
    public void ProbeDetectsDiscardPhase()
    {
        var js = CatanProbe.ProbeScript;

        Assert.Contains("mustDiscard", js);
        Assert.Contains("丢弃的资源卡", js);
        Assert.Contains("Discarding", js);
        Assert.Contains("DiscardResource", js);
    }

    [Fact]
    public void DiscardScriptTargetsKtdCards()
    {
        var script = CatanScripts.DiscardResources(new[] { 2, 1, 0, 1, 0 });

        // 资源卡是 .ktd-card，颜色靠 ktd-card-rN 区分
        Assert.Contains("ktd-card", script);
        Assert.Contains("ktd-card-r", script);
        Assert.Contains("确认", script);
        Assert.Contains("realClick", script);
    }

    [Fact]
    public void DiscardScriptCarriesCounts()
    {
        var script = CatanScripts.DiscardResources(new[] { 3, 0, 1, 0, 0 });

        // 三个 3 和 1 要真的出现在脚本里
        Assert.Contains("[3,0,1,0,0]", script.Replace(" ", ""));
    }

    [Fact]
    public void SnapshotCarriesDiscardFields()
    {
        var json = """
        {
          "mustDiscard": true,
          "discardNeed": 4,
          "discardPicked": 0,
          "discardHint": "请选择丢弃的资源卡: 0/4"
        }
        """;

        var probe = System.Text.Json.JsonSerializer.Deserialize<CatanProbeResult>(json, ProbeJson.Options);

        Assert.NotNull(probe);
        Assert.True(probe!.MustDiscard);
        Assert.Equal(4, probe.DiscardNeed);
        Assert.Equal(0, probe.DiscardPicked);
        Assert.Contains("0/4", probe.DiscardHint);

        var snap = probe.ToSnapshot();
        Assert.True(snap.MustDiscard);
        Assert.Equal(4, snap.DiscardNeed);
    }
}
