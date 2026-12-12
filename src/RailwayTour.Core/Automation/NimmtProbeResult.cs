using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Automation;

/// <summary>牛头王探测脚本的返回结构。</summary>
public sealed class NimmtProbeResult
{
    private static readonly JsonSerializerOptions Options = ProbeJson.Options;

    [JsonPropertyName("game")] public string Game { get; set; } = "ntw";
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("roomId")] public string RoomId { get; set; } = string.Empty;
    [JsonPropertyName("phase")] public string Phase { get; set; } = "Unknown";
    [JsonPropertyName("isMyTurn")] public bool IsMyTurn { get; set; }
    [JsonPropertyName("mySeat")] public int MySeat { get; set; }
    [JsonPropertyName("isOwner")] public bool IsOwner { get; set; }
    [JsonPropertyName("statusText")] public string StatusText { get; set; } = string.Empty;
    [JsonPropertyName("seats")] public List<Models.NimmtSeat> Seats { get; set; } = new();
    [JsonPropertyName("joinableSeats")] public List<int> JoinableSeats { get; set; } = new();
    /// <summary>昵称输入框是否还在（布尔，不是选择器字符串）。</summary>
    [JsonPropertyName("nicknameInput")] public bool NicknameInput { get; set; }
    [JsonPropertyName("hand")] public List<int> Hand { get; set; } = new();
    [JsonPropertyName("rows")] public List<Models.NimmtRow> Rows { get; set; } = new();
    [JsonPropertyName("played")] public List<Models.NimmtPlayed> Played { get; set; } = new();
    [JsonPropertyName("chosenCount")] public int ChosenCount { get; set; }
    [JsonPropertyName("playerCount")] public int PlayerCount { get; set; }
    [JsonPropertyName("round")] public int Round { get; set; }
    [JsonPropertyName("canChoose")] public bool CanChoose { get; set; }
    [JsonPropertyName("mustTakeRow")] public bool MustTakeRow { get; set; }
    /// <summary>页面上可选的「收第N行（X🐮）」按钮文字。非空即表示正在等我收行。</summary>
    [JsonPropertyName("takeRowOptions")] public List<string> TakeRowOptions { get; set; } = new();
    [JsonPropertyName("availableActions")] public List<string> AvailableActions { get; set; } = new();
    [JsonPropertyName("myBulls")] public int MyBulls { get; set; }
    /// <summary>已经选中的牌（0 = 没选）。</summary>
    [JsonPropertyName("selectedCard")] public int SelectedCard { get; set; }

    public static NimmtProbeResult? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        // 探测脚本 return JSON.stringify(...)，拿回来是转义过的字符串，先解一层
        var s = ProbeJson.Unwrap(json);
        if (!s.StartsWith('{')) return null;

        try
        {
            return JsonSerializer.Deserialize<NimmtProbeResult>(s, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Models.NimmtSnapshot ToSnapshot() => new()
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
        Hand = Hand,
        Rows = Rows,
        Played = Played,
        ChosenCount = ChosenCount,
        PlayerCount = PlayerCount,
        Round = Round,
        CanChoose = CanChoose,
        MustTakeRow = MustTakeRow,
        AvailableActions = AvailableActions,
        MyBulls = MyBulls,
        SelectedCard = SelectedCard
    };
}
