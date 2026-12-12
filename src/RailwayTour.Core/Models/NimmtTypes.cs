using System.Text.Json.Serialization;

namespace RailwayTour.Core.Models;

/// <summary>
/// 牛头王（6 nimmt!）的牌。
///
/// 每张牌 1~104，牌面牛头数按官方规则由个位/十位决定：
///   · 55          → 7 个牛头（特殊）
///   · 个位是 5    → 2 个
///   · 个位是 0    → 3 个
///   · 十位与个位相同（11/22/…）→ 5 个
///   · 其余        → 1 个
/// </summary>
public static class NimmtCard
{
    public const int Min = 1;
    public const int Max = 104;

    /// <summary>是不是合法牌面（1..104）。</summary>
    public static bool IsValid(int card) => card >= Min && card <= Max;

    /// <summary>牌面牛头数。</summary>
    public static int Bulls(int card)
    {
        if (card < Min || card > Max) return 0;
        if (card == 55) return 7;
        if (card % 11 == 0) return 5;      // 11,22,33,44,66,77,88,99
        if (card % 10 == 0) return 3;      // 10,20,...,100
        if (card % 10 == 5) return 2;      // 5,15,...,105(不存在)
        return 1;
    }

    /// <summary>把牛头数画成 🐮 串。</summary>
    public static string BullsEmoji(int card) => string.Concat(Enumerable.Repeat("🐮", Math.Max(1, Bulls(card))));
}

/// <summary>牌堆上的一行：末尾的牌 + 整行的牛头总数。</summary>
public sealed class NimmtRow
{
    public int Index { get; set; }
    public List<int> Cards { get; set; } = new();

    // 下面三个是从 Cards 算出来的只读属性。
    // 必须标 [JsonIgnore]：探测脚本返回的 JSON 里也带了 last/bulls/room，
    // 而 System.Text.Json 遇到「只读属性 + 同名 JSON 字段」会抛异常，
    // 导致整份探测结果解析失败（表现为日志一直刷「探测返回无法解析」）。

    /// <summary>行尾那张（接龙只比较它）。</summary>
    [JsonIgnore]
    public int Last => Cards.Count > 0 ? Cards[^1] : 0;

    /// <summary>这一行现在有多少牛头。</summary>
    [JsonIgnore]
    public int Bulls => Cards.Sum(NimmtCard.Bulls);

    /// <summary>还能接几张（满 5 张时下一张就要吃）。</summary>
    [JsonIgnore]
    public int Room => Math.Max(0, 5 - Cards.Count);

    /// <summary>再放一张会不会吃下整行。</summary>
    public bool WouldTake(int card) => Cards.Count >= 5 || card < Last;
}

/// <summary>牛头王的完整快照。</summary>
public sealed class NimmtSnapshot
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;

    /// <summary>Home / Waiting / Playing / RoundEnd / Finished / Unknown</summary>
    public string Phase { get; set; } = "Unknown";

    public bool IsMyTurn { get; set; }
    public int MySeat { get; set; }
    public bool IsOwner { get; set; }
    public string StatusText { get; set; } = string.Empty;

    public List<NimmtSeat> Seats { get; set; } = new();
    public List<int> JoinableSeats { get; set; } = new();
    /// <summary>昵称输入框是否还在（布尔，不是选择器字符串）。</summary>
    public bool NicknameInput { get; set; }

    /// <summary>我的 10 张手牌（可能少于 10，随轮次减少）。</summary>
    public List<int> Hand { get; set; } = new();

    /// <summary>4 行牌堆。</summary>
    public List<NimmtRow> Rows { get; set; } = new();

    /// <summary>本轮已经打出的牌（按玩家）。</summary>
    public List<NimmtPlayed> Played { get; set; } = new();

    /// <summary>本轮已暗选人数 / 总人数。</summary>
    public int ChosenCount { get; set; }
    public int PlayerCount { get; set; }

    public int Round { get; set; }

    /// <summary>是否轮到我选牌。</summary>
    public bool CanChoose { get; set; }

    /// <summary>是否要选一行吃下（手上牌小于所有行尾时）。</summary>
    public bool MustTakeRow { get; set; }

    public List<string> AvailableActions { get; set; } = new();

    /// <summary>已经选中的牌（0 = 没选）。</summary>
    public int SelectedCard { get; set; }

    /// <summary>我当前的牛头数（分数，越少越好）。</summary>
    public int MyBulls { get; set; }

    public override string ToString() =>
        $"第{Round}轮 {Phase} 手牌{Hand.Count}张 牛头{MyBulls}";
}

public sealed class NimmtSeat
{
    public int Seat { get; set; }
    public bool Occupied { get; set; }
    public bool IsMe { get; set; }
    public bool IsOwner { get; set; }
    public string Text { get; set; } = string.Empty;
    public int Bulls { get; set; }
}

/// <summary>某个玩家本轮打出的牌。</summary>
public sealed class NimmtPlayed
{
    public int Seat { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? Card { get; set; }
    public bool Revealed { get; set; }
}

/// <summary>牛头王的一个动作。</summary>
public sealed class NimmtAction
{
    /// <summary>ChooseCard / TakeRow / StartGame / Wait</summary>
    public string Op { get; set; } = "Wait";

    /// <summary>打出的牌（ChooseCard 时有效）。</summary>
    public int Card { get; set; }

    /// <summary>要吃哪一行（TakeRow 时有效，0 起）。</summary>
    public int RowIndex { get; set; }

    public string Reasoning { get; set; } = string.Empty;

    public override string ToString() => Op switch
    {
        "ChooseCard" => $"出牌 {Card}（{Reasoning}）",
        "TakeRow" => $"吃下第 {RowIndex + 1} 行（{Reasoning}）",
        "StartGame" => $"开始游戏（{Reasoning}）",
        _ => $"等待（{Reasoning}）"
    };
}
