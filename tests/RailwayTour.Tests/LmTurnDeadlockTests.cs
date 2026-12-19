using RailwayTour.Core.Automation;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「双方都在等对方」死锁的回归测试。
///
/// 现场故障：两个 Bot 都坐在座位上、游戏第 2 回合、手牌各 11/10 张，
/// 5 分钟里一张牌都没出。日志只有循环心跳，没有任何动作。
///
/// 根因：`myTurn` 原来只看「摸一张牌」按钮可不可点。
/// 但页面在「已经摆好牌、等确认」这个状态下会禁用「摸一张牌」，
/// 同时让「确认摆放」可点 —— 于是这个窗口被判成「不是我的回合」，
/// Bot 一直等；对面也在等；整局死锁。
///
/// 实测证据（ai 窗口）：
///   牌组排序  可点
///   整理手牌  可点
///   清空本回合操作  可点
///   确认摆放  可点     ← 明明轮到我
///   摸一张牌  不可点   ← 只看这个就会判成不是我的回合
///
/// 修法：
///   1. 「摸一张牌」「确认摆放」「清空本回合操作」任一可点 → 轮到我
///   2. 单独暴露 needsConfirm，让 Bot 直接点确认，而不是重算方案
/// </summary>
public class LmTurnDeadlockTests
{
    [Fact]
    public void ProbeUsesAllTurnButtonsNotJustDraw()
    {
        var js = LmProbe.ProbeScript;

        // 三个回合内操作按钮都要看
        Assert.Contains("findBtn('摸一张牌')", js);
        Assert.Contains("findBtn('确认摆放')", js);
        Assert.Contains("findBtn('清空本回合操作')", js);

        // 任一可点就算轮到我
        Assert.Contains("!isBlocked(drawBtn) || !isBlocked(confirmBtn)", js);
    }

    [Fact]
    public void ProbeBlockedCheckIncludesPointerEventsNone()
    {
        var js = LmProbe.ProbeScript;

        // disabled 属性始终是 false，真正的信号在 class 上
        Assert.Contains("cursor-not-allowed", js);
        Assert.Contains("pointer-events-none", js);
        Assert.Contains("aria-disabled", js);
    }

    [Fact]
    public void ProbeReportsNeedsConfirm()
    {
        var js = LmProbe.ProbeScript;

        Assert.Contains("needsConfirm = !isBlocked(confirmBtn)", js);
        Assert.Contains("needsConfirm: needsConfirm", js);
    }

    [Fact]
    public void SnapshotCarriesNeedsConfirm()
    {
        var snap = new LmSnapshot { NeedsConfirm = true };
        Assert.True(snap.NeedsConfirm);
    }

    [Fact]
    public void NeedsConfirmIsFalseByDefault()
    {
        var snap = new LmSnapshot();
        Assert.False(snap.NeedsConfirm);
    }
}
