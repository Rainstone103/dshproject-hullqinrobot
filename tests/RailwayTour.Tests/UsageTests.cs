using RailwayTour.Core.Settings;
using RailwayTour.Core.Usage;
using Xunit;

namespace RailwayTour.Tests;

public class PricingTests
{
    [Fact]
    public void ComputesCostAtPerMillionRates()
    {
        var pricing = new ModelPricing
        {
            InputPerMillion = 2m,     // ¥2 / 百万
            OutputPerMillion = 8m,    // ¥8 / 百万
            Currency = Currency.Cny
        };

        // 100 万输入 + 100 万输出 = 2 + 8 = 10
        Assert.Equal(10m, pricing.Compute(1_000_000, 1_000_000, 0));
    }

    [Fact]
    public void ComputesSmallUsage()
    {
        var pricing = new ModelPricing { InputPerMillion = 2m, OutputPerMillion = 8m };
        // 1000 输入 + 500 输出 = 0.002 + 0.004 = 0.006
        Assert.Equal(0.006m, pricing.Compute(1000, 500, 0));
    }

    [Fact]
    public void CachedTokensUseDiscountedRate()
    {
        var pricing = new ModelPricing
        {
            InputPerMillion = 2m,
            OutputPerMillion = 8m,
            CachedInputPerMillion = 0.5m
        };

        // 600 缓存 + 400 新增 + 0 输出 = 600*0.5/1e6 + 400*2/1e6 = 0.0003 + 0.0008 = 0.0011
        Assert.Equal(0.0011m, pricing.Compute(1000, 0, 600));
    }

    [Fact]
    public void CachedFallsBackToInputRateWhenUnset()
    {
        var pricing = new ModelPricing { InputPerMillion = 2m, OutputPerMillion = 8m, CachedInputPerMillion = 0 };
        // 缓存未单独定价 → 与普通输入同价
        Assert.Equal(pricing.Compute(1000, 0, 0), pricing.Compute(1000, 0, 600));
    }

    [Fact]
    public void CachedCannotExceedPrompt()
    {
        var pricing = new ModelPricing { InputPerMillion = 2m, OutputPerMillion = 8m, CachedInputPerMillion = 0.5m };
        // 缓存数大于输入数时按输入数封顶，不会算出负数
        Assert.Equal(pricing.Compute(1000, 0, 1000), pricing.Compute(1000, 0, 5000));
    }
}

public class UsageLedgerTests
{
    private static UsageRecord Rec(string model, int p, int c, decimal cost, Currency cur = Currency.Cny) => new()
    {
        ModelId = model, ModelName = model, Model = model,
        PromptTokens = p, CompletionTokens = c, Cost = cost, Currency = cur
    };

    [Fact]
    public void SummarizesPerModel()
    {
        var ledger = new UsageLedger();
        ledger.Add(Rec("a", 100, 50, 0.01m));
        ledger.Add(Rec("a", 200, 80, 0.02m));
        ledger.Add(Rec("b", 300, 90, 0.05m));

        var sums = ledger.Summarize();
        Assert.Equal(2, sums.Count);

        var a = sums.First(s => s.ModelId == "a");
        Assert.Equal(2, a.Calls);
        Assert.Equal(300, a.PromptTokens);
        Assert.Equal(130, a.CompletionTokens);
        Assert.Equal(0.03m, a.Cost);

        // 按花费降序
        Assert.Equal("b", sums[0].ModelId);
    }

    [Fact]
    public void KeepsCurrenciesSeparate()
    {
        var ledger = new UsageLedger();
        ledger.Add(Rec("deepseek", 100, 50, 0.01m, Currency.Cny));
        ledger.Add(Rec("gpt", 100, 50, 0.02m, Currency.Usd));

        var totals = ledger.TotalByCurrency();
        Assert.Equal(0.01m, totals[Currency.Cny]);
        Assert.Equal(0.02m, totals[Currency.Usd]);
    }

    [Fact]
    public void OneLineMentionsBothCurrencies()
    {
        var ledger = new UsageLedger();
        ledger.Add(Rec("deepseek", 1000, 500, 0.006m, Currency.Cny));
        ledger.Add(Rec("gpt", 1000, 500, 0.02m, Currency.Usd));

        var line = ledger.OneLine();
        Assert.Contains("¥", line);
        Assert.Contains("$", line);
        Assert.Contains("2 次调用", line);
    }

    [Fact]
    public void SurvivesJsonRoundTrip()
    {
        var ledger = new UsageLedger();
        ledger.Add(Rec("deepseek", 1234, 567, 0.0099m));

        var back = UsageLedger.FromJson(ledger.ToJson());
        Assert.Single(back.Records);
        Assert.Equal(1234, back.Records[0].PromptTokens);
        Assert.Equal(567, back.Records[0].CompletionTokens);
        Assert.Equal(0.0099m, back.Records[0].Cost);
    }

    [Fact]
    public void BadJsonYieldsEmptyLedger()
    {
        var back = UsageLedger.FromJson("not json");
        Assert.Empty(back.Records);
    }
}

public class EndpointPricingTests
{
    [Fact]
    public void ConvertsEndpointToPricing()
    {
        var ep = new ApiEndpoint
        {
            PriceInputPerMillion = 2m,
            PriceOutputPerMillion = 8m,
            PriceCurrency = "cny"
        };

        var p = ep.ToPricing();
        Assert.Equal(2m, p.InputPerMillion);
        Assert.Equal(Currency.Cny, p.Currency);
        Assert.True(ep.HasPricing);
    }

    [Fact]
    public void UsdCurrencyParsed()
    {
        var ep = new ApiEndpoint { PriceCurrency = "USD", PriceInputPerMillion = 0.15m };
        Assert.Equal(Currency.Usd, ep.ToPricing().Currency);
    }

    [Fact]
    public void NoPricingWhenAllZero()
    {
        var ep = new ApiEndpoint();
        Assert.False(ep.HasPricing);
    }
}
