using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「玩家进入后人数自动变成 3 人，还改不了」的真正根因。
///
/// 用户原话：
///   「玩家从 app 端进入后不知道为什么它自动调成 3 人了，还改不了」
///   「不要整一些令人摸不着头脑让人觉得匪夷所思的事情」
///
/// 查下来是**两个**独立原因叠加：
///
/// 一、App 层：UpdateSeatPanel() 无条件调用 SyncExpectedPlayers()，
///     后者按「AI 数 + 玩家数」推导人数并覆盖下拉框。
///     玩家一点「玩家进入」，occupied 从 2 变 3，下拉框就被改成 3。
///
/// 二、Bot 层（更隐蔽）：CatanBot / NimmtBot 作为房主，
///     每一轮都检查「页面人数 != 期望人数」就重设。
///     用户手动改完，AI 下一轮又改回去 → 真正让人「改不了」的原因。
///
/// 修复：
///   · App 层：人数只由用户决定，程序只在「坐不下」时提示，绝不改值。
///   · Bot 层：新增 _playerCountApplied，设过一次就记住，之后不再碰。
/// </summary>
public class AiStopsOverridingPlayerCountTests
{
    [Fact]
    public void CatanBotSetsPlayerCountOnlyOnce()
    {
        var src = ReadCore("CatanBot.cs");

        Assert.Contains("_playerCountApplied", src);
        Assert.Contains("!_playerCountApplied", src);
    }

    [Fact]
    public void NimmtBotSetsPlayerCountOnlyOnce()
    {
        var src = ReadCore("NimmtBot.cs");

        Assert.Contains("_playerCountApplied", src);
        Assert.Contains("!_playerCountApplied", src);
    }

    [Fact]
    public void CatanBotMarksAppliedAfterSetting()
    {
        var src = ReadCore("CatanBot.cs");

        // 设完必须置位，否则下一轮又会覆盖
        Assert.Contains("_playerCountApplied = true", src);
    }

    [Fact]
    public void NimmtBotMarksAppliedAfterSetting()
    {
        var src = ReadCore("NimmtBot.cs");

        Assert.Contains("_playerCountApplied = true", src);
    }

    [Fact]
    public void NoBotSetsPlayerCountUnconditionally()
    {
        // 回归保护：不允许出现「只看人数不一致就设」的旧写法
        foreach (var file in new[] { "CatanBot.cs", "NimmtBot.cs" })
        {
            var src = ReadCore(file);
            var lines = src.Split('\n');

            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("curPlayers != _options.PlayerCount")) continue;

                // 条件行里必须带 _playerCountApplied 守卫
                Assert.Contains("_playerCountApplied", lines[i]);
            }
        }
    }

    [Fact]
    public void PlayerCountAppliedIsResetPerGame()
    {
        // 新的一局要能重新设人数（否则换局后设不上）
        var src = ReadCore("CatanBot.cs");

        // 字段声明在类里，每次 new CatanBot 都是新实例，天然重置。
        // 这里只确保它是实例字段而不是 static。
        Assert.DoesNotContain("static bool _playerCountApplied", src);
    }

    // ---------- 辅助 ----------

    private static string ReadCore(string fileName)
    {
        // 优先用 csproj 复制到输出目录的副本
        var copied = Path.Combine(AppContext.BaseDirectory, "CoreSrc", fileName);
        if (File.Exists(copied)) return File.ReadAllText(copied);

        // 兜底：从 cwd 向上找源码树
        var dir = Directory.GetCurrentDirectory();
        for (var i = 0; i < 15 && dir != null; i++)
        {
            var c = Path.Combine(dir, "src", "RailwayTour.Core", "Engine", fileName);
            if (File.Exists(c)) return File.ReadAllText(c);
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException($"找不到 {fileName}（找过 {copied}）");
    }
}
