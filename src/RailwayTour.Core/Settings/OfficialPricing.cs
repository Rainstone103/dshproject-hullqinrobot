namespace RailwayTour.Core.Settings;

/// <summary>一个模型的官方价格（每百万 token）。</summary>
public sealed record ModelPrice(
    string ModelId,
    decimal InputPerMillion,
    decimal OutputPerMillion,
    string Currency,
    decimal CachedInputPerMillion = 0)
{
    public string CurrencySymbol => string.Equals(Currency, "usd", StringComparison.OrdinalIgnoreCase) ? "$" : "¥";
}

/// <summary>
/// 官方计价表（不要和 Usage.ModelPricing 混淆：那个是「算钱用的单价结构」，这个是「官方价目表查询」。）
///
/// 原则：**只认官方公开价格**，不猜、不估。
/// 查不到的模型统一显示「暂未支持该模型计价器」，而不是给个 0 假装免费。
///
/// DeepSeek 目前所有模型的公开价格相同（缓存未命中：输入 ¥2 / 输出 ¥8 每百万 token），
/// 所以下面按前缀匹配，新增模型只要还是这个价就不用改代码。
/// </summary>
public static class OfficialPricing
{
    /// <summary>查不到价格时的提示文案。</summary>
    public const string UnsupportedText = "暂未支持该模型计价器";

    /// <summary>DeepSeek 官方价格（人民币 / 每百万 token，缓存未命中）。</summary>
    private static readonly ModelPrice DeepSeek = new(
        "deepseek", InputPerMillion: 2m, OutputPerMillion: 8m, Currency: "cny");

    /// <summary>按模型 id 查官方价格。查不到返回 null。</summary>
    public static ModelPrice? Lookup(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return null;
        var id = modelId.Trim().ToLowerInvariant();

        // DeepSeek：deepseek-chat / deepseek-flash / deepseek-v4-pro / deepseek-reasoner…
        // 全部同一个价，按前缀统一给。
        if (id.StartsWith("deepseek", StringComparison.Ordinal))
            return DeepSeek with { ModelId = id };

        return null;
    }

    /// <summary>这个模型有没有官方价格。</summary>
    public static bool IsSupported(string? modelId) => Lookup(modelId) != null;

    /// <summary>给界面用的一句话：有价格就写清楚，没有就说暂未支持。</summary>
    public static string Describe(string? modelId)
    {
        var p = Lookup(modelId);
        if (p == null) return UnsupportedText;
        return $"输入 {p.CurrencySymbol}{p.InputPerMillion:0.##} / 输出 {p.CurrencySymbol}{p.OutputPerMillion:0.##} 每百万 token";
    }
}
