using RailwayTour.Core.Automation;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 付款面板式修路。
///
/// 铁路游戏有两种修路界面：
///   1. 「火车头 1 紫 1 修建」这类按钮 —— 老逻辑支持
///   2. 选中路线后出现「颜色格 + 推荐支付 + 确认修建」—— 英国版「任意同色」等
///
/// 老逻辑只认第 1 种。遇到第 2 种时 claimOptions 为空，
/// AI 以为不能修路，于是一直抽牌/结束回合，卡着不打。
/// </summary>
public class PaymentPanelTests
{
    [Fact]
    public void ProbeDetectsPaymentPanel()
    {
        var js = ProbeScriptRunner.Script;

        Assert.Contains("hasPaymentPanel", js);
        Assert.Contains("canRecommendPay", js);
        Assert.Contains("canConfirmPay", js);
        Assert.Contains("确认修建", js);
        Assert.Contains("推荐支付", js);
    }

    [Fact]
    public void PaymentPanelMakesClaimRouteAvailable()
    {
        var js = ProbeScriptRunner.Script;

        // 付款面板已开时必须允许 ClaimRoute，否则 Bot 永远不选修路
        Assert.Contains("else if (hasPayPanel) acts.push('ClaimRoute')", js);
    }

    [Fact]
    public void ConfirmPaymentScriptExists()
    {
        var script = ActionScripts.ConfirmPayment();

        // 先点推荐支付（游戏自己算的合法方案），再确认
        Assert.Contains("推荐支付", script);
        Assert.Contains("确认修建", script);
        Assert.Contains("realClick", script);
    }

    [Fact]
    public void ConfirmPaymentReportsMissingButton()
    {
        var script = ActionScripts.ConfirmPayment();

        // 没有面板时要给出明确原因，不能静默失败
        Assert.Contains("找不到「确认修建」", script);
    }

    [Fact]
    public void ConfirmPaymentHandlesDisabledButton()
    {
        var script = ActionScripts.ConfirmPayment();

        // 资源不够时按钮会置灰，必须能区分「没按钮」和「按钮不可用」
        Assert.Contains("不可用", script);
    }

    [Fact]
    public void ProbeResultCarriesPaymentFields()
    {
        var json = """
        {
          "phase": "Playing",
          "hasPaymentPanel": true,
          "canRecommendPay": true,
          "canConfirmPay": false,
          "paymentHint": "付款面板已打开"
        }
        """;

        var probe = System.Text.Json.JsonSerializer.Deserialize<PageProbe>(json, ProbeJson.Options);

        Assert.NotNull(probe);
        Assert.True(probe!.HasPaymentPanel);
        Assert.True(probe.CanRecommendPay);
        Assert.False(probe.CanConfirmPay);
        Assert.Equal("付款面板已打开", probe.PaymentHint);
    }

    [Fact]
    public void PaymentFieldsDefaultToFalse()
    {
        var probe = System.Text.Json.JsonSerializer.Deserialize<PageProbe>(
            """{"phase":"Playing"}""", ProbeJson.Options);

        Assert.NotNull(probe);
        Assert.False(probe!.HasPaymentPanel);
        Assert.False(probe.CanRecommendPay);
        Assert.False(probe.CanConfirmPay);
    }
}
