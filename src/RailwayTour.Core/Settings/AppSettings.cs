using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Settings;

/// <summary>思考强度：映射到 OpenAI 兼容接口的 reasoning_effort 字段。</summary>
public enum ThinkingLevel
{
    /// <summary>不思考，直接出结果（reasoning_effort 不发送）。</summary>
    None = 0,
    Low,
    Medium,
    High,
    XHigh,
    Max
}

public static class ThinkingLevelExtensions
{
    public static string ToWire(this ThinkingLevel level) => level switch
    {
        ThinkingLevel.Low => "low",
        ThinkingLevel.Medium => "medium",
        ThinkingLevel.High => "high",
        ThinkingLevel.XHigh => "xhigh",
        ThinkingLevel.Max => "max",
        _ => string.Empty
    };

    public static string ToDisplay(this ThinkingLevel level) => level switch
    {
        ThinkingLevel.None => "不思考",
        ThinkingLevel.Low => "low",
        ThinkingLevel.Medium => "medium",
        ThinkingLevel.High => "high",
        ThinkingLevel.XHigh => "xhigh",
        ThinkingLevel.Max => "max",
        _ => "不思考"
    };
}

/// <summary>模型池里的一个 API 端点（一个厂商 + 一个模型 + 一个思考强度）。</summary>
public sealed class ApiEndpoint
{
    /// <summary>唯一 id，供下拉框引用。</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>显示名，如 “DeepSeek-chat”。</summary>
    public string Name { get; set; } = "新模型";

    /// <summary>昵称：模型池里给这个模型起的短名（下拉框显示它，留空则用 Name）。</summary>
    public string Nickname { get; set; } = string.Empty;

    /// <summary>厂商显示名，如 “DeepSeek”。</summary>
    public string Provider { get; set; } = "DeepSeek";

    /// <summary>OpenAI 兼容 base url。</summary>
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";

    /// <summary>API Key（内存中是明文；落盘时由 AppSettings 转成密文）。</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>落盘用的密文（settings.json 里存这个，不存明文）。</summary>
    public string ApiKeyEncrypted { get; set; } = string.Empty;

    /// <summary>
    /// 取真正可用的 Key：环境变量 &gt; 内存明文 &gt; 解密密文。
    /// </summary>
    public string ResolveApiKey()
    {
        var fromStore = SecretStore.Resolve(Id, ApiKeyEncrypted);
        return string.IsNullOrWhiteSpace(fromStore) ? ApiKey : fromStore;
    }

    /// <summary>设置 Key：同时写环境变量并生成密文。</summary>
    public void SetApiKey(string? plain)
    {
        ApiKey = plain ?? string.Empty;
        ApiKeyEncrypted = SecretStore.Save(Id, plain);
    }

    /// <summary>落盘前调用：把明文转成密文，清掉明文。</summary>
    public void SealSecret()
    {
        if (string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiKeyEncrypted))
            return;   // 只有密文，保持原样

