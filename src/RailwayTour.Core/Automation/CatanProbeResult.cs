using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Automation;

/// <summary>
/// 卡坦岛探测结果（字段与 CatanProbe.js 对齐）。
/// </summary>
public sealed class CatanProbeResult
{
    [JsonPropertyName("game")] public string Game { get; set; } = "ktd";
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("roomId")] public string RoomId { get; set; } = string.Empty;
    [JsonPropertyName("phase")] public string Phase { get; set; } = "Unknown";
    [JsonPropertyName("isMyTurn")] public bool IsMyTurn { get; set; }
    [JsonPropertyName("mySeat")] public int MySeat { get; set; }
    [JsonPropertyName("isOwner")] public bool IsOwner { get; set; }
    [JsonPropertyName("statusText")] public string StatusText { get; set; } = string.Empty;

    [JsonPropertyName("seats")] public List<CatanSeat> Seats { get; set; } = new();
    [JsonPropertyName("joinableSeats")] public List<int> JoinableSeats { get; set; } = new();
    [JsonPropertyName("nicknameInput")] public bool NicknameInput { get; set; }
    [JsonPropertyName("nickname")] public string Nickname { get; set; } = string.Empty;

    [JsonPropertyName("resources")] public CatanResources Resources { get; set; } = new();
    [JsonPropertyName("resourceTotal")] public int ResourceTotal { get; set; }
    [JsonPropertyName("devCards")] public CatanDevCards DevCards { get; set; } = new();
    [JsonPropertyName("devTotal")] public int DevTotal { get; set; }
    [JsonPropertyName("bank")] public CatanResources Bank { get; set; } = new();
    [JsonPropertyName("bankDev")] public int BankDev { get; set; }

    /// <summary>是否成功从 React 内部状态读到银行/手牌（比 DOM 文本可靠）。</summary>
    [JsonPropertyName("usedGameState")] public bool UsedGameState { get; set; }

    /// <summary>银行交易比例（基础 4:1，有港口更低）。</summary>
    [JsonPropertyName("tradeRatio")] public int TradeRatio { get; set; } = 4;

    /// <summary>现在手里够比例、可以拿来换的资源。</summary>
    [JsonPropertyName("tradableResources")] public List<string> TradableResources { get; set; } = new();

    /// <summary>现在能不能交易（手里有够比例的同种资源）。</summary>
    [JsonPropertyName("canTradeNow")] public bool CanTradeNow { get; set; }

    [JsonPropertyName("buildings")] public CatanBuildings Buildings { get; set; } = new();
    [JsonPropertyName("placeTargets")] public List<CatanTarget> PlaceTargets { get; set; } = new();
    [JsonPropertyName("ports")] public List<CatanTarget> Ports { get; set; } = new();

    [JsonPropertyName("availableActions")] public List<string> AvailableActions { get; set; } = new();
    [JsonPropertyName("buttons")] public Dictionary<string, bool> Buttons { get; set; } = new();

    [JsonPropertyName("canRoll")] public bool CanRoll { get; set; }
    [JsonPropertyName("canEnd")] public bool CanEnd { get; set; }
    [JsonPropertyName("canBuyDev")] public bool CanBuyDev { get; set; }
    [JsonPropertyName("canBuildRoad")] public bool CanBuildRoad { get; set; }
    [JsonPropertyName("canBuildHouse")] public bool CanBuildHouse { get; set; }
    [JsonPropertyName("canBuildCity")] public bool CanBuildCity { get; set; }
    [JsonPropertyName("canTrade")] public bool CanTrade { get; set; }

    [JsonPropertyName("lastDice")] public int LastDice { get; set; }
    [JsonPropertyName("robber")] public int Robber { get; set; } = -1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private static readonly HashSet<string> BoolFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "isMyTurn", "isOwner", "nicknameInput", "occupied", "isMe",
        "canRoll", "canEnd", "canBuyDev", "canBuildRoad", "canBuildHouse",
        "canBuildCity", "canTrade"
    };

    public static CatanProbeResult? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        // 探测脚本 return JSON.stringify(...)，拿回来是转义过的字符串，先解一层
        var s = ProbeJson.Unwrap(json);
        if (!s.StartsWith('{')) return null;

        try
        {
            using var doc = JsonDocument.Parse(s);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var node = JsonNode.Parse(s) as JsonObject;
            if (node == null) return null;
            NormalizeNullBools(node);

            return node.Deserialize<CatanProbeResult>(Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void NormalizeNullBools(JsonObject obj)
    {
        foreach (var key in obj.Select(kv => kv.Key).ToList())
        {
            var value = obj[key];
            if (value is null)
            {
                if (BoolFields.Contains(key)) obj[key] = false;
                continue;
            }
            if (value is JsonObject child) NormalizeNullBools(child);
            else if (value is JsonArray arr)
            {
                foreach (var item in arr)
                    if (item is JsonObject o) NormalizeNullBools(o);
            }
        }
    }

    public CatanSnapshot ToSnapshot()
    {
        var s = new CatanSnapshot
        {
            Timestamp = DateTimeOffset.Now,
            RoomId = RoomId,
            Url = Url,
            Phase = Phase,
            IsMyTurn = IsMyTurn,
            MySeat = MySeat,
            IsOwner = IsOwner,
            StatusText = StatusText,
            Seats = Seats,
            JoinableSeats = JoinableSeats,
            NicknameInput = NicknameInput,
            Nickname = Nickname,
            Resources = Resources,
            DevCards = DevCards,
            Bank = Bank,
            BankDev = BankDev,
            Villages = Buildings.Villages,
            Cities = Buildings.Cities,
            Roads = Buildings.Roads,
            PlaceTargets = PlaceTargets,
            Ports = Ports,
            AvailableActions = AvailableActions,
            CanRoll = CanRoll,
            CanEnd = CanEnd,
            CanBuyDev = CanBuyDev,
            CanBuildRoad = CanBuildRoad,
            CanBuildHouse = CanBuildHouse,
            CanBuildCity = CanBuildCity,
            CanTrade = CanTrade,
            TradeRatio = TradeRatio,
            TradableResources = TradableResources,
            CanTradeNow = CanTradeNow,
            LastDice = LastDice,
            Robber = Robber
        };
        return s;
    }
}

public sealed class CatanBuildings
{
    [JsonPropertyName("villages")] public List<CatanBuilding> Villages { get; set; } = new();
    [JsonPropertyName("cities")] public List<CatanBuilding> Cities { get; set; } = new();
    [JsonPropertyName("roads")] public List<CatanBuilding> Roads { get; set; } = new();
}
