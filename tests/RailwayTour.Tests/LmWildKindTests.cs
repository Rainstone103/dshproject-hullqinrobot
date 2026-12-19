using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 四种百搭的规则测试。
///
/// 背景：豪华版有四种百搭，规则完全不同。之前把所有非数字牌
/// 都当成「传统百搭」，结果算出 `5 6 7 8 10 11 🪞 🪞` 这种非法牌组，
/// 页面直接红框拒绝。
///
///   传统 🌝  代替任意一张牌
///   双重 ⏩  顺组里顶两张连续数字；群组里代表两张同数字不同色
///   变色 🌓  只用于顺组，且前后两张颜色必须不同
///   镜像 🪞  置于中央，左右完全镜像对称，数值 0
/// </summary>
public class LmWildKindTests
{
    // ---------- 镜像卡：现场那个非法例子 ----------

    [Fact]
    public void MirrorCannotBeUsedAsPlainWild()
    {
        // 现场截图：5 6 7 8 10 11 🪞 🪞
        // 这是 Bot 把镜像卡当普通百搭算出来的，必须判非法
        var tiles = new List<LmTile>
        {
            N(5, LmColor.Blue), N(6, LmColor.Blue), N(7, LmColor.Blue),
            N(8, LmColor.Blue), N(10, LmColor.Blue), N(11, LmColor.Blue),
            M(), M()
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("镜像", why);
    }

    [Fact]
    public void MirrorRunSymmetricIsValid()
    {
        // 3 4 [🪞] 4 3 —— 合法顺组镜像
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Blue), N(4, LmColor.Blue),
            M(),
            N(4, LmColor.Blue), N(3, LmColor.Blue)
        };

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void MirrorRunAsymmetricIsInvalid()
    {
        // 3 4 [🪞] 5 6 —— 左右不对称
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Blue), N(4, LmColor.Blue),
            M(),
            N(5, LmColor.Blue), N(6, LmColor.Blue)
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("不对称", why);
    }

    [Fact]
    public void MirrorUnevenSidesIsInvalid()
    {
        // 左边 2 张、右边 1 张
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Blue), N(4, LmColor.Blue),
            M(),
            N(4, LmColor.Blue)
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("张数", why);
    }

    [Fact]
    public void MirrorSetSymmetricIsValid()
    {
        // 3红 3蓝 [🪞] 3红 3蓝 —— 群组镜像，左右同数字同色序
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Red), N(3, LmColor.Blue),
            M(),
            N(3, LmColor.Red), N(3, LmColor.Blue)
        };

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void TwoMirrorsInOneGroupIsInvalid()
    {
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Blue), N(4, LmColor.Blue),
            M(), M(),
            N(4, LmColor.Blue), N(3, LmColor.Blue)
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("最多一张", why);
    }

    [Fact]
    public void MirrorScoresZero()
    {
        // 镜像卡数值记 0
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Blue), N(4, LmColor.Blue), M(),
            N(4, LmColor.Blue), N(3, LmColor.Blue)
        };

        // 真牌 3+4+4+3 = 14，镜像 0 分
        Assert.Equal(14, LmRules.Score(tiles));
    }

    // ---------- 传统百搭 ----------

    [Fact]
    public void NormalWildFillsGap()
    {
        // 5 6 [🌝] 8 → 5 6 7 8
        var tiles = new List<LmTile>
        {
            N(5, LmColor.Red), N(6, LmColor.Red), W(LmWildKind.Normal), N(8, LmColor.Red)
        };

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void NormalWildExtendsEnd()
    {
        // 5 6 7 [🌝] → 5 6 7 8
        var tiles = new List<LmTile>
        {
            N(5, LmColor.Red), N(6, LmColor.Red), N(7, LmColor.Red), W(LmWildKind.Normal)
        };

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    // ---------- 双重百搭 ----------

    [Fact]
    public void DoubleWildCoversTwoConsecutive()
    {
        // 5 6 [⏩] 9 → 5 6 7 8 9（双重顶 7、8 两张）
        var tiles = new List<LmTile>
        {
            N(5, LmColor.Red), N(6, LmColor.Red), W(LmWildKind.Double), N(9, LmColor.Red)
        };

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    // ---------- 变色百搭 ----------

    [Fact]
    public void ColorChangeWildInRunIsAccepted()
    {
        // 3红 4红 [🌓] 6蓝 7蓝 —— 变色卡两侧颜色不同，合法
        var tiles = new List<LmTile>
        {
            N(3, LmColor.Red), N(4, LmColor.Red),
            W(LmWildKind.ColorChange),
            N(6, LmColor.Blue), N(7, LmColor.Blue)
        };

        Assert.True(LmRules.IsValidGroup(tiles, out var why), why);
    }

    [Fact]
    public void ColorChangeWildWithSameColorSidesIsInvalid()
    {
        // 现场截图：10红 12红 13红 [🌓] 被页面红框拒绝。
        // 变色卡两侧必须颜色不同，全红就没意义。
        var tiles = new List<LmTile>
        {
            N(10, LmColor.Red), N(12, LmColor.Red), N(13, LmColor.Red),
            W(LmWildKind.ColorChange)
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("颜色", why);
    }

    [Fact]
    public void ColorChangeWildAllRedInMiddleIsInvalid()
    {
        // 10红 [🌓] 12红 13红 —— 两侧都是红，同样非法
        var tiles = new List<LmTile>
        {
            N(10, LmColor.Red),
            W(LmWildKind.ColorChange),
            N(12, LmColor.Red), N(13, LmColor.Red)
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("颜色", why);
    }

    [Fact]
    public void ColorChangeWildWithEmptySideIsInvalid()
    {
        // [🌓] 10红 11红 12红 —— 变色卡贴边，左侧没有牌可变色
        var tiles = new List<LmTile>
        {
            W(LmWildKind.ColorChange),
            N(10, LmColor.Red), N(11, LmColor.Red), N(12, LmColor.Red)
        };

        Assert.False(LmRules.IsValidGroup(tiles, out var why));
        Assert.Contains("两侧", why);
    }

    // ---------- 辅助 ----------

    private static LmTile N(int num, LmColor color) => new()
    {
        Num = num,
        Color = color,
        Label = num.ToString(),
        WildKind = LmWildKind.None
    };

    private static LmTile W(LmWildKind kind) => new()
    {
        Num = 0,
        Color = LmColor.Wild,
        Wild = true,
        WildKind = kind,
        Label = kind switch
        {
            LmWildKind.Double => "⏩",
            LmWildKind.ColorChange => "🌓",
            LmWildKind.Mirror => "🪞",
            _ => "🌝"
        }
    };

    private static LmTile M() => W(LmWildKind.Mirror);
}