        ApiKeyEncrypted = SecretStore.Save(Id, ApiKey);
        ApiKey = string.Empty;   // 不把明文写进文件
    }

    /// <summary>模型 id（如 deepseek-flash）。空 = 还没选，不计价。</summary>
    public string Model { get; set; } = string.Empty;

    public ThinkingLevel Thinking { get; set; } = ThinkingLevel.None;

    public double Temperature { get; set; } = 0.7;

    public int MaxTokens { get; set; } = 900;

    /// <summary>
    /// 模型的上下文窗口（token）。0 表示未知，按 32K 保守估。
    /// 用来判断「上下文用到 80% 了，该压缩」。
    /// </summary>
    public int ContextWindow { get; set; }

    public int TimeoutSeconds { get; set; } = 120;

    /// <summary>请求体里额外塞的 JSON（原样合并），用于特殊厂商参数。</summary>
    public string ExtraJson { get; set; } = string.Empty;

    /// <summary>是否带 response_format={"type":"json_object"}。</summary>
    public bool UseJsonMode { get; set; } = true;

    /// <summary>计价：输入每百万 token 单价。</summary>
    public decimal PriceInputPerMillion { get; set; }

    /// <summary>计价：输出每百万 token 单价。</summary>
    public decimal PriceOutputPerMillion { get; set; }

    /// <summary>计价：命中缓存的输入每百万 token 单价（0 = 不区分）。</summary>
    public decimal PriceCachedInputPerMillion { get; set; }

    /// <summary>计价币种：cny = ¥，usd = $。</summary>
    public string PriceCurrency { get; set; } = "cny";

    /// <summary>
    /// 转成计价对象。
    ///
    /// 优先用**官方价格表**（<see cref="OfficialPricing"/>），这样模型价格变了不用改设置。
    /// 官方表里查不到时才回退到手填单价；手填也空着就按 0 计（不计费），
    /// 界面上会显示「暂未支持该模型计价器」。
    /// </summary>
    public Usage.ModelPricing ToPricing()
    {
        var official = OfficialPricing.Lookup(Model);
        if (official != null)
        {
            return new Usage.ModelPricing
            {
                InputPerMillion = official.InputPerMillion,
                OutputPerMillion = official.OutputPerMillion,
                CachedInputPerMillion = official.CachedInputPerMillion,
                Currency = string.Equals(official.Currency, "usd", StringComparison.OrdinalIgnoreCase)
                    ? Usage.Currency.Usd
                    : Usage.Currency.Cny
            };
        }

        return new Usage.ModelPricing
        {
            InputPerMillion = PriceInputPerMillion,
            OutputPerMillion = PriceOutputPerMillion,
            CachedInputPerMillion = PriceCachedInputPerMillion,
            Currency = string.Equals(PriceCurrency, "usd", StringComparison.OrdinalIgnoreCase)
                ? Usage.Currency.Usd
                : Usage.Currency.Cny
        };
    }

    /// <summary>是否配置了计价（官方表命中，或手填了单价）。</summary>
    public bool HasPricing => OfficialPricing.IsSupported(Model) || PriceInputPerMillion > 0 || PriceOutputPerMillion > 0;

    /// <summary>计价说明：有官方价格就写清楚，没有就说暂未支持。</summary>
    public string PricingText => OfficialPricing.Describe(Model);

    public ApiEndpoint Clone() => (ApiEndpoint)MemberwiseClone();

    /// <summary>下拉框/界面显示用：昵称优先，否则用 Name。</summary>
    public string Display => string.IsNullOrWhiteSpace(Nickname) ? Name : Nickname;

    /// <summary>下拉框里的完整标签：昵称 · 模型 · 思考强度。</summary>
    public string DisplayLong
    {
        get
        {
            var parts = new List<string> { Display };
            if (!string.IsNullOrWhiteSpace(Model) && !string.Equals(Model, Display, StringComparison.Ordinal))
                parts.Add(Model);
            if (Thinking != ThinkingLevel.None) parts.Add(Thinking.ToDisplay());
            return string.Join(" · ", parts);
        }
    }

    public override string ToString() => $"{Display} [{Thinking.ToDisplay()}]";
}

public sealed class AppSettings
{
    /// <summary>游戏版本：us = 美国版 tlhy，eu = 欧洲版 tlhyoz。</summary>
    public string Variant { get; set; } = "us";

    public string SiteBaseUrl { get; set; } = "https://game.hullqin.cn/tlhy";

    /// <summary>美国版地址。</summary>
    public string UsBaseUrl { get; set; } = "https://game.hullqin.cn/tlhy";

    /// <summary>欧洲版地址。</summary>
    public string EuBaseUrl { get; set; } = "https://game.hullqin.cn/tlhyoz";

    /// <summary>按版本取实际使用的地址。</summary>
    public string ResolvedBaseUrl => string.Equals(Variant, "eu", StringComparison.OrdinalIgnoreCase)
        ? EuBaseUrl
        : UsBaseUrl;

    /// <summary>房主开局时选择的牌组（空=保持页面默认）。</summary>
    public string DeckName { get; set; } = string.Empty;

    /// <summary>房主开局时指定人数（0=按已坐人数）。</summary>
    public int ExpectedPlayers { get; set; }

