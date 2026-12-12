using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Models;

/// <summary>卡坦岛某一时刻的页面状态。</summary>
public sealed class CatanSnapshot
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;

    /// <summary>阶段：Home / Waiting / SetupHouse / SetupRoad / Playing / Finished。</summary>
    public string Phase { get; set; } = "Unknown";

    public bool IsMyTurn { get; set; }
    public int MySeat { get; set; }
    public bool IsOwner { get; set; }
    public string StatusText { get; set; } = string.Empty;

    public List<CatanSeat> Seats { get; set; } = new();
    public List<int> JoinableSeats { get; set; } = new();
    public bool NicknameInput { get; set; }
    public string Nickname { get; set; } = string.Empty;

    /// <summary>手牌资源。</summary>
    public CatanResources Resources { get; set; } = new();

    /// <summary>发展卡数量。</summary>
    public CatanDevCards DevCards { get; set; } = new();

    /// <summary>银行剩余。</summary>
    public CatanResources Bank { get; set; } = new();
    public int BankDev { get; set; }

    /// <summary>已建建筑。</summary>
    public List<CatanBuilding> Villages { get; set; } = new();
    public List<CatanBuilding> Cities { get; set; } = new();
    public List<CatanBuilding> Roads { get; set; } = new();

    /// <summary>当前可放置的地图目标（屏幕坐标）。</summary>
    public List<CatanTarget> PlaceTargets { get; set; } = new();

    /// <summary>可点的港口。</summary>
    public List<CatanTarget> Ports { get; set; } = new();

    public List<string> AvailableActions { get; set; } = new();

    public bool CanRoll { get; set; }
    public bool CanEnd { get; set; }
    public bool CanBuyDev { get; set; }
    public bool CanBuildRoad { get; set; }
    public bool CanBuildHouse { get; set; }
    public bool CanBuildCity { get; set; }
    public bool CanTrade { get; set; }

    /// <summary>银行交易比例（基础 4:1，有港口更低）。</summary>
    public int TradeRatio { get; set; } = 4;

    /// <summary>手里够比例、可以拿来换的资源（英文键名）。</summary>
    public List<string> TradableResources { get; set; } = new();

    /// <summary>现在能不能交易。手里不足 4 张同种时点交易毫无反应。</summary>
    public bool CanTradeNow { get; set; }

    public int LastDice { get; set; }
    public int Robber { get; set; } = -1;

    [JsonIgnore] public int ResourceTotal => Resources.Total;
    [JsonIgnore] public int DevTotal => DevCards.Total;
    [JsonIgnore] public int VictoryPoints => Villages.Count + Cities.Count * 2 + DevCards.Vp;
}

public sealed class CatanSeat
{
    public int Seat { get; set; }
    public bool Occupied { get; set; }
    public bool IsMe { get; set; }
    public bool IsOwner { get; set; }
    public string Emoji { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;

    public override string ToString() =>
        $"#{Seat} {(IsMe ? "我" : "对手")}{(IsOwner ? " 房主" : "")}{(Occupied ? "" : " 空")}";
}

public sealed class CatanBuilding
{
    public string Id { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }

    public override string ToString() => $"{Id}({X},{Y})";
}

public sealed class CatanTarget
{
    public string Kind { get; set; } = string.Empty;
    public double Cx { get; set; }
    public double Cy { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public string Href { get; set; } = string.Empty;

    /// <summary>是否在当前视口内（false 时点击会失败）。</summary>
    public bool InView { get; set; } = true;

    /// <summary>这个顶点周围有几种资源（1..5）。开局选点时越多越好。</summary>
    public int ResCount { get; set; }

    /// <summary>期望产出（点数越接近 6/8 越高）。</summary>
    public int Expected { get; set; }
}

/// <summary>5 种资源的数量。</summary>
public sealed class CatanResources
{
    public int Lumber { get; set; }
    public int Brick { get; set; }
    public int Wool { get; set; }
    public int Grain { get; set; }
    public int Ore { get; set; }

    [JsonIgnore] public int Total => Lumber + Brick + Wool + Grain + Ore;

    public int Get(CatanResource r) => r switch
    {
        CatanResource.Lumber => Lumber,
        CatanResource.Brick => Brick,
        CatanResource.Wool => Wool,
        CatanResource.Grain => Grain,
        CatanResource.Ore => Ore,
        _ => 0
    };

    /// <summary>是否付得起这份消耗。</summary>
    public bool CanAfford(IReadOnlyDictionary<CatanResource, int>? cost)
    {
        if (cost == null) return true;
        foreach (var kv in cost)
            if (Get(kv.Key) < kv.Value) return false;
        return true;
    }

