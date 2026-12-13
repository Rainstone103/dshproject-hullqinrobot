using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 卡坦岛「最长道路」+2 分。
///
/// 用户提醒：卡坦岛最长的路也加分，规划时也要考虑。
/// 之前 CatanBrain 只在注释里提了一句，实际选路完全不看它。
/// </summary>
public class CatanLongestRoadTests
{
    private static CatanBuilding Road(int x, int y, bool mine = true) =>
        new() { X = x, Y = y, IsMine = mine };

    private static CatanSnapshot Empty()
        => new() { Phase = "Playing" };

    /// <summary>沿一条直线摆 n 条路，间隔 20px（相邻即相连）。</summary>
    private static void AddChain(CatanSnapshot s, int n, bool mine = true, int startX = 0, int y = 0)
    {
        for (var i = 0; i < n; i++)
            s.Roads.Add(Road(startX + i * 20, y, mine));
    }

    [Fact]
    public void CountsConsecutiveRoads()
    {
        var s = Empty();
        AddChain(s, 4);

        Assert.Equal(4, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void IgnoresDisconnectedSegments()
    {
        var s = Empty();
        AddChain(s, 3, startX: 0);
        AddChain(s, 2, startX: 500);   // 远处另一段

        // 最长是 3，不是 5
        Assert.Equal(3, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void IgnoresOpponentRoads()
    {
        var s = Empty();
        AddChain(s, 2, mine: true);
        AddChain(s, 6, mine: false, startX: 300);

        Assert.Equal(2, CatanLongestRoad.Length(s));
    }

    [Fact]
    public void NeedsFiveForBonus()
    {
        var s = Empty();
        AddChain(s, 4);

        Assert.False(CatanLongestRoad.HasBonus(s));
        Assert.Equal(1, CatanLongestRoad.MissingForBonus(s));

        s.Roads.Add(Road(80, 0));   // 第 5 条接上

        Assert.Equal(5, CatanLongestRoad.Length(s));
        Assert.True(CatanLongestRoad.HasBonus(s));
        Assert.Equal(0, CatanLongestRoad.MissingForBonus(s));
    }

    [Fact]
    public void ExtendingChainGivesGain()
    {
        var s = Empty();
        AddChain(s, 3);   // x = 0,20,40

        // 接在末端（x=60）→ 延长
        Assert.Equal(1, CatanLongestRoad.GainFrom(s, 60, 0));

        // 远处单独开一段 → 不延长
        Assert.Equal(0, CatanLongestRoad.GainFrom(s, 800, 800));
    }

    [Fact]
    public void LengthAfterIncludesNewRoad()
    {
        var s = Empty();
        AddChain(s, 2);

        Assert.Equal(2, CatanLongestRoad.Length(s));
        Assert.Equal(3, CatanLongestRoad.LengthAfter(s, 40, 0));
    }

    [Fact]
    public void BonusRequiresLeading()
    {
        var s = Empty();
        AddChain(s, 5, mine: true);

        // 对手 7 条 → 我没领先
        AddChain(s, 7, mine: false, startX: 600);

        Assert.False(CatanLongestRoad.HasBonus(s));
    }

    [Fact]
    public void EmptyBoardIsZero()
    {
        var s = Empty();
        Assert.Equal(0, CatanLongestRoad.Length(s));
        Assert.False(CatanLongestRoad.HasBonus(s));
        Assert.Equal(5, CatanLongestRoad.MissingForBonus(s));
    }

    [Fact]
    public void PromptShowsLongestRoadProgress()
    {
        var s = Empty();
        AddChain(s, 3);

        var prompt = CatanPromptBuilder.BuildUserPrompt(s);

        Assert.Contains("最长道路", prompt);
        Assert.Contains("还差 2 条", prompt);
    }

    [Fact]
    public void PromptExplainsLongestRoadIsWorthTwoVillages()
    {
        var p = CatanPromptBuilder.SystemPrompt;

        Assert.Contains("最长道路", p);
        Assert.Contains("+2 分", p);
        Assert.Contains("≥5 条", p);
    }
}
