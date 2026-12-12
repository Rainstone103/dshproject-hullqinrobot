using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Usage;

/// <summary>计价币种。</summary>
public enum Currency
{
    /// <summary>人民币。</summary>
    Cny,
    /// <summary>美元。</summary>
    Usd
}

/// <summary>
/// 一次 API 调用的 token 用量与费用。
/// 单价按「每百万 token」记，和各家厂商官网的报价方式一致。
/// </summary>
public sealed class UsageRecord
{
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;

    /// <summary>模型配置 id（对应 ApiEndpoint.Id）。</summary>
    public string ModelId { get; set; } = string.Empty;

    /// <summary>模型显示名。</summary>
    public string ModelName { get; set; } = string.Empty;

    /// <summary>实际模型 ID（如 deepseek-chat）。</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>用途：决策 / 纠偏 / 翻译。</summary>
    public string Purpose { get; set; } = "决策";

    public int PromptTokens { get; set; }

    /// <summary>补全（输出）token，含思考 token。</summary>
    public int CompletionTokens { get; set; }

    /// <summary>命中缓存的输入 token（部分厂商返回）。</summary>
    public int CachedTokens { get; set; }

    public int TotalTokens => PromptTokens + CompletionTokens;

    /// <summary>本次费用（按币种）。</summary>
    public decimal Cost { get; set; }

    public Currency Currency { get; set; } = Currency.Cny;

    public bool Success { get; set; } = true;

    public string CostText => Currency == Currency.Usd
        ? "$" + Cost.ToString("0.000000")
        : "¥" + Cost.ToString("0.000000");
}

/// <summary>
/// 模型计价：每百万 token 的单价。
/// 不同厂商币种不同（DeepSeek 用 ¥，OpenAI 用 $），所以按模型分别记。
/// </summary>
public sealed class ModelPricing
{
    /// <summary>输入（prompt）每百万 token 单价。</summary>
    public decimal InputPerMillion { get; set; }

    /// <summary>输出（completion）每百万 token 单价。</summary>
    public decimal OutputPerMillion { get; set; }

    /// <summary>命中缓存的输入每百万 token 单价（0 = 不区分，按原价）。</summary>
    public decimal CachedInputPerMillion { get; set; }

    public Currency Currency { get; set; } = Currency.Cny;

    public decimal Compute(int promptTokens, int completionTokens, int cachedTokens)
    {
        var cached = Math.Min(Math.Max(cachedTokens, 0), Math.Max(promptTokens, 0));
        var fresh = Math.Max(promptTokens - cached, 0);

        var inRate = InputPerMillion;
        var cachedRate = CachedInputPerMillion > 0 ? CachedInputPerMillion : InputPerMillion;

        return fresh / 1_000_000m * inRate
             + cached / 1_000_000m * cachedRate
             + Math.Max(completionTokens, 0) / 1_000_000m * OutputPerMillion;
    }
}

/// <summary>
/// 用量账本：累计每次调用，按模型/币种汇总。
/// </summary>
public sealed class UsageLedger
{
    private readonly List<UsageRecord> _records = new();
    private readonly object _gate = new();

    public IReadOnlyList<UsageRecord> Records
    {
        get { lock (_gate) return _records.ToList(); }
    }

    public void Add(UsageRecord record)
    {
        lock (_gate) _records.Add(record);
    }

    public void Clear()
    {
        lock (_gate) _records.Clear();
    }

    /// <summary>按模型汇总。</summary>
    public IReadOnlyList<UsageSummary> Summarize()
    {
        lock (_gate)
        {
            return _records
                .GroupBy(r => new { r.ModelId, r.ModelName, r.Currency })
                .Select(g => new UsageSummary
                {
                    ModelId = g.Key.ModelId,
                    ModelName = string.IsNullOrEmpty(g.Key.ModelName) ? g.Key.ModelId : g.Key.ModelName,
                    Currency = g.Key.Currency,
                    Calls = g.Count(),
                    FailedCalls = g.Count(x => !x.Success),
                    PromptTokens = g.Sum(x => x.PromptTokens),
                    CompletionTokens = g.Sum(x => x.CompletionTokens),
                    CachedTokens = g.Sum(x => x.CachedTokens),
                    Cost = g.Sum(x => x.Cost)
                })
                .OrderByDescending(x => x.Cost)
                .ToList();
        }
    }

    /// <summary>总费用（按币种分开，不混算）。</summary>
    public IReadOnlyDictionary<Currency, decimal> TotalByCurrency()
    {
        lock (_gate)
        {
            return _records
                .GroupBy(r => r.Currency)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Cost));
        }
    }

    public int TotalCalls { get { lock (_gate) return _records.Count; } }
    public int TotalPromptTokens { get { lock (_gate) return _records.Sum(x => x.PromptTokens); } }
    public int TotalCompletionTokens { get { lock (_gate) return _records.Sum(x => x.CompletionTokens); } }

    /// <summary>一行摘要，给日志/界面用。</summary>
    public string OneLine()
    {
        var parts = new List<string>
        {
            $"{TotalCalls} 次调用",
            $"输入 {TotalPromptTokens:N0} tok",
            $"输出 {TotalCompletionTokens:N0} tok"
        };

        foreach (var kv in TotalByCurrency().OrderBy(x => x.Key))
        {
            parts.Add(kv.Key == Currency.Usd
                ? $"${kv.Value:0.0000}"
                : $"¥{kv.Value:0.0000}");
        }

        return string.Join(" · ", parts);
    }

    public string ToJson() => JsonSerializer.Serialize(_records, JsonOptions);

    public static UsageLedger FromJson(string json)
    {
        var ledger = new UsageLedger();
        try
        {
            var list = JsonSerializer.Deserialize<List<UsageRecord>>(json, JsonOptions);
            if (list != null)
                foreach (var r in list) ledger.Add(r);
        }
        catch (JsonException)
        {
            // 坏文件就当空的
        }
        return ledger;
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };
}

public sealed class UsageSummary
{
    public string ModelId { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public Currency Currency { get; set; }
    public int Calls { get; set; }
    public int FailedCalls { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int CachedTokens { get; set; }
    public decimal Cost { get; set; }

    public int TotalTokens => PromptTokens + CompletionTokens;

    public string CostText => Currency == Currency.Usd
        ? "$" + Cost.ToString("0.0000")
        : "¥" + Cost.ToString("0.0000");

    public string Display => $"{ModelName}  {Calls} 次  {TotalTokens:N0} tok  {CostText}";
}