    /// <summary>差多少（给 AI 提示用）。</summary>
    public string MissingText(IReadOnlyDictionary<CatanResource, int>? cost)
    {
        if (cost == null) return string.Empty;
        var missing = new List<string>();
        foreach (var kv in cost)
        {
            var have = Get(kv.Key);
            if (have < kv.Value) missing.Add($"{kv.Key.ToChinese()}差{kv.Value - have}");
        }
        return string.Join("、", missing);
    }

    public override string ToString() =>
        $"🌲{Lumber} 🧱{Brick} 🐑{Wool} 🌾{Grain} 🪨{Ore}";
}

/// <summary>发展卡数量。</summary>
public sealed class CatanDevCards
{
    public int Knight { get; set; }
    public int RoadBuilding { get; set; }
    public int YearOfPlenty { get; set; }
    public int Monopoly { get; set; }
    public int Vp { get; set; }

    [JsonIgnore] public int Total => Knight + RoadBuilding + YearOfPlenty + Monopoly + Vp;

    public override string ToString() =>
        $"骑士{Knight} 修路{RoadBuilding} 丰收{YearOfPlenty} 垄断{Monopoly} 分数{Vp}";
}

/// <summary>卡坦岛的动作。</summary>
public sealed class CatanAction
{
    public CatanOp Op { get; set; } = CatanOp.None;

    /// <summary>建造时选的目标索引（对应 PlaceTargets）。</summary>
    public int? TargetIndex { get; set; }

    /// <summary>建造时选的 SVG 坐标（可选，优先于索引）。</summary>
    public double? Cx { get; set; }
    public double? Cy { get; set; }

    /// <summary>AI 的思考文本（回放用）。</summary>
    public string? Reasoning { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public override string ToString() => Op switch
    {
        CatanOp.RollDice => "掷骰子",
        CatanOp.BuyHouse => $"修村庄 #{TargetIndex}",
        CatanOp.BuyCity => $"修城市 #{TargetIndex}",
        CatanOp.BuyRoad => $"修道路 #{TargetIndex}",
        CatanOp.BuyDevCard => "买发展卡",
        CatanOp.EndTurn => "结束回合",
        CatanOp.PutHouse => $"放村庄 #{TargetIndex}",
        CatanOp.PutRoad => $"放道路 #{TargetIndex}",
        CatanOp.Trade => "交易",
        _ => Op.ToChinese()
    };

    /// <summary>从 AI 返回的 JSON 解析，尽量宽容。</summary>
    public static CatanAction? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        // 抠出第一个 JSON 对象
        var start = json.IndexOf('{');
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        json = json[start..(end + 1)];

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var a = new CatanAction();

            if (TryGet(root, "op", out var opEl) || TryGet(root, "action", out opEl))
            {
                var s = opEl.ValueKind == JsonValueKind.String ? opEl.GetString() : opEl.ToString();
                a.Op = ParseOp(s);
            }

            if (TryGet(root, "targetIndex", out var ti) || TryGet(root, "target", out ti) || TryGet(root, "index", out ti))
            {
                if (ti.ValueKind == JsonValueKind.Number && ti.TryGetInt32(out var n)) a.TargetIndex = n;
            }

            if (TryGet(root, "cx", out var cx) && cx.ValueKind == JsonValueKind.Number && cx.TryGetDouble(out var cxv))
                a.Cx = cxv;
            if (TryGet(root, "cy", out var cy) && cy.ValueKind == JsonValueKind.Number && cy.TryGetDouble(out var cyv))
                a.Cy = cyv;

            if (TryGet(root, "reasoning", out var r) && r.ValueKind == JsonValueKind.String)
                a.Reasoning = r.GetString();

            return a.Op == CatanOp.None ? null : a;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CatanOp ParseOp(string? s)
    {
        var t = (s ?? string.Empty).Trim().ToLowerInvariant();
        return t switch
        {
            "rolldice" or "roll" or "掷骰子" => CatanOp.RollDice,
            "buyhouse" or "house" or "village" or "修村庄" => CatanOp.BuyHouse,
            "buycity" or "city" or "修城市" => CatanOp.BuyCity,
            "buyroad" or "road" or "修道路" => CatanOp.BuyRoad,
            "buydevcard" or "buydev" or "devcard" or "买发展卡" => CatanOp.BuyDevCard,
            "endturn" or "end" or "结束回合" => CatanOp.EndTurn,
            "puthouse" or "placehouse" or "放村庄" => CatanOp.PutHouse,
            "putroad" or "placeroad" or "放道路" => CatanOp.PutRoad,
            "trade" or "交易" => CatanOp.Trade,
            _ => CatanOp.None
        };
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
