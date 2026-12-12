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
        // 模型经常把推理过程写进 content 而不输出 JSON（踩过：
        // 日志刷「模型输出无法解析」，整段都是英文思考）。
        // 提示词必须强硬禁止，并给出正确示范。
        Assert.Contains("不要写任何推理过程", NimmtPromptBuilder.SystemPrompt);
        Assert.Contains("只有一行 JSON", NimmtPromptBuilder.SystemPrompt);
        Assert.Contains("ChooseCard", NimmtPromptBuilder.SystemPrompt);
        Assert.Contains("TakeRow", NimmtPromptBuilder.SystemPrompt);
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

    [Fact]
    public void ParsesProbeJsonWithComputedRowFields()
    {
        // 探测脚本返回的 rows 里带了 last/bulls/room，
        // 而 NimmtRow 里这三个是只读计算属性。
        // 没标 [JsonIgnore] 时 System.Text.Json 会抛异常，
        // 整份探测结果解析失败 → 日志每轮刷「探测返回无法解析」（踩过）。
        var json = """
        {
          "game": "ntw",
          "roomId": "h5c3k5",
          "phase": "Playing",
          "mySeat": 1,
          "isOwner": true,
          "round": 1,
          "hand": [1, 13],
          "rows": [
            { "index": 0, "cards": [7], "last": 7, "bulls": 1, "room": 4 },
            { "index": 1, "cards": [12], "last": 12, "bulls": 1, "room": 4 },
            { "index": 2, "cards": [25], "last": 25, "bulls": 2, "room": 4 },
            { "index": 3, "cards": [37], "last": 37, "bulls": 1, "room": 4 }
          ],
          "seats": [
            { "seat": 1, "occupied": true, "isMe": true, "isOwner": true, "bulls": 0 },
            { "seat": 2, "occupied": true, "isMe": false, "isOwner": false, "bulls": 0 }
          ],
          "joinableSeats": [],
          "chosenCount": 0,
          "playerCount": 2,
          "canChoose": true,
          "mustTakeRow": false,
          "availableActions": ["ChooseCard"],
          "myBulls": 0,
          "selectedCard": 0
        }
        """;

        var p = NimmtProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.Equal("Playing", p!.Phase);
        Assert.Equal(4, p.Rows.Count);
        Assert.Equal(2, p.Hand.Count);

        // 计算属性必须仍然正确（值来自 cards，而不是 JSON 里的同名字段）
        Assert.Equal(7, p.Rows[0].Last);
        Assert.Equal(1, p.Rows[0].Bulls);
        Assert.Equal(4, p.Rows[0].Room);
        Assert.Equal(25, p.Rows[2].Last);
        Assert.Equal(2, p.Rows[2].Bulls);
    }

    [Fact]
    public void RowComputedPropsIgnoreJsonInput()
    {
        // 即使 JSON 里的 last 和 cards 不一致，也应以 cards 为准
        var json = """
        {
          "phase": "Playing",
          "rows": [ { "index": 0, "cards": [10, 20, 30], "last": 999, "bulls": 999, "room": 999 } ]
        }
        """;

        var p = NimmtProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.Equal(30, p!.Rows[0].Last);
        Assert.Equal(9, p.Rows[0].Bulls);    // 10(3) + 20(3) + 30(3) = 9
        Assert.Equal(2, p.Rows[0].Room);     // 5 - 3
    }

    [Fact]
    public void TakeRowUsesDedicatedButtonNotRowContainer()
    {
        // 牌放不进任何行时，页面会给出「收第3行（1🐮）」这种按钮。
        // 点行容器是无效的（曾经卡在这里反复点同一行）。
        var s = NimmtScripts.TakeRow(2);

        Assert.Contains("收第", s);
        Assert.Contains("收第' + want + '行", s);
        // 不应该去点 slot 容器
        Assert.DoesNotContain("ntw-slot-", s);
    }

    [Fact]
    public void TakeRowOptionsListsButtons()
    {
        var s = NimmtScripts.TakeRowOptions();
        Assert.Contains("收第", s);
        Assert.Contains("options", s);
    }

    [Fact]
    public void ParsesEscapedProbeString()
    {
        // WebView2 把 `return JSON.stringify(...)` 的结果当字符串交回来，
        // 引号被转义成 \"。不先解转义就永远解析失败（踩过，日志刷了几百行）。
        var escaped = "{\\\"game\\\":\\\"ntw\\\",\\\"roomId\\\":\\\"abc\\\",\\\"phase\\\":\\\"Playing\\\",\\\"hand\\\":[3,9],\\\"rows\\\":[{\\\"index\\\":0,\\\"cards\\\":[7]}]}";

        var p = NimmtProbeResult.Parse(escaped);

        Assert.NotNull(p);
        Assert.Equal("abc", p!.RoomId);
        Assert.Equal(2, p.Hand.Count);
        Assert.Equal(7, p.Rows[0].Last);
    }

    [Fact]
    public void UnwrapHandlesBothEscapedForms()
    {
        // 裸转义
        var bare = "{\\\"a\\\":1}";
        Assert.Equal("{\"a\":1}", ProbeJson.Unwrap(bare));

        // 整体带引号的字符串
        var quoted = "\"{\\\"a\\\":1}\"";
        Assert.Equal("{\"a\":1}", ProbeJson.Unwrap(quoted));

        // 本来就干净
        Assert.Equal("{\"a\":1}", ProbeJson.Unwrap("{\"a\":1}"));

        // 空
        Assert.Equal("", ProbeJson.Unwrap(null));
    }

    [Fact]
    public void CatanParseAlsoHandlesEscaped()
    {
        var escaped = "{\\\"phase\\\":\\\"Playing\\\",\\\"mySeat\\\":1,\\\"hand\\\":[]}";
        var p = CatanProbeResult.Parse(escaped);
        Assert.NotNull(p);
        Assert.Equal("Playing", p!.Phase);
    }

    [Fact]
    public void ProbeNeverEmitsQuotedSelectorAsValue()
    {
        // 曾经把 CSS 选择器当值返回：
        //   "nicknameInput": "input[placeholder=\"新的名字\"]"
        // 内层 \" 提前闭合了 JSON 字符串，整份探测结果解析失败，
        // 日志刷了几百行「探测返回无法解析」。只允许返回布尔值。
        var s = NimmtProbe.ProbeScript;

        Assert.DoesNotContain("input[placeholder=\\\"新的名字\\\"]'", s);
        Assert.Contains("nicknameInput: false", s);
        Assert.Contains("out.nicknameInput = !!", s);
    }

    [Fact]
    public void RealProbePayloadParses()
    {
        // 真实探测输出（内嵌），必须能解析
        var p = NimmtProbeResult.Parse(RealProbe.Json);

        Assert.NotNull(p);
        Assert.Equal("ntw", p!.Game);
        Assert.Equal("Waiting", p.Phase);
        Assert.False(p.NicknameInput);   // 现在是布尔
    }

    [Fact]
    public void NeverPicksCardOutsideHand()
    {
        // 曾经出现过 Card=0 被送到页面（日志「手牌里没有 0」）
        var hand = new List<int> { 33, 47, 88 };
        var snap = Snap(hand, new[] { 10 }, new[] { 20 }, new[] { 60 }, new[] { 90 });

        for (var i = 0; i < 50; i++)
        {
            var act = NimmtBrain.Decide(snap);
            if (act == null) continue;
            if (act.Op != "ChooseCard") continue;

            Assert.Contains(act.Card, hand);
            Assert.InRange(act.Card, NimmtCard.Min, NimmtCard.Max);
        }
    }

    [Fact]
    public void AllDecisionsAreValidCards()
    {
        // 各种手牌/行组合下都不能给出非法牌
        var rnd = new Random(7);
        for (var t = 0; t < 200; t++)
        {
            var hand = Enumerable.Range(1, 104).OrderBy(_ => rnd.Next()).Take(rnd.Next(1, 10)).ToList();
            var rows = new List<int[]>();
            for (var r = 0; r < 4; r++)
                rows.Add(Enumerable.Range(1, 104).OrderBy(_ => rnd.Next()).Take(rnd.Next(1, 6)).ToArray());

            var snap = Snap(hand, rows.ToArray());
            var act = NimmtBrain.Decide(snap);
            if (act?.Op != "ChooseCard") continue;

            Assert.Contains(act.Card, hand);
        }
    }

    [Fact]
    public void TakeRowActionCarriesNoValidCard()
    {
        // NimmtAction 的 Card 默认是 0。决策给出 TakeRow 时若拿 Card 去出牌，
        // 页面会报「手牌里没有 0」，之后手牌没变、去重 key 不变 → 永久卡死。
        var take = new NimmtAction { Op = "TakeRow", RowIndex = 2 };

        Assert.Equal(0, take.Card);
        Assert.DoesNotContain(take.Card, new[] { 1, 2, 3 });   // 0 不是合法牌面
        Assert.False(NimmtCard.IsValid(take.Card));
    }

    [Fact]
    public void FallbackCardIsAlwaysLegal()
    {
        // Bot 在「决策是 TakeRow 但还没有收行按钮」时会挑最小牌先出。
        // 这个挑选必须永远给出合法牌。
        var snap = Snap(new List<int> { 3, 9, 40 }, new[] { 10 }, new[] { 20 }, new[] { 30 }, new[] { 50 });

        var forced = NimmtBrain.SmallestLegalCard(snap);

        Assert.Equal(3, forced);
    }

    [Fact]
    public void SmallestLegalCardReturnsNullForEmptyHand()
    {
        var snap = Snap(new List<int>(), new[] { 10 });
        Assert.Null(NimmtBrain.SmallestLegalCard(snap));
    }

    [Fact]
    public void CheapestRowIndexStaysInRange()
    {
        // 收行下标必须落在页面给的按钮数量内，否则点不到
        var snap = Snap(new List<int> { 1 }, new[] { 10 }, new[] { 55 }, new[] { 30 }, new[] { 40 });

        Assert.Equal(0, NimmtBrain.CheapestRowIndex(snap, 4));
        Assert.Equal(0, NimmtBrain.CheapestRowIndex(snap, 1));   // 只有 1 个选项时夹到 0
        Assert.Equal(0, NimmtBrain.CheapestRowIndex(snap, 0));
    }

    [Fact]
    public void ParsesJsonWithLoneSurrogate()
    {
        // 真实事故：探测脚本把 statusText 截断在 emoji 中间，
        // 产生孤立的 \ud83d（没有配对的低位代理）。
        // System.Text.Json 默认直接抛异常，整份探测结果作废，
        // 日志刷满「探测返回无法解析」，AI 看起来像死机。
        var json = """
        {"game":"ntw","phase":"Playing","statusText":"第1轮，等待所有人暗选出牌（0/2） 行4 83 🐮 1\ud83d","hand":[1,2]}
        """;

        var p = NimmtProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.Equal("Playing", p!.Phase);
        Assert.Equal(2, p.Hand.Count);
        Assert.Contains("第1轮", p.StatusText);
    }

    [Fact]
    public void FixSurrogatesReplacesOnlyLoneHalves()
    {
        // 孤立高位 → 替换
        Assert.Equal("a\\ufffdb", ProbeJson.FixSurrogates("a\\ud83db"));

        // 孤立低位 → 替换
        Assert.Equal("a\\ufffdb", ProbeJson.FixSurrogates("a\\udc00b"));

        // 完整代理对 → 原样保留
        Assert.Equal("a\\ud83d\\ude00b", ProbeJson.FixSurrogates("a\\ud83d\\ude00b"));

        // 没有转义 → 原样
        Assert.Equal("普通文本", ProbeJson.FixSurrogates("普通文本"));
    }

    [Fact]
    public void ProbeSlicesStatusTextSafely()
    {
        // 探测端也不能切在 emoji 中间
        Assert.Contains("safeSlice(statusLine", NimmtProbe.ProbeScript);
        Assert.Contains("0xD800", NimmtProbe.ProbeScript);
    }

    [Fact]
    public void RoundEndHasNextRoundButton()
    {
        // 本轮结束、计分展示阶段只有「下一轮」按钮。
        // Bot 没有这个分支就会一直空转（踩过：日志只剩循环心跳）。
        var s = NimmtScripts.NextRound();

        Assert.Contains("下一轮", s);
        Assert.Contains("btnExact", s);
    }

    [Fact]
    public void NextRoundDoesNotConfuseEndGame()
    {
        // 「下一轮」和「结束游戏」必须严格区分
        var s = NimmtScripts.NextRound();
        Assert.DoesNotContain("结束", s);
    }

    [Fact]
    public void ProbeDetectsRoundEnd()
    {
        // 关键教训：不能用「手牌为空」判断结算 —— 我刚出完牌、等别人时手牌也是空的，
        // 会被误判成结算，然后去点不存在的「下一轮」，日志刷「找不到下一轮按钮」。
        // 唯一可靠判据是页面上真的有「下一轮」按钮。
        var s = NimmtProbe.ProbeScript;
        Assert.Contains("RoundEnd", s);
        Assert.Contains("hasNextRoundBtn", s);
        Assert.Contains("下一轮", s);
    }

    [Fact]
    public void ParsesJsonBuriedInReasoning()
    {
        // 推理模型经常先写一大段思考再给 JSON，甚至 JSON 夹在中间。
        // 必须能扫出来，否则就是「模型输出无法解析」。
        var raw = """
        We need answer only JSON. Let me analyze the rows and hand.
        The best move seems {"op":"ChooseCard","card":42,"reasoning":"差值最小"} because it is safe.
        But wait, there are more considerations after this point.
        """;

        var act = NimmtPromptBuilder.Parse(raw);

        Assert.NotNull(act);
        Assert.Equal("ChooseCard", act!.Op);
        Assert.Equal(42, act.Card);
    }

    [Fact]
    public void ParsesTakeRowBuriedInText()
    {
        var raw = """
        Hmm, all my cards are smaller than every row end.
        So {"op":"TakeRow","row":2,"reasoning":"牛头最少"} is the answer.
        """;

        var act = NimmtPromptBuilder.Parse(raw);

        Assert.NotNull(act);
        Assert.Equal("TakeRow", act!.Op);
        Assert.Equal(2, act.RowIndex);
    }

    [Fact]
    public void IgnoresInvalidJsonAndKeepsScanning()
    {
        // 前面有坏 JSON，后面有好的 → 应该用后面那个
        var raw = """ {"foo":1} then {"op":"ChooseCard","card":7} """;

        var act = NimmtPromptBuilder.Parse(raw);

        Assert.NotNull(act);
        Assert.Equal(7, act!.Card);
    }

    [Fact]
    public void ReturnsNullWhenNoValidJsonAtAll()
    {
        Assert.Null(NimmtPromptBuilder.Parse("I refuse to answer in JSON."));
        Assert.Null(NimmtPromptBuilder.Parse("{\"op\":\"ChooseCard\",\"card\":999}"));
    }

    [Fact]
    public void MustTakeRowIsDrivenByRealButtons()
    {
        // 关键教训：不能用手牌推演判断「是否在等我收行」。
        // 牌已经打出去、页面在等收行时，手牌里还有能接上的牌，推演结果会是 false，
        // Bot 于是傻等（踩过：截图里页面明明显示「等待其选择收走一行」但 Bot 不动）。
        // 唯一可靠判据是页面上真有「收第N行」按钮。
        var s = NimmtProbe.ProbeScript;

        Assert.Contains("takeRowOptions", s);
        Assert.Contains("收第", s);
        Assert.Contains("out.mustTakeRow = takeRowBtns.length > 0", s);
    }

    [Fact]
    public void ProbeResultCarriesTakeRowOptions()
    {
        var json = """
        {
          "phase": "Playing",
          "mustTakeRow": true,
          "takeRowOptions": ["收第1行（1🐮）", "收第2行（1🐮）"],
          "hand": [15, 18]
        }
        """;

        var p = NimmtProbeResult.Parse(json);

        Assert.NotNull(p);
        Assert.True(p!.MustTakeRow);
        Assert.Equal(2, p.TakeRowOptions.Count);
        Assert.Contains("收第1行", p.TakeRowOptions[0]);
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
