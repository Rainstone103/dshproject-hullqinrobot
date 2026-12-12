using RailwayTour.Core.Ai;
using RailwayTour.Core.Automation;
using RailwayTour.Core.Games;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

public class NimmtTests
{
    // ------------------------------------------------------------ 牌面牛头数

    [Theory]
    [InlineData(1, 1)]
    [InlineData(7, 1)]
    [InlineData(55, 7)]      // 唯一的 7 牛
    [InlineData(11, 5)]      // 十位个位相同
    [InlineData(22, 5)]
    [InlineData(99, 5)]
    [InlineData(10, 3)]      // 个位是 0
    [InlineData(100, 3)]
    [InlineData(5, 2)]       // 个位是 5
    [InlineData(15, 2)]
    [InlineData(104, 1)]
    public void BullsFollowOfficialTable(int card, int expected)
        => Assert.Equal(expected, NimmtCard.Bulls(card));

    [Fact]
    public void AllBullsSumMatchesKnownDeckTotal()
    {
        // 104 张牌的总牛头数：
        //   7牛 × 1（只有 55）
        //   5牛 × 8（11,22,33,44,66,77,88,99 —— 注意 55 已算 7 牛，不在其中）
        //   3牛 × 10（10,20,...,100）
        //   2牛 × 9（5,15,25,35,45,65,75,85,95 —— 55 已算 7 牛）
        //   1牛 × 76（其余）
        // = 7 + 40 + 30 + 18 + 76 = 171
        var total = Enumerable.Range(1, 104).Sum(NimmtCard.Bulls);
        Assert.Equal(171, total);
    }

    [Fact]
    public void BullsEmojiCountMatchesBulls()
    {
        Assert.Equal(7, NimmtCard.BullsEmoji(55).Length / 2);  // emoji 占 2 个 char
        Assert.Equal(1, NimmtCard.BullsEmoji(7).Length / 2);
    }

    // ------------------------------------------------------------ 行逻辑

    [Fact]
    public void RowRoomAndTakeDetection()
    {
        var row = new NimmtRow { Index = 0, Cards = new List<int> { 10, 20, 30, 40 } };

        Assert.Equal(40, row.Last);
        Assert.Equal(1, row.Room);
        Assert.False(row.WouldTake(45));   // 能接，且还没满
        Assert.True(row.WouldTake(5));     // 比行尾小 → 要吃

        row.Cards.Add(45);
        Assert.Equal(0, row.Room);
        Assert.True(row.WouldTake(50));    // 满 5 张 → 下一张要吃
    }

    [Fact]
    public void RowBullsSumsAllCards()
    {
        // 10(3) + 15(2) + 55(7) = 12
        var row = new NimmtRow { Index = 0, Cards = new List<int> { 10, 15, 55 } };
        Assert.Equal(12, row.Bulls);
    }

    // ------------------------------------------------------------ 本地算法

    private static NimmtSnapshot Snap(List<int> hand, params int[][] rows)
    {
        var snap = new NimmtSnapshot
        {
            Phase = "Playing",
            Round = 1,
            Hand = hand,
            Rows = new List<NimmtRow>()
        };
        for (var i = 0; i < rows.Length; i++)
            snap.Rows.Add(new NimmtRow { Index = i, Cards = rows[i].ToList() });
        return snap;
    }

    [Fact]
    public void PicksCardFromHand()
    {
        var snap = Snap(new List<int> { 10, 50, 90 }, new[] { 5 }, new[] { 20 }, new[] { 40 }, new[] { 70 });

        var act = NimmtBrain.Decide(snap);

        Assert.NotNull(act);
        Assert.Equal("ChooseCard", act!.Op);
        Assert.Contains(act.Card, snap.Hand);
    }

    [Fact]
    public void AvoidsTakingWhenPossible()
    {
        // 有安全牌可选时，不该选会吃行的牌
        var snap = Snap(new List<int> { 21, 95 }, new[] { 5, 10, 15, 20 }, new[] { 30 });

        var act = NimmtBrain.Decide(snap);

        Assert.NotNull(act);
        Assert.Equal("ChooseCard", act!.Op);
        // 21 能接到 20 那行；95 接到 30 那行。两者都不吃。
        Assert.Contains(act.Card, new[] { 21, 95 });
    }

    [Fact]
    public void PrefersSmallGap()
    {
        // 21 紧贴 20（差 1），应该优于 95（差 65）
        var snap = Snap(new List<int> { 21, 95 }, new[] { 5, 10, 15, 20 }, new[] { 30, 40, 50, 60 });

        var act = NimmtBrain.Decide(snap);

        Assert.NotNull(act);
        Assert.Equal(21, act!.Card);
    }

