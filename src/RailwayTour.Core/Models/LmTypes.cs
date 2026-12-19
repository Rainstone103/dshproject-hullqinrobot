using System.Text.Json.Serialization;

namespace RailwayTour.Core.Models;

/// <summary>拉密的牌色。</summary>
public enum LmColor
{
    Unknown = 0,
    Red,
    Black,
    Blue,
    Orange,
    /// <summary>百搭（万能牌）。</summary>
    Wild
}

/// <summary>
/// 百搭的种类。
///
/// 豪华版有 **四种** 百搭，规则完全不同，绝不能混为一谈：
///   传统 🌝  代替任意一张牌
///   双重 ⏩  顺组里代替**两张连续**数字；群组里代表两张同数字不同色
///   变色 🌓  只能用于顺组，代替一张牌，且**前后两张颜色必须不同**
///   镜像 🪞  置于中央，左右两侧必须**完全镜像对称**；数值记 0
///
/// 之前把所有非数字牌都当成「传统百搭」，结果算出
/// `5 6 7 8 10 11 🪞 🪞` 这种非法牌组 —— 镜像卡不能那样用。
/// </summary>
public enum LmWildKind
{
    None = 0,
    /// <summary>传统百搭 🌝：任意牌。</summary>
    Normal,
    /// <summary>双重百搭 ⏩：顶两张连续数字。</summary>
    Double,
    /// <summary>变色百搭 🌓：只用于顺组，且两侧颜色必须不同。</summary>
    ColorChange,
    /// <summary>镜像百搭 🪞：两侧必须镜像对称，数值 0。</summary>
    Mirror,
    /// <summary>认不出来的道具牌。</summary>
    Unknown
}

/// <summary>一张拉密牌。</summary>
public sealed class LmTile
{
    /// <summary>数字 1..13（百搭为 0）。</summary>
    public int Num { get; set; }

    /// <summary>页面上的原始文字（百搭可能是表情）。</summary>
    public string Label { get; set; } = string.Empty;

    public LmColor Color { get; set; }

    /// <summary>是否百搭。</summary>
    public bool Wild { get; set; }

    /// <summary>
    /// 百搭的种类（非百搭时是 <see cref="LmWildKind.None"/>）。
    ///
    /// 四种百搭规则完全不同，必须分开处理：
    /// 镜像卡两侧要对称、双重卡顶两张、变色卡两侧异色。
    /// </summary>
    public LmWildKind WildKind { get; set; }

    /// <summary>手牌里的横坐标（用于定位点击位置）。</summary>
    public double X { get; set; }

    /// <summary>
    /// 手牌里的纵坐标。
    ///
    /// 手牌**每行排 13 张**（x = 0,10,...,120），第 14 张起换到第二行
    /// （y=150）。所以 y=150 只是「第二行」，跟百搭/选中都没有关系 ——
    /// 实地截图核对过：14 张手牌时第 14 张（可能是任意牌）就在 y=150。
    ///
    /// ⚠ 别用它判断「有没有被选中」：选中状态在 SVG 上没有任何属性差异
    /// （class / fill / stroke 全都不变），只能靠「清空本回合操作」
    /// 按钮是否存在来间接判断。本类因此不提供 Selected。
    /// </summary>
    public double Y { get; set; }

    public override string ToString() => Wild ? "百搭" : $"{Num}{ColorText(Color)}";

    public static string ColorText(LmColor c) => c switch
    {
        LmColor.Red => "红",
        LmColor.Black => "黑",
        LmColor.Blue => "蓝",
        LmColor.Orange => "橙",
        LmColor.Wild => "百搭",
        _ => "?"
    };
}

/// <summary>桌面上的一组牌（顺组或群组）。</summary>
public sealed class LmBoardGroup
{
    public int Index { get; set; }
    public double Y { get; set; }
    public List<LmTile> Tiles { get; set; } = new();
}

