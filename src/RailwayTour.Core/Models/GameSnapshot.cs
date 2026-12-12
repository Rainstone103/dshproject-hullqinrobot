using System.Text.Json.Serialization;

namespace RailwayTour.Core.Models;

public enum GamePhase
{
    Unknown = 0,
    /// <summary>主页（输入房间号）。</summary>
    Home,
    /// <summary>等待室（可选座位、可配置、房主可开局）。</summary>
    Waiting,
    /// <summary>开局选车票阶段。</summary>
    TicketChoice,
    /// <summary>正常对局中。</summary>
    Playing,
    /// <summary>游戏结束。</summary>
    Finished
}

public sealed class PlayerSeat
{
    public int Seat { get; set; }
    public string Emoji { get; set; } = string.Empty;
    public bool IsMe { get; set; }
    public bool IsOwner { get; set; }
    public bool Occupied { get; set; }
    public int TrainCars { get; set; }
    public int HandCount { get; set; }
    public int TicketCount { get; set; }
    public int Score { get; set; }
    public bool Offline { get; set; }

    public override string ToString() =>
        $"#{Seat} {(IsMe ? "我" : Emoji)} {(Occupied ? "" : "空")} 车{TrainCars} 卡{HandCount} 票{TicketCount} {Score}分{(IsOwner ? " 房主" : "")}";
}

public sealed class HandCard
{
    public TrainColor Color { get; set; }
    public int Count { get; set; }

    public override string ToString() => $"{Color.ToChinese()}×{Count}";
}

/// <summary>某一时刻页面状态的快照：既喂给 AI，也用于回放。</summary>
public sealed class GameSnapshot
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public GamePhase Phase { get; set; } = GamePhase.Unknown;
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool IsMyTurn { get; set; }
    public string TurnText { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
    public int DeckCount { get; set; }
    public int DiscardCount { get; set; }
    public int TicketDeckCount { get; set; }

    public List<PlayerSeat> Seats { get; set; } = new();
    public List<HandCard> Hand { get; set; } = new();
    public List<TrainColor> Market { get; set; } = new();
    public List<Ticket> MyTickets { get; set; } = new();
    public List<Ticket> OfferedTickets { get; set; } = new();
    public List<Route> Routes { get; set; } = new();
    /// <summary>已占用的路线 id（含自己的与对手的，页面无法区分归属时只标记“已占”）。</summary>
    public List<int> OccupiedRouteIds { get; set; } = new();
    public List<string> AvailableActions { get; set; } = new();

    [JsonIgnore]
    public int MySeatNumber => Seats.FirstOrDefault(s => s.IsMe)?.Seat ?? 0;

    [JsonIgnore]
    public int MyScore => Seats.FirstOrDefault(s => s.IsMe)?.Score ?? 0;

    [JsonIgnore]
    public int MyTrainCars => Seats.FirstOrDefault(s => s.IsMe)?.TrainCars ?? 0;
}
