using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 用**实地抓到的真实手牌**回归测试规则引擎。
///
/// 这些用例的价值：之前只看单测过了就以为没问题，
/// 结果实战里 Bot 反复拖出「牌数对不上」的组合（日志说 6 张，手牌只找到 3 张），
/// 拖拽全部落空、桌面一直是空的。
///
/// 根因是 FindAllGroups 会生成「需要 3 张百搭」的组，
/// 但百搭被多个组重复占用 —— 同一张百搭不能同时出现在两组里。
/// </summary>
public class LmRealHandTests
{
    [Fact]
    public void GeneratedGroupsNeverReuseSameWild()
    {
        // 实测手牌（豪华版 lmdx3，2026-12-18 20:21）：
        //   3橙 6黑 8橙 9黑 11黑 11黑 11橙 12蓝 12橙 12橙 13红 + 3 张百搭
        var snap = NewSnap(hasBrokenIce: true);
        Add(snap, 3, LmColor.Orange);
        Add(snap, 6, LmColor.Black);
        Add(snap, 8, LmColor.Orange);
        Add(snap, 9, LmColor.Black);
        Add(snap, 11, LmColor.Black);
        Add(snap, 11, LmColor.Black);
        Add(snap, 11, LmColor.Orange);
        Add(snap, 12, LmColor.Blue);
        Add(snap, 12, LmColor.Orange);
        Add(snap, 12, LmColor.Orange);
        Add(snap, 13, LmColor.Red);
        snap.Hand.Add(W());
        snap.Hand.Add(W());
        snap.Hand.Add(W());

        var play = LmRules.FindBestPlay(snap);

        // 打出的牌不能超过手牌里的实际数量
        var played = play.SelectMany(g => g).ToList();
        Assert.True(played.Count <= snap.Hand.Count,
            $"出了 {played.Count} 张，但手牌只有 {snap.Hand.Count} 张");

        // 每组都要合法
        foreach (var g in play)
            Assert.True(LmRules.IsValidGroup(g, out var why), $"非法组：{why}");

        // 百搭不能重复使用
        var wildCount = played.Count(t => t.Wild);
        Assert.True(wildCount <= 3, $"用了 {wildCount} 张百搭，手牌只有 3 张");
    }

    [Fact]
    public void PlayedTilesAreDistinct()
    {
        // 同一张牌（数字+颜色+是否百搭）不能被两个组同时占用
        var snap = NewSnap(hasBrokenIce: true);
        Add(snap, 5, LmColor.Red);
        Add(snap, 5, LmColor.Blue);
        Add(snap, 5, LmColor.Black);
        Add(snap, 6, LmColor.Red);
        Add(snap, 7, LmColor.Red);
        Add(snap, 8, LmColor.Red);
        snap.Hand.Add(W());

        var play = LmRules.FindBestPlay(snap);
        var played = play.SelectMany(g => g).ToList();

        // 按「数字+颜色」统计，不能超过手牌里的张数
        foreach (var grp in played.GroupBy(t => (t.Num, t.Color)))
        {
            var inHand = snap.Hand.Count(t => t.Num == grp.Key.Num && t.Color == grp.Key.Color);
            Assert.True(grp.Count() <= inHand,
                $"{grp.Key.Num}{grp.Key.Color} 出了 {grp.Count()} 张，手牌只有 {inHand} 张");
        }
    }

    [Fact]
    public void EveryPlayedTileExistsInHand()
    {
        var snap = NewSnap(hasBrokenIce: true);
        Add(snap, 4, LmColor.Red);
        Add(snap, 5, LmColor.Red);
        Add(snap, 6, LmColor.Red);
        Add(snap, 9, LmColor.Blue);
        snap.Hand.Add(W());

        var play = LmRules.FindBestPlay(snap);

        foreach (var tile in play.SelectMany(g => g))
        {
            var found = snap.Hand.Any(h =>
                h.Num == tile.Num && h.Color == tile.Color && h.Wild == tile.Wild);
            Assert.True(found, $"出的牌 {tile} 不在手牌里");
        }
    }

    // ---------- 辅助 ----------

    private static void Add(LmSnapshot snap, int num, LmColor color) =>
        snap.Hand.Add(new LmTile { Num = num, Color = color, Label = num.ToString() });

    private static LmTile W() => new()
    {
        Num = 0,
        Color = LmColor.Wild,
        Label = "⏩",
        Wild = true
    };

    private static LmSnapshot NewSnap(bool hasBrokenIce) => new()
    {
        RoomId = "real",
        Phase = "Playing",
        MyTurn = true,
        HasBrokenIce = hasBrokenIce,
        DeckMode = "豪华版（8 百搭）"
    };
}
