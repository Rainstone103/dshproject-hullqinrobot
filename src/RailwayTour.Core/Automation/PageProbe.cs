using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Automation;

/// <summary>探测脚本返回的原始页面状态（字段名与 ProbeScript.js 对齐）。</summary>
public sealed class PageProbe
{
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("phase")] public string Phase { get; set; } = "Unknown";
    [JsonPropertyName("roomId")] public string RoomId { get; set; } = string.Empty;
    [JsonPropertyName("isMyTurn")] public bool IsMyTurn { get; set; }
    [JsonPropertyName("turnText")] public string TurnText { get; set; } = string.Empty;
    [JsonPropertyName("statusText")] public string StatusText { get; set; } = string.Empty;
    [JsonPropertyName("deckCount")] public int DeckCount { get; set; }
    [JsonPropertyName("discardCount")] public int DiscardCount { get; set; }
    [JsonPropertyName("ticketDeckCount")] public int TicketDeckCount { get; set; }
    [JsonPropertyName("seats")] public List<PageSeat> Seats { get; set; } = new();
    [JsonPropertyName("joinableSeats")] public List<int> JoinableSeats { get; set; } = new();
    [JsonPropertyName("hand")] public List<PageCard> Hand { get; set; } = new();
    [JsonPropertyName("market")] public List<string> Market { get; set; } = new();
    [JsonPropertyName("myTickets")] public List<PageTicket> MyTickets { get; set; } = new();
    [JsonPropertyName("offeredTickets")] public List<PageTicket> OfferedTickets { get; set; } = new();
    [JsonPropertyName("routes")] public List<PageRoute> Routes { get; set; } = new();
    [JsonPropertyName("occupiedRouteIds")] public List<int> OccupiedRouteIds { get; set; } = new();
    [JsonPropertyName("availableActions")] public List<string> AvailableActions { get; set; } = new();
    [JsonPropertyName("selectedRouteId")] public int? SelectedRouteId { get; set; }
    [JsonPropertyName("selectedRouteLabel")] public string SelectedRouteLabel { get; set; } = string.Empty;
    [JsonPropertyName("claimOptions")] public List<PageClaimOption> ClaimOptions { get; set; } = new();
    [JsonPropertyName("hasStartButton")] public bool HasStartButton { get; set; }
    [JsonPropertyName("startEnabled")] public bool StartEnabled { get; set; }
    [JsonPropertyName("canConfirmTickets")] public bool CanConfirmTickets { get; set; }
    [JsonPropertyName("selectedTicketCount")] public int SelectedTicketCount { get; set; }
    [JsonPropertyName("isOwner")] public bool IsOwner { get; set; }
    [JsonPropertyName("mySeat")] public int MySeat { get; set; }
    [JsonPropertyName("ticketPickerOpen")] public bool TicketPickerOpen { get; set; }
    [JsonPropertyName("nicknameInput")] public bool NicknameInput { get; set; }
    [JsonPropertyName("nickname")] public string Nickname { get; set; } = string.Empty;
    [JsonPropertyName("canPrevClaim")] public bool CanPrevClaim { get; set; }
    [JsonPropertyName("canNextClaim")] public bool CanNextClaim { get; set; }

    /// <summary>
    /// 付款面板是否打开。
    ///
    /// 有些路线（英国版「任意同色」等）不走「XX N 修建」按钮，而是
    /// 选中路线 → 颜色格 + 「推荐支付」 + 「确认修建」。
    /// 旧逻辑只认前者，遇到这种界面就以为不能修路，AI 一直不打。
    /// </summary>
    [JsonPropertyName("hasPaymentPanel")] public bool HasPaymentPanel { get; set; }

    /// <summary>付款面板里「推荐支付」是否可点（游戏会自动填一套合法方案）。</summary>
    [JsonPropertyName("canRecommendPay")] public bool CanRecommendPay { get; set; }

    /// <summary>付款面板里「确认修建」是否可点。</summary>
    [JsonPropertyName("canConfirmPay")] public bool CanConfirmPay { get; set; }

    /// <summary>付款面板提示文本。</summary>
    [JsonPropertyName("paymentHint")] public string PaymentHint { get; set; } = string.Empty;

    /// <summary>
    /// 付款面板里每种颜色当前填了几张。
    /// 用来判断「推荐方案有没有吃掉我留着修长路的颜色」。
    /// </summary>
    [JsonPropertyName("paymentSlots")] public List<PagePaymentSlot> PaymentSlots { get; set; } = new();
    [JsonPropertyName("startOptions")] public Dictionary<string, JsonElement> StartOptions { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public static PageProbe? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        // 先把 null 布尔值清成 false：页面脚本里 null/undefined 会变成 null，
        // 直接反序列化到 bool 会整个失败（曾导致整局卡死）。
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var node = JsonNode.Parse(json) as JsonObject;
            if (node == null) return null;
            NormalizeNullBools(node);

            return node.Deserialize<PageProbe>(Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>把 JSON 里值为 null 的布尔字段改成 false。</summary>
    private static void NormalizeNullBools(JsonObject obj)
    {
        foreach (var key in obj.Select(kv => kv.Key).ToList())
        {
            var value = obj[key];

            if (value is null)
            {
                // 只对已知布尔字段兜底，避免误改其他字段
                if (BoolFields.Contains(key)) obj[key] = false;
                continue;
            }

            if (value is JsonObject child) NormalizeNullBools(child);
            else if (value is JsonArray arr)
            {
                foreach (var item in arr)
                    if (item is JsonObject itemObj) NormalizeNullBools(itemObj);
            }
        }
    }

    private static readonly HashSet<string> BoolFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "isMyTurn", "hasStartButton", "startEnabled", "canConfirmTickets",
        "isOwner", "ticketPickerOpen", "nicknameInput", "canPrevClaim", "canNextClaim",
        "occupied", "isMe", "selected", "long", "tunnel", "ferry", "offline"
    };

    public GamePhase ToPhase() => Phase switch
    {
        "Home" => GamePhase.Home,
        "Waiting" => GamePhase.Waiting,
        "TicketChoice" => GamePhase.TicketChoice,
        "Playing" => GamePhase.Playing,
        "Finished" => GamePhase.Finished,
        _ => GamePhase.Unknown
    };

    public GameSnapshot ToSnapshot()
    {
        var snap = new GameSnapshot
        {
            Timestamp = DateTimeOffset.Now,
            Phase = ToPhase(),
            RoomId = RoomId,
            Url = Url,
            IsMyTurn = IsMyTurn,
            TurnText = TurnText,
            StatusText = StatusText,
            DeckCount = DeckCount,
            DiscardCount = DiscardCount,
            TicketDeckCount = TicketDeckCount,
            OccupiedRouteIds = OccupiedRouteIds.ToList(),
            AvailableActions = AvailableActions.ToList()
        };

        foreach (var s in Seats)
        {
            snap.Seats.Add(new PlayerSeat
            {
                Seat = s.Seat, Emoji = s.Emoji, IsMe = s.IsMe, IsOwner = s.IsOwner,
                Occupied = s.Occupied, TrainCars = s.TrainCars, HandCount = s.HandCount,
                TicketCount = s.TicketCount, Score = s.Score, Offline = s.Offline
            });
        }

        foreach (var h in Hand)
            snap.Hand.Add(new HandCard { Color = TrainColorExtensions.ParseColor(h.Color), Count = h.Count });

        foreach (var m in Market)
            snap.Market.Add(TrainColorExtensions.ParseColor(m));

        foreach (var t in MyTickets)
            snap.MyTickets.Add(new Ticket { Id = t.Id, CityA = t.CityA, CityB = t.CityB, Points = t.Points, RawText = $"{t.CityA}↔{t.CityB} {t.Points}分", Selected = t.Selected });

        foreach (var t in OfferedTickets)
            snap.OfferedTickets.Add(new Ticket { Id = t.Id, CityA = t.CityA, CityB = t.CityB, Points = t.Points, RawText = $"{t.CityA}↔{t.CityB} {t.Points}分", Selected = t.Selected });

        foreach (var r in Routes)
        {
            snap.Routes.Add(new Route
            {
                Id = r.Id, CityA = r.CityA, CityB = r.CityB, Length = r.Length,
                Color = string.IsNullOrEmpty(r.Color) ? TrainColor.Unknown : TrainColorExtensions.ParseColor(r.Color),
                RawLabel = r.RawLabel, ParallelIndex = r.ParallelIndex,
                ParallelCount = r.ParallelCount <= 0 ? 1 : r.ParallelCount,
                OwnerSeat = r.OwnerSeat
            });
        }

        return snap;
    }
}