    [Fact]
    public void TakesCheapestRowWhenNoCardFits()
    {
        // 手里全是 1/2，比所有行尾都小 → 必须吃行
        var snap = Snap(new List<int> { 1, 2 }, new[] { 10 }, new[] { 20 }, new[] { 30 }, new[] { 40 });
        snap.MustTakeRow = true;

        var act = NimmtBrain.Decide(snap);

        Assert.NotNull(act);
        Assert.Equal("TakeRow", act!.Op);
        Assert.Equal(0, act.RowIndex);   // 第 1 行牛头最少（10 只有 3 牛）
    }

    [Fact]
    public void TakesRowWithFewestBulls()
    {
        // 第 2 行是 55（7 牛），第 1 行是 10（3 牛）→ 吃第 1 行
        var snap = Snap(new List<int> { 1 }, new[] { 10 }, new[] { 55 }, new[] { 30 }, new[] { 40 });
        snap.MustTakeRow = true;

        var act = NimmtBrain.Decide(snap);

        Assert.NotNull(act);
        Assert.Equal("TakeRow", act!.Op);
        Assert.Equal(0, act.RowIndex);
    }

    [Fact]
    public void ReturnsNullWhenNoHand()
    {
        var snap = Snap(new List<int>(), new[] { 10 });
        Assert.Null(NimmtBrain.Decide(snap));
    }

    [Fact]
    public void OwnerStartsGameWhenWaiting()
    {
        var snap = new NimmtSnapshot { Phase = "Waiting", IsOwner = true };
        var act = NimmtBrain.Decide(snap);

        Assert.NotNull(act);
        Assert.Equal("StartGame", act!.Op);
    }

    [Fact]
    public void NonOwnerDoesNotStartGame()
    {
        var snap = new NimmtSnapshot { Phase = "Waiting", IsOwner = false };
        Assert.Null(NimmtBrain.Decide(snap));
    }

    // ------------------------------------------------------------ 动作解析

    [Fact]
    public void ParsesChooseCard()
    {
        var act = NimmtPromptBuilder.Parse("""{"op":"ChooseCard","card":42,"reasoning":"差值最小"}""");

        Assert.NotNull(act);
        Assert.Equal("ChooseCard", act!.Op);
        Assert.Equal(42, act.Card);
        Assert.Equal("差值最小", act.Reasoning);
    }

    [Fact]
    public void ParsesTakeRow()
    {
        var act = NimmtPromptBuilder.Parse("""{"op":"TakeRow","row":2,"reasoning":"牛头最少"}""");

        Assert.NotNull(act);
        Assert.Equal("TakeRow", act!.Op);
        Assert.Equal(2, act.RowIndex);
    }

    [Fact]
    public void ParsesJsonWrappedInProse()
    {
        var act = NimmtPromptBuilder.Parse("我觉得应该这样：{\"op\":\"ChooseCard\",\"card\":7} 就这样。");

        Assert.NotNull(act);
        Assert.Equal(7, act!.Card);
    }

    [Fact]
    public void RejectsOutOfRangeCard()
    {
        Assert.Null(NimmtPromptBuilder.Parse("""{"op":"ChooseCard","card":999}"""));
        Assert.Null(NimmtPromptBuilder.Parse("""{"op":"ChooseCard","card":0}"""));
    }

    [Fact]
    public void RejectsGarbage()
    {
        Assert.Null(NimmtPromptBuilder.Parse("我不想玩"));
        Assert.Null(NimmtPromptBuilder.Parse(""));
        Assert.Null(NimmtPromptBuilder.Parse(null));
    }

    [Fact]
    public void AcceptsChineseTakeRowAlias()
    {
        var act = NimmtPromptBuilder.Parse("""{"op":"吃一行","row":1}""");
        Assert.NotNull(act);
        Assert.Equal("TakeRow", act!.Op);
    }

    // ------------------------------------------------------------ 提示词

    [Fact]
    public void PromptListsHandAndRows()
    {
        var snap = Snap(new List<int> { 10, 55 }, new[] { 5, 7 }, new[] { 20 });
        snap.MyBulls = 3;

        var p = NimmtPromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("10", p);
        Assert.Contains("55", p);
        Assert.Contains("行1", p);
        Assert.Contains("🐮", p);
        Assert.Contains("你的手牌", p);
    }

    [Fact]
    public void PromptWarnsWhenMustTakeRow()
    {
        var snap = Snap(new List<int> { 1 }, new[] { 10 });
        snap.MustTakeRow = true;

        var p = NimmtPromptBuilder.BuildUserPrompt(snap);

        Assert.Contains("必须吃一行", p);
        Assert.Contains("TakeRow", p);
    }

    [Fact]
    public void SystemPromptForbidsProse()
    {
        Assert.Contains("只输出 JSON", NimmtPromptBuilder.SystemPrompt);
        Assert.Contains("ChooseCard", NimmtPromptBuilder.SystemPrompt);
    }

    // ------------------------------------------------------------ 脚本安全

