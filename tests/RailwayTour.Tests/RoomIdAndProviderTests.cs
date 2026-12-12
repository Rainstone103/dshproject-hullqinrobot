using RailwayTour.Core.Games;
using RailwayTour.Core.Settings;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 房间号规则。
/// 站点前端只保留 [a-zA-Z0-9]，中文/符号/超长都会 404，所以入口必须拦住。
/// </summary>
public class RoomIdTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("abc123")]
    [InlineData("ABCDEFGH")]
    [InlineData("12345678")]
    public void AcceptsLettersAndDigitsUpTo8(string id)
        => Assert.Null(GameProfile.ValidateRoomId(id));

    [Theory]
    [InlineData("123456789")]        // 9 位
    [InlineData("abcdefghij")]       // 10 位
    [InlineData("zhufinal1")]        // 用户踩过的例子：9 位
    public void RejectsTooLong(string id)
    {
        var err = GameProfile.ValidateRoomId(id);
        Assert.NotNull(err);
        Assert.Contains("8", err);
    }

    [Theory]
    [InlineData("房间一")]
    [InlineData("abc中文")]
    [InlineData("房间abc")]
    public void RejectsChinese(string id)
    {
        var err = GameProfile.ValidateRoomId(id);
        Assert.NotNull(err);
        Assert.Contains("中文", err);
    }

    [Theory]
    [InlineData("ab-c")]
    [InlineData("ab_c")]
    [InlineData("ab c")]
    [InlineData("ab.c")]
    public void RejectsSymbols(string id)
        => Assert.NotNull(GameProfile.ValidateRoomId(id));

    [Fact]
    public void RejectsEmpty() => Assert.NotNull(GameProfile.ValidateRoomId(""));

    [Fact]
    public void SanitizeStripsChineseAndSymbols()
    {
        Assert.Equal("abc", GameProfile.SanitizeRoomId("房ab间c"));
        Assert.Equal("abc123", GameProfile.SanitizeRoomId("ab-c_1 23"));
    }

    [Fact]
    public void SanitizeTruncatesTo8()
    {
        Assert.Equal("abcdefgh", GameProfile.SanitizeRoomId("abcdefghijkl"));
        Assert.Equal(8, GameProfile.SanitizeRoomId("123456789012").Length);
    }

    [Fact]
    public void SanitizeOfPureChineseIsEmpty()
        => Assert.Equal(string.Empty, GameProfile.SanitizeRoomId("房间号"));

    [Fact]
    public void RoomUrlJoinsBaseAndId()
    {
        var url = GameProfile.RailwayUs.RoomUrl("abc123");
        Assert.Equal("https://game.hullqin.cn/tlhy/abc123", url);
    }
}

/// <summary>厂商预设：地址、模型、思考强度映射。</summary>
public class ProviderPresetTests
{
    [Fact]
    public void MainstreamCoversRequestedVendors()
    {
        var keys = ProviderPresets.Mainstream.Select(p => p.Key).ToHashSet();

        // 用户点名要的：deepseek / qwen / mimo / glm / kimi / minimax / doubao / gpt / claude / gemini
        foreach (var k in new[] { "deepseek", "qwen", "mimo", "glm", "kimi", "minimax", "doubao", "gpt", "claude", "gemini" })
            Assert.Contains(k, keys);
    }

    [Fact]
    public void EveryPresetHasUsableUrlAndModel()
    {
        foreach (var p in ProviderPresets.Mainstream)
        {
            Assert.StartsWith("https://", p.BaseUrl);
            Assert.NotEmpty(p.Models);
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
        }
    }

    [Fact]
    public void FindIsCaseInsensitive()
    {
        Assert.NotNull(ProviderPresets.Find("DeepSeek"));
        Assert.NotNull(ProviderPresets.Find("GEMINI"));
        Assert.Null(ProviderPresets.Find("nope"));
    }

    [Fact]
    public void ThinkingPayloadNoneForUnsupportedVendor()
    {
        // Kimi / MiniMax 没有思考强度参数
        Assert.Null(ProviderPresets.ThinkingPayload(ThinkingStyle.None, ThinkingLevel.High));
    }

