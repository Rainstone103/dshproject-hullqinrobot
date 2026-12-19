using System.Text.Json.Serialization;

namespace RailwayTour.Core.Models;

/// <summary>
/// 截码战（Decrypto）的数据模型。
///
/// 玩法要点（决定 AI 要做什么）：
///   · 每队有 4 个固定的秘密关键词（全场不变）
///   · 每轮加密员抽一张三位密码（每位 1~4，对应该队的关键词编号）
///   · 加密员为每一位给一条线索，让队友能解、对手解不出
///   · 队友（答题代表）提交本队密码；对手也能听到线索并尝试拦截
///   · 截码成功 2 次获胜；误传 2 次落败
///
/// 所以 AI 在「写线索」阶段要做的核心判断是：
///   这条线索能不能让队友联想到我的关键词，同时不让对手联想到？
/// 在「解码」阶段要做的判断是：
///   结合历史线索记录，推断对手/队友每条线索指向哪个关键词。
/// </summary>
public sealed class JmzSnapshot
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;

    /// <summary>Home / Waiting / WriteClues / Decode / Settle / Finished / Unknown</summary>
    public string Phase { get; set; } = "Unknown";

    /// <summary>步骤条上的当前步骤文字（写线索 / 解码 / 结算）。</summary>
    public string Step { get; set; } = string.Empty;

    public int Round { get; set; }
    public int MaxRound { get; set; }

    /// <summary>"red" 或 "blue"。</summary>
    public string MyTeam { get; set; } = string.Empty;

    public int MySeat { get; set; }

    /// <summary>"encryptor" 或 "decoder"。</summary>
    public string MyRole { get; set; } = string.Empty;

    public bool IsEncryptor => MyRole == "encryptor";
    public bool IsDecoder => MyRole == "decoder";

    /// <summary>我是不是房主（决定能不能开始游戏）。</summary>
    public bool IsOwner { get; set; }

    public List<JmzSeat> Seats { get; set; } = new();

    /// <summary>我方 4 个关键词（1..4）。</summary>
    public List<JmzKeyword> Keywords { get; set; } = new();

    /// <summary>
    /// 我的密码（三位，每位 1..4）。只有加密员能看到，其他时候为空。
    /// </summary>
    public List<int> Code { get; set; } = new();

    /// <summary>写线索阶段的三个输入框状态。</summary>
    public List<JmzClueInput> ClueInputs { get; set; } = new();

    /// <summary>本轮双方已公开的线索（各 3 条，按位置顺序）。</summary>
    public JmzClues Clues { get; set; } = new();

    /// <summary>比分。</summary>
    public JmzScore Score { get; set; } = new();

    public List<string> AvailableActions { get; set; } = new();

    public List<string> Buttons { get; set; } = new();

    public string StatusText { get; set; } = string.Empty;

    /// <summary>取第 n 位（1..4）对应的关键词。</summary>
    public string WordOf(int index) =>
        Keywords.FirstOrDefault(k => k.Index == index)?.Word ?? string.Empty;

    /// <summary>我方的三条线索（按队伍）。</summary>
    public List<string> MyClues =>
        MyTeam == "red" ? Clues.Red : Clues.Blue;

    /// <summary>对手的三条线索。</summary>
    public List<string> OpponentClues =>
        MyTeam == "red" ? Clues.Blue : Clues.Red;

    public override string ToString() =>
        $"第{Round}轮 {Phase} {MyTeam}#{MySeat} {MyRole}";
}

public sealed class JmzSeat
{
    public int Seat { get; set; }
    public bool Occupied { get; set; }
    public bool IsMe { get; set; }
    public bool IsOwner { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>"red"（奇数座位）或 "blue"（偶数座位）。</summary>
    public string Team { get; set; } = string.Empty;
}

public sealed class JmzKeyword
{
    /// <summary>1..4。</summary>
    public int Index { get; set; }
    public string Word { get; set; } = string.Empty;
}

public sealed class JmzClueInput
{
    public int Index { get; set; }
    public string Value { get; set; } = string.Empty;
    public string Placeholder { get; set; } = string.Empty;
    /// <summary>这个位置要暗示的关键词（从 placeholder 里解析出来的）。</summary>
    public string TargetWord { get; set; } = string.Empty;
}

public sealed class JmzClues
{
    public List<string> Red { get; set; } = new();
    public List<string> Blue { get; set; } = new();
}

public sealed class JmzScore
{
    public JmzTeamScore Red { get; set; } = new();
    public JmzTeamScore Blue { get; set; } = new();
}

public sealed class JmzTeamScore
{
    /// <summary>已成功拦截对手几次（满 2 获胜）。</summary>
    public int Intercepts { get; set; }
    /// <summary>已误传几次（满 2 落败）。</summary>
    public int Mistakes { get; set; }
}

/// <summary>
/// 截码战的一个动作。
/// </summary>
public sealed class JmzAction
{
    /// <summary>SubmitClues / SubmitCode / Join / StartGame / Wait</summary>
    public string Op { get; set; } = "Wait";

    /// <summary>三条线索（SubmitClues 时有效）。</summary>
    public List<string> Clues { get; set; } = new();

    /// <summary>三位密码（SubmitCode 时有效）。</summary>
    public List<int> Code { get; set; } = new();

    public string Reasoning { get; set; } = string.Empty;

    public override string ToString() => Op switch
    {
        "SubmitClues" => $"提交线索 [{string.Join(" / ", Clues)}]（{Reasoning}）",
        "SubmitCode" => $"提交密码 {string.Join("-", Code)}（{Reasoning}）",
        "Join" => $"坐下（{Reasoning}）",
        "StartGame" => $"开始游戏（{Reasoning}）",
        _ => $"等待（{Reasoning}）"
    };
}
