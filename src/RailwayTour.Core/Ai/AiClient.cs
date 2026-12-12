using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RailwayTour.Core.Settings;

namespace RailwayTour.Core.Ai;

public sealed record AiReply(bool Success, string? Content, string RawResponse, string? Error)
{
    public static AiReply Fail(string error) => new(false, null, string.Empty, error);

    /// <summary>输入 token（响应里的 usage.prompt_tokens）。</summary>
    public int PromptTokens { get; init; }

    /// <summary>输出 token（usage.completion_tokens，含思考）。</summary>
    public int CompletionTokens { get; init; }

    /// <summary>命中缓存的输入 token。</summary>
    public int CachedTokens { get; init; }

    /// <summary>本次用途（决策 / 纠偏 / 翻译），用于账本归类。</summary>
    public string Purpose { get; init; } = "决策";
}

/// <summary>
/// 极简 OpenAI 兼容 chat/completions 客户端。DeepSeek / OpenAI / Ollama / 各类中转都走它。
/// 支持 reasoning_effort（思考强度）与自定义 extra body。
/// </summary>
public sealed class AiClient : IDisposable
{
    private readonly HttpClient _http;

    /// <summary>用量账本；为 null 则不记账。</summary>
    public Usage.UsageLedger? Ledger { get; init; }

    /// <summary>每次记账后的回调（用于实时刷新界面）。</summary>
    public Action<Usage.UsageRecord>? OnUsage { get; init; }

    public AiClient() : this(null) { }

    public AiClient(Usage.UsageLedger? ledger)
    {
        Ledger = ledger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(300) };
    }

    public async Task<AiReply> ChatAsync(ApiEndpoint endpoint, string systemPrompt, string userPrompt,
        CancellationToken ct = default, string purpose = "决策")
    {
        if (string.IsNullOrWhiteSpace(endpoint.BaseUrl))
            return AiReply.Fail("未配置 BaseUrl");

        var url = endpoint.BaseUrl.TrimEnd('/');
        if (!url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            url += "/chat/completions";

        var payload = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = userPrompt }
            },
            ["temperature"] = endpoint.Temperature,
            ["max_tokens"] = endpoint.MaxTokens,
            ["stream"] = false
        };

        if (endpoint.Thinking != ThinkingLevel.None)
            payload["reasoning_effort"] = endpoint.Thinking.ToWire();

        if (endpoint.UseJsonMode)
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };

        MergeExtra(payload, endpoint.ExtraJson);

        var body = payload.ToJsonString(new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        var apiKey = endpoint.ResolveApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, endpoint.TimeoutSeconds)));

        try
        {
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return AiReply.Fail($"HTTP {(int)resp.StatusCode}: {Truncate(text, 400)}");

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return AiReply.Fail("响应里没有 choices");

            var message = choices[0].GetProperty("message");
            var content = message.TryGetProperty("content", out var c) ? c.GetString() : null;

            // reasoning 模型有时把内容放 reasoning_content，内容为空时兜底
            if (string.IsNullOrWhiteSpace(content) && message.TryGetProperty("reasoning_content", out var rc))
                content = rc.GetString();

            // 解析 usage（各家字段名略有差异，都兜一下）
            var (prompt, completion, cached) = ParseUsage(root);

            var reply = new AiReply(true, content, text, null)
            {
                PromptTokens = prompt,
                CompletionTokens = completion,
                CachedTokens = cached,
                Purpose = purpose
            };
            Record(endpoint, reply);
            return reply;
        }
        catch (OperationCanceledException)
        {
            return AiReply.Fail("请求超时或被取消");
        }
        catch (Exception ex)
        {
            return AiReply.Fail(ex.GetBaseException().Message);
        }
    }

    /// <summary>记账：把一次调用的 token 与费用写入账本。</summary>
    private void Record(ApiEndpoint endpoint, AiReply reply)
    {
        if (Ledger == null) return;
        if (reply.PromptTokens == 0 && reply.CompletionTokens == 0) return;

        var pricing = endpoint.ToPricing();
        var record = new Usage.UsageRecord
        {
            ModelId = endpoint.Id,
            ModelName = endpoint.Name,
            Model = endpoint.Model,
            Purpose = reply.Purpose,
            PromptTokens = reply.PromptTokens,
            CompletionTokens = reply.CompletionTokens,
            CachedTokens = reply.CachedTokens,
            Currency = pricing.Currency,
            Cost = pricing.Compute(reply.PromptTokens, reply.CompletionTokens, reply.CachedTokens),
            Success = reply.Success
        };

        Ledger.Add(record);
        OnUsage?.Invoke(record);
    }

    /// <summary>从响应里取 token 用量，兼容几种常见字段名。</summary>
    private static (int Prompt, int Completion, int Cached) ParseUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return (0, 0, 0);

        var prompt = ReadInt(usage, "prompt_tokens", "input_tokens");
        var completion = ReadInt(usage, "completion_tokens", "output_tokens");
        var cached = ReadInt(usage, "cached_tokens", "cache_read_input_tokens");

        // OpenAI 风格：usage.prompt_tokens_details.cached_tokens
        if (cached == 0 && usage.TryGetProperty("prompt_tokens_details", out var details)
                        && details.ValueKind == JsonValueKind.Object)
            cached = ReadInt(details, "cached_tokens");

        // DeepSeek 风格：usage.prompt_cache_hit_tokens
        if (cached == 0)
            cached = ReadInt(usage, "prompt_cache_hit_tokens");

        return (prompt, completion, cached);
    }

    private static int ReadInt(JsonElement obj, params string[] names)
    {
        foreach (var n in names)
        {
            if (obj.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i))
                return i;
        }
        return 0;
    }

    /// <summary>模型没按 JSON 输出时，再来一次“只输出 JSON”的纠偏请求。</summary>
    public async Task<string?> ForceJsonAsync(ApiEndpoint endpoint, string content, CancellationToken ct = default)
    {
        var reply = await ChatAsync(
            endpoint,
            "你是 JSON 转换器。只输出一个 JSON 对象，不要 Markdown、不要解释。",
            "把下面内容转成 JSON，字段只允许 action/color/routeId/useColor/ticketIds/reasoning：\n" + Truncate(content, 4000),
            ct, "纠偏").ConfigureAwait(false);
        return reply.Success ? reply.Content : null;
    }

    /// <summary>翻译思考文本。</summary>
    public async Task<string?> TranslateAsync(ApiEndpoint endpoint, string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var reply = await ChatAsync(
            endpoint,
            "你是翻译器。把用户给的文本翻译成简体中文，保留原意与术语，不要添加解释。",
            Truncate(text, 6000),
            ct, "翻译").ConfigureAwait(false);
        return reply.Success ? reply.Content?.Trim() : null;
    }

    private static void MergeExtra(JsonObject payload, string extraJson)
    {
        if (string.IsNullOrWhiteSpace(extraJson)) return;
        try
        {
            var extra = JsonNode.Parse(extraJson) as JsonObject;
            if (extra == null) return;
            foreach (var kv in extra.ToList())
            {
                payload[kv.Key] = kv.Value?.DeepClone();
            }
        }
        catch (JsonException)
        {
            // 忽略非法 extra
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    public void Dispose() => _http.Dispose();
}
