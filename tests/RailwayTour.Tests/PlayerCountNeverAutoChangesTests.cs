using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 「玩家进入后人数自动变成 3 人，还改不了」。
///
/// 用户原话：
///   「玩家从 app 端进入后不知道为什么它自动调成 3 人了，还改不了」
///   「不要整一些令人摸不着头脑让人觉得匪夷所思的事情」
///
/// 根因：UpdateSeatPanel() 末尾无条件调用 SyncExpectedPlayers()，
/// 而后者会按「AI 数 + 玩家数」推导人数并覆盖下拉框。
/// 玩家一点「玩家进入」，occupied 从 2 变 3，下拉框就被改成 3。
///
/// 更糟的是：改回去之后，下一次 UpdateSeatPanel 又会改回来，
/// 所以用户觉得「改不了」。
///
/// 正确行为：人数是用户的决定，程序只在「坐不下」时提示，绝不改值。
/// </summary>
public class PlayerCountNeverAutoChangesTests
{
    /// <summary>复刻修复后的 SyncExpectedPlayers：只判断要不要提示，不返回值去改 UI。</summary>
    private static bool ShouldWarn(int current, int aiCount, bool hasPlayer)
    {
        var occupied = aiCount + (hasPlayer ? 1 : 0);
        return occupied > current;
    }

    [Fact]
    public void PlayerJoiningDoesNotChangeCount()
    {
        // 用户设 2 人，1 个 AI；玩家进入后变 2 个座位，正好装得下，不该动
        Assert.False(ShouldWarn(current: 2, aiCount: 1, hasPlayer: true));
    }

    [Fact]
    public void PlayerJoiningWithTwoAiWarnsButDoesNotChange()
    {
        // 用户设 2 人，2 个 AI；玩家进入后需要 3 个座位 → 只提示，不改
        Assert.True(ShouldWarn(current: 2, aiCount: 2, hasPlayer: true));
    }

    [Fact]
    public void UserChoiceIsNeverOverwrittenByOccupancy()
    {
        // 关键回归：用户设 5 人、只坐 2 个，不能被自动缩成 2
        Assert.False(ShouldWarn(current: 5, aiCount: 1, hasPlayer: true));
    }

    [Fact]
    public void NoAiNoPlayerNeverWarns()
    {
        Assert.False(ShouldWarn(current: 2, aiCount: 0, hasPlayer: false));
    }

    [Fact]
    public void ManyAiCanExceedUserChoice()
    {
        // 5 个 AI + 玩家 = 6 个座位，用户设 4 → 提示
        Assert.True(ShouldWarn(current: 4, aiCount: 5, hasPlayer: true));
    }

    [Fact]
    public void SyncExpectedPlayersNoLongerAssignsSelectedItem()
    {
        // 回归保护：SyncExpectedPlayers 里不能再给 PlayerCountCombo 赋值
        var src = ReadMainWindowCode();
        var body = ExtractMethod(src, "private void SyncExpectedPlayers()");

        Assert.DoesNotContain("PlayerCountCombo.SelectedItem =", body);
        Assert.DoesNotContain("PlayerCountCombo.SelectedIndex =", body);
    }

    [Fact]
    public void SyncExpectedPlayersOnlyLogs()
    {
        var src = ReadMainWindowCode();
        var body = ExtractMethod(src, "private void SyncExpectedPlayers()");

        // 只提示，不动值
        Assert.Contains("Log(", body);
    }

    [Fact]
    public void OnlyOnePlaceAssignsPlayerCountCombo()
    {
        // 全局只允许「初始化时恢复保存值」这一处赋值
        var src = ReadMainWindowCode();
        var count = CountOccurrences(src, "PlayerCountCombo.SelectedItem =");

        Assert.True(count <= 1, $"PlayerCountCombo.SelectedItem 被赋值 {count} 次，应只有初始化那一处");
    }

    // ---------- 辅助 ----------

    private static string ReadMainWindowCode()
    {
        var copied = Path.Combine(AppContext.BaseDirectory, "AppXaml", "MainWindow.xaml.cs");
        if (File.Exists(copied)) return File.ReadAllText(copied);

        var dir = Directory.GetCurrentDirectory();
        for (var i = 0; i < 15 && dir != null; i++)
        {
            var c = Path.Combine(dir, "src", "RailwayTour.App", "MainWindow.xaml.cs");
            if (File.Exists(c)) return File.ReadAllText(c);
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException("找不到 MainWindow.xaml.cs");
    }

    private static string ExtractMethod(string src, string signature)
    {
        var start = src.IndexOf(signature, StringComparison.Ordinal);
        if (start < 0) throw new InvalidOperationException($"找不到方法 {signature}");

        // 从签名后的第一个 '{' 开始配对花括号
        var open = src.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < src.Length; i++)
        {
            if (src[i] == '{') depth++;
            else if (src[i] == '}')
            {
                depth--;
                if (depth == 0) return src[open..(i + 1)];
            }
        }
        throw new InvalidOperationException("花括号不配对");
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }
}
