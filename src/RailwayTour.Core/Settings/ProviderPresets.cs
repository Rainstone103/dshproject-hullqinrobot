namespace RailwayTour.Core.Settings;

/// <summary>
/// 主流厂商预设：选厂商就自动填好 BaseUrl、模型列表、计价和思考强度映射。
///
/// 说明：各家的“思考强度”字段并不统一，这里记下每家的真实参数名，
/// 调用时按 <see cref="ThinkingStyle"/> 走不同分支。
/// </summary>
public sealed class ProviderPreset
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public required string BaseUrl { get; init; }

    /// <summary>常见模型（点「检测 Key」后会优先用接口返回的真实列表覆盖）。</summary>
    public required string[] Models { get; init; }

    /// <summary>思考强度的传参方式。</summary>
    public ThinkingStyle Style { get; init; } = ThinkingStyle.None;

    /// <summary>输入每百万 token 单价（该厂商代表模型的参考价）。</summary>
    public decimal PriceIn { get; init; }

    /// <summary>输出每百万 token 单价。</summary>
    public decimal PriceOut { get; init; }

    public string Currency { get; init; } = "cny";

    /// <summary>该厂商是否有思考强度概念。</summary>
    public bool SupportsThinking => Style != ThinkingStyle.None;

    public override string ToString() => Name;
}

/// <summary>思考强度在各家的传参方式。</summary>
public enum ThinkingStyle
{
    /// <summary>不支持，忽略。</summary>
    None = 0,

    /// <summary>OpenAI 风格：reasoning_effort = low/medium/high。</summary>
    ReasoningEffort,

    /// <summary>DeepSeek / Qwen 风格：thinking = {type: enabled/disabled}。</summary>
    ThinkingToggle,

    /// <summary>智谱 GLM：thinking = {type: enabled}，且不支持分级。</summary>
    ThinkingEnabled,

    /// <summary>Claude 风格：thinking = {type: enabled, budget_tokens: N}。</summary>
    AnthropicBudget
}

public static class ProviderPresets
{
    /// <summary>主流厂商（有官方 OpenAI 兼容端点）。</summary>
    public static IReadOnlyList<ProviderPreset> Mainstream { get; } = new[]
    {
        new ProviderPreset
        {
            Key = "deepseek", Name = "DeepSeek", BaseUrl = "https://api.deepseek.com/v1",
            Models = new[] { "deepseek-chat", "deepseek-reasoner" },
            Style = ThinkingStyle.ThinkingToggle,
            PriceIn = 2m, PriceOut = 8m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "qwen", Name = "通义千问 Qwen", BaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1",
            Models = new[] { "qwen-max", "qwen-plus", "qwen-turbo", "qwen3-max" },
            Style = ThinkingStyle.ThinkingToggle,
            PriceIn = 2.4m, PriceOut = 9.6m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "mimo", Name = "小米 MiMo", BaseUrl = "https://api.xiaomimimo.com/v1",
            Models = new[] { "mimo-v2-flash", "mimo-v2" },
            Style = ThinkingStyle.ThinkingToggle,
            PriceIn = 0.7m, PriceOut = 2.8m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "glm", Name = "智谱 GLM", BaseUrl = "https://open.bigmodel.cn/api/paas/v4",
            Models = new[] { "glm-4.6", "glm-4.5", "glm-4-plus", "glm-4-flash" },
            Style = ThinkingStyle.ThinkingEnabled,
            PriceIn = 4m, PriceOut = 16m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "kimi", Name = "月之暗面 Kimi", BaseUrl = "https://api.moonshot.cn/v1",
            Models = new[] { "kimi-k2-turbo-preview", "moonshot-v1-8k", "moonshot-v1-32k" },
            Style = ThinkingStyle.None,
            PriceIn = 4m, PriceOut = 16m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "minimax", Name = "MiniMax", BaseUrl = "https://api.minimax.chat/v1",
            Models = new[] { "MiniMax-M2", "abab6.5s-chat" },
            Style = ThinkingStyle.None,
            PriceIn = 1m, PriceOut = 8m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "doubao", Name = "字节豆包 Doubao", BaseUrl = "https://ark.cn-beijing.volces.com/api/v3",
            Models = new[] { "doubao-seed-1-6", "doubao-pro-32k" },
            Style = ThinkingStyle.ThinkingToggle,
            PriceIn = 0.8m, PriceOut = 2m, Currency = "cny"
        },
        new ProviderPreset
        {
            Key = "gpt", Name = "OpenAI GPT", BaseUrl = "https://api.openai.com/v1",
            Models = new[] { "gpt-5", "gpt-4.1", "gpt-4o", "gpt-4o-mini", "o3", "o4-mini" },
            Style = ThinkingStyle.ReasoningEffort,
            PriceIn = 2.5m, PriceOut = 10m, Currency = "usd"
        },
        new ProviderPreset
        {
            Key = "claude", Name = "Anthropic Claude", BaseUrl = "https://api.anthropic.com/v1",
            Models = new[] { "claude-sonnet-4-5", "claude-opus-4-1", "claude-haiku-4-5" },
            Style = ThinkingStyle.AnthropicBudget,
            PriceIn = 3m, PriceOut = 15m, Currency = "usd"
        },
        new ProviderPreset
        {
            Key = "gemini", Name = "Google Gemini", BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
            Models = new[] { "gemini-2.5-pro", "gemini-2.5-flash" },
            Style = ThinkingStyle.ReasoningEffort,
            PriceIn = 1.25m, PriceOut = 10m, Currency = "usd"
        }
    };

    /// <summary>非主流：用户自己填 OpenAI 兼容地址。</summary>
    public static ProviderPreset Custom { get; } = new()
    {
        Key = "custom", Name = "自定义（OpenAI 兼容）", BaseUrl = "",
        Models = Array.Empty<string>(),
        Style = ThinkingStyle.None,
        PriceIn = 0m, PriceOut = 0m
    };

    public static ProviderPreset? Find(string? key) =>
        Mainstream.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 思考强度 → 各家的传参片段。返回 null 表示这家不支持/不发送。
    /// </summary>
    public static Dictionary<string, object>? ThinkingPayload(ThinkingStyle style, ThinkingLevel level)
    {
        if (style == ThinkingStyle.None || level == ThinkingLevel.None) return null;

        return style switch
        {
            ThinkingStyle.ReasoningEffort => new Dictionary<string, object>
            {
                ["reasoning_effort"] = level switch
                {
                    ThinkingLevel.Low => "low",
                    ThinkingLevel.Medium => "medium",
                    ThinkingLevel.High => "high",
                    ThinkingLevel.XHigh => "high",   // OpenAI 只认到 high
                    ThinkingLevel.Max => "high",
                    _ => "medium"
                }
            },
            ThinkingStyle.ThinkingToggle => new Dictionary<string, object>
            {
                ["thinking"] = new Dictionary<string, object> { ["type"] = "enabled" }
            },
            ThinkingStyle.ThinkingEnabled => new Dictionary<string, object>
            {
                ["thinking"] = new Dictionary<string, object> { ["type"] = "enabled" }
            },
            ThinkingStyle.AnthropicBudget => new Dictionary<string, object>
            {
                ["thinking"] = new Dictionary<string, object>
                {
                    ["type"] = "enabled",
                    ["budget_tokens"] = level switch
                    {
                        ThinkingLevel.Low => 2048,
                        ThinkingLevel.Medium => 4096,
                        ThinkingLevel.High => 8192,
                        ThinkingLevel.XHigh => 16384,
                        ThinkingLevel.Max => 32768,
                        _ => 4096
                    }
                }
            },
            _ => null
        };
    }
}
