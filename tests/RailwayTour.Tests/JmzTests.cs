using RailwayTour.Core.Ai;
using RailwayTour.Core.Games;
using RailwayTour.Core.Models;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 截码战测试。
///
/// 关键约束（用户明确要求）：**截码战不支持本地模型**。
/// 这游戏是语言联想，本地算法只能给「关键词前两个字」这种废线索，
/// 结果是队友解不出、自己误传两次直接输。
/// 所以必须在三层都拦住：
///   1. GameProfile.RequiresLlm = true
///   2. App 启动时校验模型池里有没有在线模型
///   3. Bot 内部拒绝本地算法，不降级
/// </summary>
public class JmzTests
{
    // ---------- 不支持本地模型 ----------

    [Fact]
    public void JmzRequiresLlm()
    {
        Assert.True(GameProfile.Jmz.RequiresLlm);
    }

    [Fact]
    public void OtherGamesDoNotRequireLlm()
    {
        // 拉密是纯逻辑游戏，本地规则引擎能算
        Assert.False(GameProfile.Lm.RequiresLlm);
        Assert.False(GameProfile.RailwayUs.RequiresLlm);
        Assert.False(GameProfile.Catan.RequiresLlm);
        Assert.False(GameProfile.Nimmt.RequiresLlm);
    }

    [Fact]
    public void LocalModelIsDetected()
    {
        // LocalBrain.IsLocal 必须能识别本地算法，
        // 否则 PickModelForNewSlot 会把它分给截码战
        var local = LocalBrain.CreateEndpoint();
        Assert.True(LocalBrain.IsLocal(local));
    }

    [Fact]
    public void OnlineModelIsNotLocal()
    {
        var online = new ApiEndpoint
        {
            Id = "test",
            Name = "测试",
            Provider = "DeepSeek",
            BaseUrl = "https://api.deepseek.com",
            ApiKey = "x",
            Model = "deepseek-chat"
        };
        Assert.False(LocalBrain.IsLocal(online));
    }

    // ---------- 游戏注册 ----------

    [Fact]
    public void JmzIsRegistered()
    {
        Assert.Contains(GameProfile.Jmz, GameProfile.All);
        Assert.Equal("https://game.hullqin.cn/jmz", GameProfile.Jmz.BaseUrl);
    }

    [Fact]
    public void JmzPlayerCountsAreFourToEight()
    {
        // 截码战必须双队：最少 2v2 = 4 人
        Assert.Equal(4, GameProfile.Jmz.PlayerCounts.Min());
        Assert.Equal(8, GameProfile.Jmz.PlayerCounts.Max());
    }

    [Fact]
    public void JmzVariantRoundTrips()
    {
        Assert.Equal(GameKind.Jmz, GameProfile.FromVariant("jmz").Kind);
        Assert.Equal(GameKind.Lm, GameProfile.FromVariant("lm").Kind);
    }

    // ---------- 队伍与座位 ----------

    [Fact]
    public void OddSeatsAreRedTeam()
    {
        var snap = NewSnap();
        snap.Seats.Add(new JmzSeat { Seat = 1, Occupied = true, IsMe = true, Team = "red" });
        snap.Seats.Add(new JmzSeat { Seat = 2, Occupied = true, Team = "blue" });
        snap.Seats.Add(new JmzSeat { Seat = 3, Occupied = true, Team = "red" });
        snap.Seats.Add(new JmzSeat { Seat = 4, Occupied = true, Team = "blue" });

        Assert.Equal(2, snap.Seats.Count(s => s.Team == "red"));
        Assert.Equal(2, snap.Seats.Count(s => s.Team == "blue"));
    }

    [Fact]
    public void MyCluesFollowsTeam()
    {
        var snap = NewSnap();
        snap.MyTeam = "red";
        snap.Clues.Red = new List<string> { "a", "b", "c" };
        snap.Clues.Blue = new List<string> { "x", "y", "z" };

        Assert.Equal(new[] { "a", "b", "c" }, snap.MyClues);
        Assert.Equal(new[] { "x", "y", "z" }, snap.OpponentClues);
    }

    [Fact]
    public void WordOfMapsIndex()
    {
        var snap = NewSnap();
        snap.Keywords.Add(new JmzKeyword { Index = 1, Word = "宇航员" });
        snap.Keywords.Add(new JmzKeyword { Index = 4, Word = "影子" });

        Assert.Equal("宇航员", snap.WordOf(1));
        Assert.Equal("影子", snap.WordOf(4));
        Assert.Equal("", snap.WordOf(2));
    }

    // ---------- 提示词 ----------

    [Fact]
    public void PromptContainsKeywordsAndCode()
    {
        var snap = NewSnap();
        snap.MyRole = "encryptor";
        snap.Code = new List<int> { 4, 3, 2 };
        snap.Keywords.Add(new JmzKeyword { Index = 1, Word = "宇航员" });
        snap.Keywords.Add(new JmzKeyword { Index = 2, Word = "电视" });
        snap.Keywords.Add(new JmzKeyword { Index = 3, Word = "消防员" });
        snap.Keywords.Add(new JmzKeyword { Index = 4, Word = "影子" });

        var prompt = JmzPromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("宇航员", prompt);
        Assert.Contains("影子", prompt);
        Assert.Contains("4 - 3 - 2", prompt);
        // 要告诉模型每一位对应哪个关键词
        Assert.Contains("第 4 号关键词「影子」", prompt);
    }

    [Fact]
    public void PromptWarnsWhenOneMistake()
    {
        var snap = NewSnap();
        snap.Score.Red = new JmzTeamScore { Mistakes = 1 };
        snap.MyTeam = "red";

        var prompt = JmzPromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("再错一次就输", prompt);
    }

    [Fact]
    public void PromptWarnsWhenOpponentIntercepted()
    {
        var snap = NewSnap();
        snap.MyTeam = "red";
        snap.Score.Blue = new JmzTeamScore { Intercepts = 1 };

        var prompt = JmzPromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("对手已拦截", prompt);
    }

    [Fact]
    public void SystemPromptExplainsTradeoff()
    {
        var sys = JmzPromptBuilder.SystemPrompt;

        // 这个游戏的核心矛盾必须在提示里说清楚
        Assert.Contains("队友能解", sys);
        Assert.Contains("对手解不出", sys);
        // 不能直接说关键词
        Assert.Contains("不要直接写出关键词", sys);
    }

    [Fact]
    public void HistoryIsRendered()
    {
        var snap = NewSnap();
        snap.MyTeam = "red";
        snap.Round = 2;
        snap.Clues.Red = new List<string> { "月食", "救火", "客厅" };
        snap.Clues.Blue = new List<string> { "雨伞", "医院", "遥控器" };

        var line = JmzPromptBuilder.FormatHistoryLine(snap);

        Assert.Contains("第2轮", line);
        Assert.Contains("月食", line);
        Assert.Contains("雨伞", line);
    }

    // ---------- 辅助 ----------

    private static JmzSnapshot NewSnap() => new()
    {
        RoomId = "t",
        Phase = "WriteClues",
        Round = 1,
        MaxRound = 8,
        MyTeam = "red",
        MySeat = 1
    };
}