    [Fact]
    public void EndGameUsesExactButtonMatch()
    {
        // 顶部有「结束游戏」。任何「结束」相关操作都必须精确匹配，
        // 否则会把整局终止（铁路环游踩过这个坑）。
        var s = NimmtScripts.EndGame();

        Assert.Contains("btnExact('结束游戏')", s);
    }

    [Fact]
    public void AllScriptsAvoidSubstringButtonMatching()
    {
        var all = string.Join("\n",
            NimmtScripts.EnterRoom("abc"),
            NimmtScripts.SetNickname("AI"),
            NimmtScripts.SitDown(1),
            NimmtScripts.SetPlayerCount(2),
            NimmtScripts.SetDeckMode("用104张全牌【经典】"),
            NimmtScripts.StartGame(),
            NimmtScripts.ReadConfig(),
            NimmtScripts.ChooseCard(10),
            NimmtScripts.TakeRow(0),
            NimmtScripts.ConfirmDialog(),
            NimmtScripts.EndGame(),
            NimmtScripts.PhaseText());

        // 不允许出现「按子串找按钮」的写法
        Assert.DoesNotContain("indexOf('结束')", all);
        Assert.DoesNotContain("includes('结束')", all);
    }

    [Fact]
    public void StartGameTargetsExactButton()
    {
        var s = NimmtScripts.StartGame();
        Assert.Contains("btnExact('开始游戏')", s);
        // 「打乱座位并开始游戏」是另一个按钮，不能被误点
        Assert.DoesNotContain("打乱座位", s);
    }

    [Fact]
    public void ProbeIsEmbedded()
    {
        var s = NimmtProbe.ProbeScript;

        Assert.Contains("ntw-slot-", s);
        Assert.Contains("我的手牌", s);
        Assert.Contains("userseat", s);
        Assert.DoesNotContain("探测脚本缺失", s);
    }

    [Fact]
    public void ProbeTreatsSeatedPlayerAsWaiting()
    {
        // 坐下之后「可加入座位」和「昵称输入框」都消失了。
        // 如果阶段判定只认这两者，阶段会变成 Unknown，房主就永远不会点开始。
        var s = NimmtProbe.ProbeScript;

        Assert.Contains("mySeatOccupied", s);
        Assert.Contains("Waiting", s);
    }

    [Fact]
    public void CatanProbeAlsoHandlesSeatedWaiting()
    {
        var s = CatanProbe.ProbeScript;
        Assert.Contains("mySeatOccupied", s);
    }

    // ------------------------------------------------------------ 探测解析

    [Fact]
    public void ParsesProbeJson()
    {
        var json = """
        {
          "game": "ntw",
          "roomId": "uy99",
          "phase": "Playing",
          "mySeat": 1,
          "isOwner": true,
          "round": 1,
          "hand": [10, 23, 32],
          "rows": [
            { "index": 0, "cards": [7], "last": 7, "bulls": 1, "room": 4 },
            { "index": 1, "cards": [12, 20], "last": 20, "bulls": 4, "room": 3 }
          ],
          "canChoose": true,
          "mustTakeRow": false,
          "seats": [
            { "seat": 1, "occupied": true, "isMe": true, "isOwner": true },
            { "seat": 2, "occupied": false, "isMe": false, "isOwner": false }
          ],
          "joinableSeats": [2]
        }
        """;

        var p = NimmtProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.Equal("Playing", p!.Phase);
        Assert.Equal(3, p.Hand.Count);
        Assert.Equal(2, p.Rows.Count);
        Assert.Equal(20, p.Rows[1].Last);
        Assert.True(p.CanChoose);
        Assert.Single(p.JoinableSeats);
    }

    [Fact]
    public void RejectsNonJson()
    {
        Assert.Null(NimmtProbeResult.Parse("not json"));
        Assert.Null(NimmtProbeResult.Parse(""));
        Assert.Null(NimmtProbeResult.Parse(null));
    }

    // ------------------------------------------------------------ 游戏配置

    [Fact]
    public void NimmtProfileIsRegistered()
    {
        var p = GameProfile.FromKind(GameKind.Nimmt);

        Assert.Equal("牛头王", p.DisplayName);
        Assert.Equal("https://game.hullqin.cn/ntw", p.BaseUrl);
        Assert.True(p.Implemented);
        Assert.Contains(2, p.PlayerCounts);
        Assert.Equal(3, p.DeckOptions.Count);
    }

    [Fact]
    public void NimmtVariantRoundTrips()
    {
        Assert.Equal(GameKind.Nimmt, GameProfile.FromVariant("ntw").Kind);
        Assert.Equal("https://game.hullqin.cn/ntw/abc", GameProfile.Nimmt.RoomUrl("abc"));
    }

    [Fact]
    public void AllGamesAreImplemented()
    {
        Assert.All(GameProfile.All, p => Assert.True(p.Implemented, $"{p.DisplayName} 未实现"));
    }
}