    [Fact]
    public void ThinkingPayloadEmptyWhenLevelIsNone()
    {
        Assert.Null(ProviderPresets.ThinkingPayload(ThinkingStyle.ReasoningEffort, ThinkingLevel.None));
        Assert.Null(ProviderPresets.ThinkingPayload(ThinkingStyle.ThinkingToggle, ThinkingLevel.None));
    }

    [Fact]
    public void ReasoningEffortUsesWireValues()
    {
        var p = ProviderPresets.ThinkingPayload(ThinkingStyle.ReasoningEffort, ThinkingLevel.Medium);
        Assert.NotNull(p);
        Assert.Equal("medium", p!["reasoning_effort"]);

        var hi = ProviderPresets.ThinkingPayload(ThinkingStyle.ReasoningEffort, ThinkingLevel.High);
        Assert.Equal("high", hi!["reasoning_effort"]);
    }

    [Fact]
    public void ThinkingToggleSendsEnabledFlag()
    {
        var p = ProviderPresets.ThinkingPayload(ThinkingStyle.ThinkingToggle, ThinkingLevel.Low);
        Assert.NotNull(p);
        var thinking = Assert.IsType<Dictionary<string, object>>(p!["thinking"]);
        Assert.Equal("enabled", thinking["type"]);
    }

    [Fact]
    public void AnthropicBudgetScalesWithLevel()
    {
        var low = ProviderPresets.ThinkingPayload(ThinkingStyle.AnthropicBudget, ThinkingLevel.Low);
        var max = ProviderPresets.ThinkingPayload(ThinkingStyle.AnthropicBudget, ThinkingLevel.Max);

        var lowT = Assert.IsType<Dictionary<string, object>>(low!["thinking"]);
        var maxT = Assert.IsType<Dictionary<string, object>>(max!["thinking"]);

        Assert.True((int)maxT["budget_tokens"] > (int)lowT["budget_tokens"]);
    }

    [Fact]
    public void UsdVendorsMarkedCorrectly()
    {
        Assert.Equal("usd", ProviderPresets.Find("gpt")!.Currency);
        Assert.Equal("usd", ProviderPresets.Find("claude")!.Currency);
        Assert.Equal("cny", ProviderPresets.Find("deepseek")!.Currency);
    }

    [Fact]
    public void CustomHasNoPresetUrl()
        => Assert.Equal(string.Empty, ProviderPresets.Custom.BaseUrl);
}

/// <summary>检测 Key 时解析 /models 响应。</summary>
public class ModelDiscoveryTests
{
    [Fact]
    public void ParsesOpenAiStyle()
    {
        var models = ModelDiscovery.ParseModels("""
        {"object":"list","data":[{"id":"gpt-4o"},{"id":"gpt-4o-mini"}]}
        """);
        Assert.Equal(2, models.Count);
        Assert.Contains("gpt-4o", models);
    }

    [Fact]
    public void ParsesModelsKey()
    {
        var models = ModelDiscovery.ParseModels("""{"models":[{"name":"qwen-max"}]}""");
        Assert.Single(models);
        Assert.Equal("qwen-max", models[0]);
    }

    [Fact]
    public void ParsesBareArrayOfStrings()
        => Assert.Equal(2, ModelDiscovery.ParseModels("""["a","b"]""").Count);

    [Fact]
    public void DeduplicatesAndSorts()
    {
        var models = ModelDiscovery.ParseModels("""
        {"data":[{"id":"b"},{"id":"a"},{"id":"b"}]}
        """);
        Assert.Equal(new[] { "a", "b" }, models);
    }

    [Fact]
    public void GarbageReturnsEmpty()
    {
        Assert.Empty(ModelDiscovery.ParseModels("not json"));
        Assert.Empty(ModelDiscovery.ParseModels("{}"));
    }

    [Fact]
    public async Task MissingUrlOrKeyFailsFast()
    {
        var noUrl = await ModelDiscovery.ProbeAsync("", "k");
        Assert.False(noUrl.Ok);
        Assert.Contains("地址", noUrl.Message);

        var noKey = await ModelDiscovery.ProbeAsync("https://x/v1", "");
        Assert.False(noKey.Ok);
        Assert.Contains("Key", noKey.Message);
    }
}
