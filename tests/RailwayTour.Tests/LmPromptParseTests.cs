using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 拉密接在线模型后的解析与校验测试。
///
/// 背景：LmBot 里原来 _ai 只赋值、从不调用，LmPromptBuilder 也没人用 ——
/// 选了在线模型实际跑的还是本地算法。补上之后必须保证：
///   1. 模型输出能解析（它经常包 ```json 围栏或说废话）
///   2. 模型给了非法方案要能识别出来（否则被页面反复拒绝、Bot 卡死）
/// </summary>
public class LmPromptParseTests
{
    [Fact]
    public void ParsesPlainJson()
    {
        var act = LmPromptBuilder.Parse("""
            {"action":"PlaceTiles","groups":[[{"num":3,"color":"red"},{"num":4,"color":"red"},{"num":5,"color":"red"}]],"reasoning":"顺组"}
            """);

        Assert.NotNull(act);
        Assert.Equal("PlaceTiles", act!.Action);
        Assert.Single(act.Groups);
        Assert.Equal(3, act.Groups[0].Count);
        Assert.Equal(LmColor.Red, act.Groups[0][0].Color);
    }

    [Fact]
    public void ParsesJsonInsideCodeFence()
    {
        // 模型最常见的输出形态
        var act = LmPromptBuilder.Parse("""
            好的，这一手应该出顺组：
            ```json
            {"action":"PlaceTiles","groups":[[{"num":7,"color":"blue"},{"num":8,"color":"blue"},{"num":9,"color":"blue"}]]}
            ```
            希望有帮助！
            """);

        Assert.NotNull(act);
        Assert.Equal("PlaceTiles", act!.Action);
        Assert.Equal(7, act.Groups[0][0].Num);
    }

    [Fact]
    public void ParsesDrawTile()
    {
        var act = LmPromptBuilder.Parse("""{"action":"DrawTile","reasoning":"凑不出"}""");

        Assert.NotNull(act);
        Assert.Equal("DrawTile", act!.Action);
        Assert.Empty(act.Groups);
    }

    [Fact]
    public void ParsesWildFlag()
    {
        var act = LmPromptBuilder.Parse("""
            {"action":"PlaceTiles","groups":[[{"num":10,"color":"red"},{"num":12,"color":"red"},{"wild":true}]]}
            """);

        Assert.NotNull(act);
        var wild = act!.Groups[0][2];
        Assert.True(wild.Wild);
        Assert.Equal(LmColor.Wild, wild.Color);
    }

    [Fact]
    public void ReturnsNullOnGarbage()
    {
        // 解析不了就返回 null，调用方退回本地算法 —— 不能卡死
        Assert.Null(LmPromptBuilder.Parse("我觉得应该出红色的牌"));
        Assert.Null(LmPromptBuilder.Parse(""));
        Assert.Null(LmPromptBuilder.Parse(null));
        Assert.Null(LmPromptBuilder.Parse("{不是合法json}"));
    }

    [Fact]
    public void ReturnsNullWhenActionMissing()
    {
        Assert.Null(LmPromptBuilder.Parse("""{"groups":[]}"""));
    }

    [Fact]
    public void ModelPlanWithIllegalGroupIsDetectable()
    {
        // 模型常给出「看起来合理但实际非法」的组合。
        // 这些必须能被 IsValidGroup 抓出来，否则会被页面反复拒绝。
        var bad = new List<LmTile>
        {
            N(3, LmColor.Red), N(5, LmColor.Red), N(7, LmColor.Red)   // 不连续
        };

        Assert.False(LmRules.IsValidGroup(bad, out _));

        var badSet = new List<LmTile>
        {
            N(5, LmColor.Red), N(5, LmColor.Red), N(5, LmColor.Blue)  // 颜色重复
        };

        Assert.False(LmRules.IsValidGroup(badSet, out _));
    }

    [Fact]
    public void ModelPlanMustPassBreakIceThreshold()
    {
        // 破冰要求合计 ≥30 分。模型给个小组合必须被拦下来。
        var small = new List<LmTile>
        {
            N(3, LmColor.Red), N(4, LmColor.Red), N(5, LmColor.Red)
        };

        Assert.True(LmRules.IsValidGroup(small, out _));
        Assert.True(LmRules.Score(small) < LmRules.BreakIceThreshold);
    }

    private static LmTile N(int num, LmColor color) => new()
    {
        Num = num,
        Color = color,
        Label = num.ToString(),
        WildKind = LmWildKind.None
    };
}