public sealed class PageSeat
{
    [JsonPropertyName("seat")] public int Seat { get; set; }
    [JsonPropertyName("occupied")] public bool Occupied { get; set; }
    [JsonPropertyName("isMe")] public bool IsMe { get; set; }
    [JsonPropertyName("isOwner")] public bool IsOwner { get; set; }
    [JsonPropertyName("emoji")] public string Emoji { get; set; } = string.Empty;
    [JsonPropertyName("trainCars")] public int TrainCars { get; set; }
    [JsonPropertyName("handCount")] public int HandCount { get; set; }
    [JsonPropertyName("ticketCount")] public int TicketCount { get; set; }
    [JsonPropertyName("score")] public int Score { get; set; }
    [JsonPropertyName("offline")] public bool Offline { get; set; }
}

public sealed class PageCard
{
    [JsonPropertyName("color")] public string Color { get; set; } = string.Empty;
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class PageTicket
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("cityA")] public string CityA { get; set; } = string.Empty;
    [JsonPropertyName("cityB")] public string CityB { get; set; } = string.Empty;
    [JsonPropertyName("points")] public int Points { get; set; }
    [JsonPropertyName("selected")] public bool Selected { get; set; }
}

public sealed class PageRoute
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("cityA")] public string CityA { get; set; } = string.Empty;
    [JsonPropertyName("cityB")] public string CityB { get; set; } = string.Empty;
    [JsonPropertyName("length")] public int Length { get; set; }
    [JsonPropertyName("color")] public string Color { get; set; } = string.Empty;
    [JsonPropertyName("rawLabel")] public string RawLabel { get; set; } = string.Empty;
    [JsonPropertyName("parallelIndex")] public int ParallelIndex { get; set; }

    /// <summary>同一对城市之间共有几条平行路（1 或 2）。</summary>
    [JsonPropertyName("parallelCount")] public int ParallelCount { get; set; } = 1;

    /// <summary>谁修的：0 未修，1/2/... 是玩家编号。</summary>
    [JsonPropertyName("ownerSeat")] public int OwnerSeat { get; set; }

    [JsonPropertyName("occupied")] public bool Occupied { get; set; }
    [JsonPropertyName("selected")] public bool Selected { get; set; }
}

public sealed class PageClaimOption
{
    [JsonPropertyName("payColor")] public string PayColor { get; set; } = string.Empty;
    [JsonPropertyName("payCount")] public int PayCount { get; set; }
    [JsonPropertyName("disabled")] public bool Disabled { get; set; }
    [JsonPropertyName("text")] public string Text { get; set; } = string.Empty;
}

/// <summary>付款面板里的一种颜色：当前填了几张。</summary>
public sealed class PagePaymentSlot
{
    [JsonPropertyName("color")] public string Color { get; set; } = string.Empty;
    [JsonPropertyName("value")] public int Value { get; set; }
    [JsonPropertyName("disabled")] public bool Disabled { get; set; }
}
