using RailwayTour.Core.Ai;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>官方计价表。原则：只认官方公开价格，查不到就明说「暂未支持」。</summary>
public class OfficialPricingTests
{
    [Theory]
    [InlineData("deepseek-flash")]
    [InlineData("deepseek-v4-pro")]
    [InlineData("deepseek-chat")]
    [InlineData("deepseek-reasoner")]
    public void DeepSeekModelsUseOfficialPrice(string model)
    {
        var p = OfficialPricing.Lookup(model);

        Assert.NotNull(p);
        Assert.Equal(2m, p!.InputPerMillion);    // ¥2 / 百万 输入
        Assert.Equal(8m, p.OutputPerMillion);    // ¥8 / 百万 输出
        Assert.Equal("cny", p.Currency);
        Assert.Equal("¥", p.CurrencySymbol);
    }

    [Fact]
    public void DeepSeekLookupIsCaseInsensitive()
    {
        Assert.NotNull(OfficialPricing.Lookup("DeepSeek-Flash"));
        Assert.NotNull(OfficialPricing.Lookup("  deepseek-flash  "));
    }

    [Theory]
    [InlineData("gpt-4o")]
    [InlineData("claude-3-5-sonnet")]
    [InlineData("qwen-max")]
    [InlineData("glm-4")]
    [InlineData("heuristic")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownModelsAreUnsupported(string? model)
    {
        Assert.Null(OfficialPricing.Lookup(model));
        Assert.False(OfficialPricing.IsSupported(model));
    }

    [Fact]
    public void UnsupportedMessageIsExplicit()
    {
        Assert.Equal("暂未支持该模型计价器", OfficialPricing.Describe("gpt-4o"));
        Assert.Contains("暂未支持", OfficialPricing.UnsupportedText);
    }

    [Fact]
    public void SupportedMessageShowsBothPrices()
    {
        var text = OfficialPricing.Describe("deepseek-flash");

        Assert.Contains("输入", text);
        Assert.Contains("输出", text);
        Assert.Contains("¥2", text);
        Assert.Contains("¥8", text);
        Assert.Contains("每百万 token", text);
    }

    [Fact]
    public void EndpointUsesOfficialPriceOverManual()
    {
        // 手填了错的单价，官方表命中时应该用官方的
        var ep = new ApiEndpoint
        {
            Id = "x",
            Name = "x",
            BaseUrl = "https://api.deepseek.com/v1",
            Model = "deepseek-flash",
            PriceInputPerMillion = 999m,
            PriceOutputPerMillion = 999m
        };

        var pricing = ep.ToPricing();

        Assert.Equal(2m, pricing.InputPerMillion);
        Assert.Equal(8m, pricing.OutputPerMillion);
        Assert.True(ep.HasPricing);
        Assert.Contains("¥2", ep.PricingText);
    }

    [Fact]
    public void EndpointFallsBackToManualWhenUnknownModel()
    {
        var ep = new ApiEndpoint
        {
            Id = "x",
            Name = "x",
            BaseUrl = "https://example.com/v1",
            Model = "some-custom-model",
            PriceInputPerMillion = 5m,
            PriceOutputPerMillion = 15m,
            PriceCurrency = "usd"
        };

        var pricing = ep.ToPricing();

        Assert.Equal(5m, pricing.InputPerMillion);
        Assert.Equal(15m, pricing.OutputPerMillion);
        Assert.Equal(RailwayTour.Core.Usage.Currency.Usd, pricing.Currency);
    }

    [Fact]
    public void UnknownModelWithoutManualPriceHasNoPricing()
    {
        var ep = new ApiEndpoint
        {
            Id = "x", Name = "x",
            BaseUrl = "https://example.com/v1",
            Model = "mystery-model"
        };

        Assert.False(ep.HasPricing);
        Assert.Equal(OfficialPricing.UnsupportedText, ep.PricingText);
    }

    [Fact]
    public void LocalAlgoHasNoPricing()
    {
        var ep = new ApiEndpoint
        {
            Id = LocalBrain.FixedId,
            Name = LocalBrain.DisplayName,
            BaseUrl = "",
            Model = "heuristic"
        };

        Assert.False(ep.HasPricing);
        Assert.Equal(OfficialPricing.UnsupportedText, ep.PricingText);
    }
}