    /// <summary>玩家窗口 UA：与系统浏览器不同（默认伪装成手机浏览器）。</summary>
    public string UserAgent { get; set; } =
        "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1 RailwayTourBot/1.0";

    /// <summary>NPC 的 UA 列表，按顺序循环。</summary>
    public List<string> NpcUserAgents { get; set; } = new()
    {
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Mobile Safari/537.36 NpcOne/1.0",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Safari/537.36 Edg/125.0.0.0 NpcTwo/1.0",
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15 NpcThree/1.0",
        "Mozilla/5.0 (Linux; Android 13; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Mobile Safari/537.36 NpcFour/1.0",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:127.0) Gecko/20100101 Firefox/127.0 NpcFive/1.0"
    };

    /// <summary>玩家昵称。留空则自动分配（AI / ai / A1…）。</summary>
    public string Nickname { get; set; } = string.Empty;

    public bool AutoSit { get; set; } = true;

    public bool AutoPlay { get; set; } = true;

    public int ActionDelayMs { get; set; } = 900;

    public int PollIntervalMs { get; set; } = 1200;

    public bool CaptureSnapshots { get; set; } = true;

    public int ReplayStepMs { get; set; } = 1000;

    /// <summary>
    /// 录屏抓帧间隔（毫秒）。1000 = 每秒一帧。
    /// 连续录屏比「每步一张」真实得多：能看到出牌动画和别人怎么动。
    /// </summary>
    public int RecordIntervalMs { get; set; } = 1000;

    public int ReplayWidth { get; set; } = 1376;

    public int ReplayHeight { get; set; } = 860;

    /// <summary>模型池。</summary>
    public List<ApiEndpoint> ModelPool { get; set; } = DefaultPool();

    /// <summary>主玩家使用的模型 id。</summary>
    public string PlayerModelId { get; set; } = string.Empty;

    /// <summary>NPC 使用的模型 id 列表（按顺序分配给第 1、2、3 个 NPC）。</summary>
    public List<string> NpcModelIds { get; set; } = new();

    /// <summary>回放文本的翻译模型 id（留空则用主模型）。</summary>
    public string TranslatorModelId { get; set; } = string.Empty;

    /// <summary>是否把思考文本翻译成中文。</summary>
    public bool TranslateTranscript { get; set; } = true;

    public static List<ApiEndpoint> DefaultPool() => new()
    {
        // 本地算法永远可用：不联网、不花钱、不需要 Key
        Ai.LocalBrain.CreateEndpoint(),
        new ApiEndpoint
        {
            Name = "DeepSeek-chat", Provider = "DeepSeek",
            BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat",
            Thinking = ThinkingLevel.None
        },
        new ApiEndpoint
        {
            Name = "DeepSeek-reasoner", Provider = "DeepSeek",
            BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-reasoner",
            Thinking = ThinkingLevel.High, UseJsonMode = false
        },
        new ApiEndpoint
        {
            Name = "OpenAI-gpt-4o-mini", Provider = "OpenAI",
            BaseUrl = "https://api.openai.com/v1", Model = "gpt-4o-mini",
            Thinking = ThinkingLevel.None
        },
        new ApiEndpoint
        {
            Name = "Ollama-本地", Provider = "Ollama",
            BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen2.5:14b",
            Thinking = ThinkingLevel.None, UseJsonMode = false
        }
    };

    public ApiEndpoint? FindModel(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return ModelPool.FirstOrDefault(x => x.Id == id)
               ?? ModelPool.FirstOrDefault(x => string.Equals(x.Name, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>主玩家模型；未指定则用池里第一个。</summary>
    public ApiEndpoint PlayerModel =>
        FindModel(PlayerModelId) ?? ModelPool.FirstOrDefault() ?? new ApiEndpoint();

    public ApiEndpoint TranslatorModel =>
        FindModel(TranslatorModelId) ?? PlayerModel;

    /// <summary>第 index 个 NPC（从 0 开始）的模型。</summary>
    public ApiEndpoint NpcModel(int index)
    {
        if (NpcModelIds.Count > 0)
        {
            var id = NpcModelIds[index % NpcModelIds.Count];
            var found = FindModel(id);
            if (found != null) return found;
        }
        return PlayerModel;
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    /// <summary>从外部 JSON 导入模型（支持数组，或 {models:[...]}）。返回导入条数。</summary>
    public int ImportModels(string json)
    {
        var imported = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            JsonElement arr;
            if (root.ValueKind == JsonValueKind.Array) arr = root;
            else if (root.ValueKind == JsonValueKind.Object &&
                     root.TryGetProperty("models", out var m) && m.ValueKind == JsonValueKind.Array) arr = m;
            else return 0;

            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                var ep = new ApiEndpoint
                {
                    Name = Str(item, "name", "name") ?? "导入的模型",
                    Nickname = Str(item, "nickname", "nickname") ?? string.Empty,
                    Provider = Str(item, "provider", "provider") ?? "自定义",
                    BaseUrl = Str(item, "baseUrl", "base_url") ?? string.Empty,
                    Model = Str(item, "model", "model") ?? string.Empty,
                    UseJsonMode = item.TryGetProperty("useJsonMode", out var jm) && jm.ValueKind == JsonValueKind.True
                };

                if (item.TryGetProperty("temperature", out var t) && t.TryGetDouble(out var tv))
                    ep.Temperature = tv;
                if (item.TryGetProperty("maxTokens", out var mt) && mt.TryGetInt32(out var mtv))
                    ep.MaxTokens = mtv;

                // 单价
                if (item.TryGetProperty("priceInputPerMillion", out var pi) && pi.TryGetDecimal(out var piv))
                    ep.PriceInputPerMillion = piv;
                if (item.TryGetProperty("priceOutputPerMillion", out var po) && po.TryGetDecimal(out var pov))
                    ep.PriceOutputPerMillion = pov;
                ep.PriceCurrency = Str(item, "priceCurrency", "price_currency") ?? "cny";

                // Key：明文导入后立刻封存
                var key = Str(item, "apiKey", "api_key", "key");
                if (!string.IsNullOrWhiteSpace(key)) ep.SetApiKey(key);

                ModelPool.Add(ep);
                imported++;
            }
        }
        catch (JsonException)
        {
            return 0;
        }

        return imported;
    }

    /// <summary>读字符串字段，支持多个候选键名（兼容 camelCase / snake_case）。</summary>
    private static string? Str(JsonElement obj, params string[] names)
    {
        foreach (var n in names)
        {
            if (!obj.TryGetProperty(n, out var v)) continue;
            if (v.ValueKind != JsonValueKind.String) continue;
            var s = v.GetString();
            if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
        }
        return null;
    }

    /// <summary>导出的模板（给用户照格式填）。</summary>
    public static string ImportTemplate => """
    {
      "models": [
        {
          "name": "DeepSeek-chat",
          "nickname": "DS",
          "provider": "DeepSeek",
          "baseUrl": "https://api.deepseek.com/v1",
          "apiKey": "sk-你的key",
          "model": "deepseek-chat",
          "temperature": 0.7,
          "maxTokens": 900,
          "useJsonMode": true,
          "priceInputPerMillion": 2,
          "priceOutputPerMillion": 8,
          "priceCurrency": "cny"
        }
      ]
    }
    """;

    public string ToJson()
    {
        // 落盘前把明文 Key 封成密文，绝不把明文写进文件
        foreach (var m in ModelPool) m.SealSecret();
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static AppSettings FromJson(string json)
    {
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (s == null) return new AppSettings();
            if (s.ModelPool.Count == 0) s.ModelPool = DefaultPool();

            // 读出密文后立刻解密到内存，后续直接用明文
            foreach (var m in s.ModelPool)
            {
                if (string.IsNullOrWhiteSpace(m.ApiKey) && !string.IsNullOrWhiteSpace(m.ApiKeyEncrypted))
                    m.ApiKey = SecretStore.Decrypt(m.ApiKeyEncrypted);
            }
            return s;
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }
}
