using RailwayTour.Core.Automation;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 房主操作的窗口选择。
///
/// 踩过的坑：app 只在一个「猜出来的房主窗口」上点开始游戏，
/// 猜错就报「找不到开始游戏按钮（可能不是房主）」，用户完全没法开局——
/// 日志里明明是 AI1 当房主、按钮就在它窗口上。
///
/// 现在改成：轮询所有窗口，谁那儿真有按钮就点谁。
/// 这里锁住「怎么判断某个窗口的返回算成功」这一环。
/// </summary>
public class HostActionTests
{
    [Theory]
    [InlineData("""{"ok":true,"msg":"已开始游戏（人数=2）"}""")]
    [InlineData("""{"ok":true}""")]
    [InlineData("""{"ok" : true , "msg":"x"}""")]
    public void OkTrueIsSuccess(string raw)
    {
        Assert.True(IsOk(raw));
    }

    [Theory]
    [InlineData("""{"ok":false,"msg":"找不到开始游戏按钮（可能不是房主）"}""")]
    [InlineData("""{"ok":false,"msg":"开始游戏按钮不可用（人数不足？）"}""")]
    [InlineData("""{"ok":false}""")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    public void EverythingElseIsNotSuccess(string raw)
    {
        Assert.False(IsOk(raw));
    }

    [Fact]
    public void WebViewEscapedJsonIsUnwrapped()
    {
        // WebView2 有时把 JSON.stringify 的结果当「字符串」返回（外层再包一层引号并转义）。
        // 不先解包就会解析失败，把成功当成失败，于是把每个窗口都试一遍。
        const string escaped = "\"{\\\"ok\\\":true,\\\"msg\\\":\\\"已点击开始游戏\\\"}\"";
        Assert.True(IsOk(escaped));
    }

    [Fact]
    public void NullSafe()
    {
        Assert.False(IsOk(null!));
    }

    /// <summary>与 MainWindow.IsOkRaw 保持一致的判断。</summary>
    private static bool IsOk(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var json = ProbeJson.Unwrap(raw);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("ok", out var ok)
                   && ok.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch
        {
            return raw.Contains("\"ok\":true", StringComparison.Ordinal)
                || raw.Contains("\"ok\": true", StringComparison.Ordinal);
        }
    }
}
