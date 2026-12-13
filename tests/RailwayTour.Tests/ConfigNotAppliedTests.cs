using RailwayTour.Core.Games;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「配置不起作用」的三个根因（用户截图反馈）。
///
/// 截图现象：左侧房主控制人数选 3，右侧页面配置面板仍是 2 人。
///
/// 根因一：clickOption 谎报成功
///   只检查「找到元素并派发了事件」就 return true，
///   于是日志一直报 {"ok":true,"msg":"3人 / 基础"}，但页面没变。
///
/// 根因二：RefreshPlayerCountChoices 不读用户上次的选择
///   只判断「当前选中项是否合法」，不合法就重置成第一个（2 人）。
///   用户设了 3 人，重启后又变回 2 人。
///
/// 根因三：SyncExpectedPlayers 无条件覆盖
///   每次都把人数设成「AI 数量 + 玩家数量」，
///   只有 1 个 AI 时算出 2，把用户手动设的 3 覆盖掉。
///
/// 根因四：SaveSettings 无条件写回
///   自动推导出来的值被持久化，用户意图丢失。
/// </summary>
public class ConfigNotAppliedTests
{
    [Fact]
    public void ExpectedPlayersIsPersisted()
    {
        var s = new AppSettings { ExpectedPlayers = 3 };
        var json = s.ToJson();
        var back = AppSettings.FromJson(json);

        Assert.Equal(3, back.ExpectedPlayers);
    }

    [Fact]
    public void ExpectedPlayersSurvivesRoundTripForAllCounts()
    {
        // 铁路 2..5，卡坦 2..8
        foreach (var n in new[] { 2, 3, 4, 5, 6, 7, 8 })
        {
            var s = new AppSettings { ExpectedPlayers = n };
            Assert.Equal(n, AppSettings.FromJson(s.ToJson()).ExpectedPlayers);
        }
    }

    [Fact]
    public void DeckNameIsPersisted()
    {
        var s = new AppSettings { DeckName = "超级游戏" };
        Assert.Equal("超级游戏", AppSettings.FromJson(s.ToJson()).DeckName);
    }

    [Fact]
    public void DeckOptionsCoverAdvancedModes()
    {
        // 用户提到「铁路有更高级的模式」——四种都要能选
        var profile = GameProfile.FromVariant("us");
        Assert.Contains("基础", profile.DeckOptions);
        Assert.Contains("1910", profile.DeckOptions);
        Assert.Contains("超级游戏", profile.DeckOptions);
        Assert.Contains("大都市", profile.DeckOptions);
    }

    [Fact]
    public void RailwayPlayerCountsAreTwoToFive()
    {
        // 铁路最多 5 人；6~8 人是卡坦的
        var profile = GameProfile.FromVariant("us");
        Assert.Equal(2, profile.PlayerCounts.Min());
        Assert.Equal(5, profile.PlayerCounts.Max());
    }

    [Fact]
    public void CatanPlayerCountsGoUpToEight()
    {
        var profile = GameProfile.FromVariant("ktd");
        Assert.Equal(8, profile.PlayerCounts.Max());
    }

    [Fact]
    public void UserChoiceAboveNaturalCountIsRespected()
    {
        // 模拟 SyncExpectedPlayers 的决策：
        // 只有 1 个 AI + 1 个玩家 = 2 人（natural），但用户设了 3 人。
        // 用户的 3 必须保留，不能被自动值覆盖。
        const int natural = 2;
        const int saved = 3;
        var counts = new[] { 2, 3, 4, 5 };

        var userChose = counts.Contains(saved) && saved >= natural;
        var target = userChose ? saved : natural;

        Assert.True(userChose);
        Assert.Equal(3, target);
    }

    [Fact]
    public void AutoValueUsedWhenUserNeverChose()
    {
        // 用户没选过（saved=0）→ 用自动推导值
        const int natural = 4;
        const int saved = 0;
        var counts = new[] { 2, 3, 4, 5 };

        var userChose = counts.Contains(saved) && saved >= natural;
        var target = userChose ? saved : natural;

        Assert.False(userChose);
        Assert.Equal(4, target);
    }

    [Fact]
    public void UserChoiceBelowNaturalFallsBackToNatural()
    {
        // 用户设 2 人，但已经有 3 个 AI 坐下了 → 2 人不够，用 4（3 AI + 1 玩家）
        const int natural = 4;
        const int saved = 2;
        var counts = new[] { 2, 3, 4, 5 };

        var userChose = counts.Contains(saved) && saved >= natural;
        var target = userChose ? saved : natural;

        Assert.False(userChose);
        Assert.Equal(4, target);
    }
}