/// <summary>拉密的完整快照。</summary>
public sealed class LmSnapshot
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string RoomId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;

    /// <summary>Home / Waiting / Playing / Solo / Finished / Unknown</summary>
    public string Phase { get; set; } = "Unknown";

    public bool Solo { get; set; }
    public int MySeat { get; set; }
    public bool IsOwner { get; set; }
    public bool MyTurn { get; set; }

    /// <summary>已经摸了几张牌（未破冰时显示）。</summary>
    public int Drawn { get; set; }

    /// <summary>
    /// 当前回合号（页面上的「第 N 回合」）。
    ///
    /// 这个字段是用来判断「本回合是否已经做过动作」的。
    /// 只用「手牌数 + 桌面组数」判断会出错：摸一张又出一张，
    /// 手牌数就回到原值，Bot 会误以为这回合已经做过，从此再也不动。
    /// </summary>
    public int Turn { get; set; }

    /// <summary>是否已破冰。</summary>
    public bool HasBrokenIce { get; set; }

    /// <summary>
    /// 牌堆是否已经空了。
    ///
    /// 牌堆空后「摸一张牌」按钮仍然可点，点了只弹提示、回合不推进。
    /// Bot 不知道就会一直点，满屏「已摸一张牌」但游戏原地不动。
    /// 这时候唯一能做的就是把手里的牌尽量出掉。
    /// </summary>
    public bool DeckEmpty { get; set; }

    /// <summary>
    /// 掉在棋盘区与手牌区之间空隙里的牌数（y 在 131~139）。
    ///
    /// 拖拽失败时牌会掉进这个空隙。这种牌不属于任何合法格子，
    /// 却会让整盘变成非法状态，「清空本回合操作」也清不掉，
    /// 于是之后每一手「确认摆放」都被拒。
    /// 检测到就必须想办法把牌拖回手牌。
    /// </summary>
    public int StrayCount { get; set; }

    /// <summary>
    /// 已经摆好牌、正等着点「确认摆放」。
    ///
    /// 这个状态必须单独判断：此时该直接确认，
    /// 而不是重新算一遍方案再摆一遍（那会把已经摆好的牌全清掉重来）。
    /// </summary>
    public bool NeedsConfirm { get; set; }

    /// <summary>版本（经典版 / 豪华版）。</summary>
    public string DeckMode { get; set; } = string.Empty;

    public List<LmTile> Hand { get; set; } = new();
    public List<LmBoardGroup> Board { get; set; } = new();
    public List<LmSeat> Seats { get; set; } = new();
    public List<string> AvailableActions { get; set; } = new();
    public List<string> Buttons { get; set; } = new();
    public string StatusText { get; set; } = string.Empty;

    public override string ToString() =>
        $"{Phase} 手牌{Hand.Count}张 桌面{Board.Count}组" +
        (HasBrokenIce ? " 已破冰" : " 未破冰");
}

public sealed class LmSeat
{
    public int Seat { get; set; }
    public bool Occupied { get; set; }
    public bool IsMe { get; set; }
    public bool IsOwner { get; set; }
    public string Text { get; set; } = string.Empty;
}

/// <summary>拉密的一个动作。</summary>
public sealed class LmAction
{
    /// <summary>PlaceTiles / DrawTile / Join / StartGame / Wait</summary>
    public string Op { get; set; } = "Wait";

    /// <summary>要打出的牌组（每组是若干张牌）。</summary>
    public List<List<LmTile>> Groups { get; set; } = new();

    public string Reasoning { get; set; } = string.Empty;

    public override string ToString() => Op switch
    {
        "PlaceTiles" => $"出 {Groups.Count} 组（{Reasoning}）",
        "DrawTile" => $"摸牌（{Reasoning}）",
        "Join" => $"坐下（{Reasoning}）",
        "StartGame" => $"开始游戏（{Reasoning}）",
        _ => $"等待（{Reasoning}）"
    };
}
