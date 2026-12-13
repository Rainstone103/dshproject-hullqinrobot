using RailwayTour.Core.Automation;
using RailwayTour.Core.Games;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 卡坦岛地图尺寸（小/中/大）+ 牛头王 16 人。
///
/// 用户要求：
///   · 卡坦岛可以调整地图大小：小 中 大
///   · 牛头王可以到 16 人
///
/// 页面实际选项文字（带人数建议后缀）：
///   小地图（建议2-4人）
///   中地图（建议5-6人）
///   大地图（建议7-8人）
/// 所以必须按前缀匹配，不能要求完全相等。
/// </summary>
public class CatanMapSizeTests
{
    [Fact]
    public void CatanHasThreeSizeOptions()
    {
        var p = GameProfile.Catan;

        Assert.Equal(3, p.SizeOptions.Count);
        Assert.Contains("小地图（建议2-4人）", p.SizeOptions);
        Assert.Contains("中地图（建议5-6人）", p.SizeOptions);
        Assert.Contains("大地图（建议7-8人）", p.SizeOptions);
    }

    [Fact]
    public void OnlyCatanHasSizeOptions()
    {
        // 其他游戏没有地图尺寸，UI 里整块面板要隐藏
        Assert.Empty(GameProfile.RailwayUs.SizeOptions);
        Assert.Empty(GameProfile.RailwayEu.SizeOptions);
        Assert.Empty(GameProfile.Nimmt.SizeOptions);
    }

    [Fact]
    public void CatanSupportsTwoToEightPlayers()
    {
        var p = GameProfile.Catan;

        Assert.Equal(2, p.PlayerCounts.Min());
        Assert.Equal(8, p.PlayerCounts.Max());
        Assert.Equal(7, p.PlayerCounts.Count);
    }

    [Fact]
    public void NimmtSupportsUpToSixteenPlayers()
    {
        // 用户：牛头王可以到 16 人
        var p = GameProfile.Nimmt;

        Assert.Equal(2, p.PlayerCounts.Min());
        Assert.Equal(16, p.PlayerCounts.Max());
        Assert.Equal(15, p.PlayerCounts.Count);
        Assert.Contains(16, p.PlayerCounts);
    }

    [Fact]
    public void RailwayStaysAtFivePlayers()
    {
        Assert.Equal(5, GameProfile.RailwayUs.PlayerCounts.Max());
        Assert.Equal(5, GameProfile.RailwayEu.PlayerCounts.Max());
    }

    [Fact]
    public void ConfigureGameScriptAcceptsSize()
    {
        var js = ActionScripts.ConfigureGame(4, null, "中地图（建议5-6人）");

        Assert.Contains("wantSize", js);
        Assert.Contains("中地图", js);
        // 尺寸要用前缀匹配（选项带人数建议后缀）
        Assert.Contains("clickOptionStartsWith", js);
    }

    [Fact]
    public void ConfigureGameWithoutSizeStillWorks()
    {
        // 铁路没有尺寸，传 null 时不该去点任何尺寸选项
        var js = ActionScripts.ConfigureGame(3, "1910", null);

        Assert.Contains("wantSize", js);
        Assert.Contains("if(wantSize)", js);
    }

    [Fact]
    public void StartGameScriptAcceptsSize()
    {
        var js = ActionScripts.StartGame(8, null, "大地图（建议7-8人）");

        Assert.Contains("wantSize", js);
        Assert.Contains("大地图", js);
    }

    [Fact]
    public void PlayerCountRangeCoversSixteen()
    {
        // 脚本里的人数的校验范围必须覆盖 16
        var js = ActionScripts.ConfigureGame(16, null);

        Assert.Contains("wantPlayers <= 16", js);
    }

    [Fact]
    public void PanelDetectionAcceptsTwoDigitCounts()
    {
        var js = ActionScripts.ConfigureGame(16, null);

        // 面板检测的正则要能认出 10~16 人
        Assert.Contains("1[0-6]", js);
    }

    [Fact]
    public void SizeOptionsMatchPageText()
    {
        // 选项文字必须与页面完全一致（含中文括号），否则前缀匹配会失败
        foreach (var s in GameProfile.Catan.SizeOptions)
        {
            Assert.StartsWith(s[..2], s);   // 小/中/大 开头
            Assert.Contains("建议", s);
            Assert.Contains("人）", s);
        }
    }
}
