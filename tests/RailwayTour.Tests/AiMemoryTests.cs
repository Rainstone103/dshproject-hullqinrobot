using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 每个 AI 独立的上下文与临时笔记。
///
/// 用户要求：
///   · 每个 ai 单独存上下文
///   · ai 有临时的笔记，最多 512 KiB
///   · 到上下文 80% 就压缩上下文（压缩归压缩，笔记是给 ai 记重点的）
///   · 对局结束或关闭应用时删除
/// </summary>
public class AiMemoryTests
{
    [Fact]
    public void EachInstanceIsIndependent()
    {
        var a = new AiMemory("AI", 8000);
        var b = new AiMemory("ai", 8000);

        a.AddTurn("AI", "修路 #1");
        a.AddNote("攒 6 张蓝修长路");

        Assert.Equal(1, a.TurnCount);
        Assert.Equal(0, b.TurnCount);
        Assert.Empty(b.Notes);
    }

    [Fact]
    public void NotesCapAt512KiB()
    {
        var m = new AiMemory("AI", 8000);

        // 灌入远超 512 KiB 的笔记
        for (var i = 0; i < 4000; i++)
            m.AddNote(new string('x', 200) + i);

        Assert.True(m.NotesBytes <= AiMemory.MaxNotesBytes,
            $"笔记应不超过 512KiB，实际 {m.NotesBytes} 字节");
    }

    [Fact]
    public void NotesKeepLatestWhenOverflow()
    {
        var m = new AiMemory("AI", 8000);

        m.AddNote("最早的一条");
        for (var i = 0; i < 4000; i++)
            m.AddNote(new string('y', 200));

        // 溢出后最早的条目应该被丢掉
        Assert.DoesNotContain("最早的一条", m.Notes);
        Assert.True(m.NotesBytes > 0);
    }

    [Fact]
    public void CompactTriggersWhenOverThreshold()
    {
        var m = new AiMemory("AI", 2000);   // 小窗口，方便触发

        for (var i = 0; i < 40; i++)
            m.AddTurn("AI", new string('z', 100) + i);

        var ratio = m.UsageRatio(1000, 1000);
        Assert.True(ratio >= AiMemory.CompactThreshold, $"占用应 >= 80%，实际 {ratio:P0}");

        var r = m.Compact();
        Assert.True(r.Compacted);
        Assert.True(m.TurnCount <= 7);   // 保留最近 6 轮 + 1 条摘要
    }

    [Fact]
    public void CompactDoesNotTouchNotes()
    {
        var m = new AiMemory("AI", 2000);
        m.AddNote("这是我的计划：先修芝加哥→纽约");
        for (var i = 0; i < 40; i++)
            m.AddTurn("AI", new string('w', 100));

        var before = m.Notes;
        m.Compact();

        // 压缩只管对话，笔记必须原样保留
        Assert.Equal(before, m.Notes);
        Assert.Contains("先修芝加哥", m.Notes);
    }

    [Fact]
    public void CompactDoesNothingWhenFewTurns()
    {
        var m = new AiMemory("AI", 100_000);
        m.AddTurn("AI", "a");
        m.AddTurn("AI", "b");

        var r = m.Compact();

        Assert.False(r.Compacted);
        Assert.Equal(2, m.TurnCount);
    }

    [Fact]
    public void CompactKeepsASummaryOfDroppedTurns()
    {
        var m = new AiMemory("AI", 1000);
        for (var i = 0; i < 30; i++)
            m.AddTurn("AI", "修路 #" + (i % 3));

        m.Compact(keepRecent: 4);

        var turns = m.Turns;
        Assert.Equal("摘要", turns[0].Speaker);
        Assert.Contains("前", turns[0].Text);
    }

    [Fact]
    public void ResetClearsEverything()
    {
        var m = new AiMemory("AI", 8000);
        m.AddTurn("AI", "x");
        m.AddNote("y");
        m.Reset();

        Assert.Equal(0, m.TurnCount);
        Assert.Empty(m.Notes);
    }

    [Fact]
    public void DefaultContextWindowIsConservative()
    {
        // 未知窗口时按 32K 保守估，宁可早压缩也别被截断
        var m = new AiMemory("AI", 0);
        Assert.Equal(32_000, m.ContextWindow);
    }

    [Fact]
    public void MemoryIsNotPersistedToDisk()
    {
        // 用户要求：临时笔记，对局结束或关闭应用时删除。
        // 所以 AiMemory 不能有任何文件写入路径。
        var src = typeof(AiMemory).Assembly.Location;
        Assert.False(string.IsNullOrEmpty(src));

        var t = typeof(AiMemory);
        Assert.Null(t.GetMethod("Save"));
        Assert.Null(t.GetMethod("Load"));
        Assert.Null(t.GetMethod("SaveToFile"));
    }
}
