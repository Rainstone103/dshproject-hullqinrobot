namespace RailwayTour.Core.Models;

/// <summary>
/// 卡坦岛资源。顺序与页面枚举严格一致（Lumber=0 ... Ore=4），
/// 因为页面内部用 resources[0..4] 数组表示手牌。
/// </summary>
public enum CatanResource
{
    Lumber = 0,   // 🌲 木头
    Brick = 1,    // 🧱 砖
    Wool = 2,     // 🐑 羊毛
    Grain = 3,    // 🌾 麦
    Ore = 4,      // 🪨 矿
    None = 7      // 沙漠/海
}

/// <summary>发展卡类型（Knight=0 ... VP=4）。</summary>
public enum CatanDevCard
{
    Knight = 0,         // 骑士
    RoadBuilding = 1,   // 修路
    YearOfPlenty = 2,   // 丰收
    Monopoly = 3,       // 垄断
    Vp = 4              // 分数卡
}

/// <summary>
/// 卡坦岛操作类型。数值与页面 K8 枚举一致，日志/回放里直接可读。
/// </summary>
public enum CatanOp
{
    None = 0,
    PutHouse = 1,           // 开局免费放村庄
    PutRoad = 2,            // 开局免费放路
    RollDice = 3,           // 掷骰子
    UseCardKnight = 4,
    UseCardRoads = 5,
    UseCardResources = 6,   // 丰收
    UseCardMonopoly = 7,
    MoveRobber = 8,
    DiscardResource = 9,
    BuyHouse = 10,          // 修村庄（花资源）
    BuyRoad = 11,           // 修道路
    BuyDevCard = 12,        // 买发展卡
    BuyCity = 13,           // 修城市
    ExchangeWithBank = 14,
    ExchangeWithPlayer = 15,

    // 以下是应用层动作，页面没有对应数值（用 100+ 避免冲突）
    /// <summary>结束回合（页面是「⏩结束」按钮 + 确认框）。</summary>
    EndTurn = 100,
    /// <summary>交易（页面是「💰交易」按钮）。</summary>
    Trade = 101,
    /// <summary>开始游戏（房主）。</summary>
    StartGame = 102,
    /// <summary>等待。</summary>
    Wait = 103
}

public static class CatanResourceExtensions
{
    private static readonly Dictionary<CatanResource, string> ToCn = new()
    {
        [CatanResource.Lumber] = "木",
        [CatanResource.Brick] = "砖",
        [CatanResource.Wool] = "羊",
        [CatanResource.Grain] = "麦",
        [CatanResource.Ore] = "矿",
        [CatanResource.None] = "无"
    };

    private static readonly Dictionary<CatanResource, string> ToEmoji = new()
    {
        [CatanResource.Lumber] = "🌲",
        [CatanResource.Brick] = "🧱",
        [CatanResource.Wool] = "🐑",
        [CatanResource.Grain] = "🌾",
        [CatanResource.Ore] = "🪨"
    };

    public static string ToChinese(this CatanResource r) => ToCn.TryGetValue(r, out var s) ? s : "?";
    public static string ToEmojiText(this CatanResource r) => ToEmoji.TryGetValue(r, out var s) ? s : "";

    /// <summary>建造消耗表。null 表示不用资源（开局免费放置）。</summary>
    public static IReadOnlyDictionary<CatanResource, int>? CostOf(CatanOp op) => op switch
    {
        // 村庄：木 + 砖 + 羊 + 麦
        CatanOp.BuyHouse => new Dictionary<CatanResource, int>
        {
            [CatanResource.Lumber] = 1,
            [CatanResource.Brick] = 1,
            [CatanResource.Wool] = 1,
            [CatanResource.Grain] = 1
        },
        // 城市：麦×2 + 矿×3
        CatanOp.BuyCity => new Dictionary<CatanResource, int>
        {
            [CatanResource.Grain] = 2,
            [CatanResource.Ore] = 3
        },
        // 道路：木 + 砖
        CatanOp.BuyRoad => new Dictionary<CatanResource, int>
        {
            [CatanResource.Lumber] = 1,
            [CatanResource.Brick] = 1
        },
        // 发展卡：羊 + 麦 + 矿
        CatanOp.BuyDevCard => new Dictionary<CatanResource, int>
        {
            [CatanResource.Wool] = 1,
            [CatanResource.Grain] = 1,
            [CatanResource.Ore] = 1
        },
        _ => null
    };

    public static string ToChinese(this CatanDevCard c) => c switch
    {
        CatanDevCard.Knight => "骑士",
        CatanDevCard.RoadBuilding => "修路",
        CatanDevCard.YearOfPlenty => "丰收",
        CatanDevCard.Monopoly => "垄断",
        CatanDevCard.Vp => "分数",
        _ => "?"
    };

    public static string ToChinese(this CatanOp op) => op switch
    {
        CatanOp.PutHouse => "放村庄",
        CatanOp.PutRoad => "放道路",
        CatanOp.RollDice => "掷骰子",
        CatanOp.UseCardKnight => "用骑士",
        CatanOp.UseCardRoads => "用修路卡",
        CatanOp.UseCardResources => "用丰收卡",
        CatanOp.UseCardMonopoly => "用垄断卡",
        CatanOp.MoveRobber => "移动强盗",
        CatanOp.DiscardResource => "弃资源",
        CatanOp.BuyHouse => "修村庄",
        CatanOp.BuyRoad => "修道路",
        CatanOp.BuyDevCard => "买发展卡",
        CatanOp.BuyCity => "修城市",
        CatanOp.ExchangeWithBank => "银行交易",
        CatanOp.ExchangeWithPlayer => "玩家交易",
        CatanOp.EndTurn => "结束回合",
        CatanOp.Trade => "交易",
        CatanOp.StartGame => "开始游戏",
        CatanOp.Wait => "等待",
        _ => "无"
    };
}
