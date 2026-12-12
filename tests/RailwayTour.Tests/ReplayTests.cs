using RailwayTour.Core.Replay;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 回放：会话落盘、文本导出、找 session.json。
///
/// 锁住踩过的坑：
///  1. CatanBot / NimmtBot 的 SaveReplay() 是空实现 → 这两种模式完全没有回放；
///  2. session.json 写在「局目录 / 角色子目录」下，只在顶层找会全部标成「不完整」，
///     导出点了没反应；
///  3. 导出文本标题硬编码「铁路环游」，牛头王也写成铁路环游。
/// </summary>
public class ReplayTests
{
    private static ReplaySession MakeSession(string game = "牛头王")
    {
        var s = new ReplaySession
        {
            RoomId = "abc123",
            GameName = game,
            StartedAt = new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.FromHours(8)),
            EndedAt = new DateTimeOffset(2026, 12, 12, 20, 10, 0, TimeSpan.FromHours(8))
        };

        s.Steps.Add(new ReplayStep
        {
            Index = 0,
            Actor = "ai",
            ActorKind = "AI",
            ActionText = "出牌 23",
            ActionJson = """{"op":"ChooseCard","card":23}""",
            Reasoning = "差值最小",
            Result = "已打出 23",
            Success = true,
            SnapshotFile = "step-0000.png"
        });

        s.Steps.Add(new ReplayStep
        {
            Index = 1,
            Actor = "AI",
            ActorKind = "AI",
            ActionText = "出牌 83",
            Reasoning = "接行尾差3",
            ReasoningTranslated = "attach to row end, gap 3",
            Result = "已打出 83",
            Success = true
        });

        return s;
    }

    [Fact]
    public void TranscriptUsesGameName()
    {
        // 之前硬编码「铁路环游」，牛头王也被写错
        var text = MakeSession("牛头王").BuildTranscript();

        Assert.Contains("《牛头王》", text);
        Assert.DoesNotContain("《铁路环游》", text);
    }

    [Fact]
    public void TranscriptIncludesBothReasoningAndTranslation()
    {
        var text = MakeSession().BuildTranscript();

        Assert.Contains("思考（原文）", text);
        Assert.Contains("差值最小", text);
        Assert.Contains("思考（中文）", text);
        Assert.Contains("attach to row end, gap 3", text);
    }

    [Fact]
    public void TranscriptIncludesActionJson()
    {
        var text = MakeSession().BuildTranscript();

        Assert.Contains("动作 JSON", text);
        Assert.Contains("ChooseCard", text);
        Assert.Contains("```json", text);
    }

    [Fact]
    public void TranscriptListsEveryStepInOrder()
    {
        var text = MakeSession().BuildTranscript();

        Assert.Contains("第 0 步", text);
        Assert.Contains("第 1 步", text);
        // 0 必须在 1 之前
        Assert.True(text.IndexOf("第 0 步", StringComparison.Ordinal)
                    < text.IndexOf("第 1 步", StringComparison.Ordinal));
    }

    [Fact]
    public void SessionRoundTripsThroughJson()
    {
        var s = MakeSession();
        var json = s.ToJson();

        Assert.Contains("牛头王", json);
        Assert.Contains("abc123", json);

        // 反序列化回来字段要对得上
        var back = System.Text.Json.JsonSerializer.Deserialize<ReplaySession>(json, ReplaySession.JsonOptions);
        Assert.NotNull(back);
        Assert.Equal("牛头王", back!.GameName);
        Assert.Equal(2, back.Steps.Count);
        Assert.Equal("差值最小", back.Steps[0].Reasoning);
    }

    [Fact]
    public void SessionSavesToDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "railway-replay-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var s = MakeSession();
            s.Directory = dir;
            s.Save();

            var file = Path.Combine(dir, "session.json");
            Assert.True(File.Exists(file));

            var loaded = ReplaySession.Load(file);
            Assert.NotNull(loaded);
            Assert.Equal("牛头王", loaded!.GameName);
            Assert.Equal(2, loaded.Steps.Count);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

}
