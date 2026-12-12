using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Automation;

/// <summary>牛头王探测脚本的返回结构。</summary>
public sealed class NimmtProbeResult
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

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
    [JsonPropertyName("nicknameInput")] public string NicknameInput { get; set; } = string.Empty;
    [JsonPropertyName("hand")] public List<int> Hand { get; set; } = new();
    [JsonPropertyName("rows")] public List<Models.NimmtRow> Rows { get; set; } = new();
    [JsonPropertyName("played")] public List<Models.NimmtPlayed> Played { get; set; } = new();
    [JsonPropertyName("chosenCount")] public int ChosenCount { get; set; }
    [JsonPropertyName("playerCount")] public int PlayerCount { get; set; }
    [JsonPropertyName("round")] public int Round { get; set; }
    [JsonPropertyName("canChoose")] public bool CanChoose { get; set; }
    [JsonPropertyName("mustTakeRow")] public bool MustTakeRow { get; set; }
    [JsonPropertyName("availableActions")] public List<string> AvailableActions { get; set; } = new();
    [JsonPropertyName("myBulls")] public int MyBulls { get; set; }
    /// <summary>已经选中的牌（0 = 没选）。</summary>
    [JsonPropertyName("selectedCard")] public int SelectedCard { get; set; }

    public static NimmtProbeResult? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var s = json.Trim();
        // 脚本可能被包在引号里返回
        if (s.Length > 1 && s[0] == '"' && s[^1] == '"')
        {
            try { s = JsonSerializer.Deserialize<string>(s) ?? s; }
            catch (JsonException) { /* 保持原样 */ }
        }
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
