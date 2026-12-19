namespace RailwayTour.Core.Games;

/// <summary>支持的游戏模式。</summary>
public enum GameKind
{
    /// <summary>卡坦岛。</summary>
    Catan = 0,
    /// <summary>铁路环游 · 经典（美国版）。</summary>
    RailwayUs,
    /// <summary>铁路环游 · 欧洲版。</summary>
    RailwayEu,
    /// <summary>牛头王（6 nimmt! / Take 5）。</summary>
    Nimmt,

    /// <summary>截码战（Decrypto）：两队对抗的语言类游戏。</summary>
    Jmz,

    /// <summary>拉密（Rummikub）：数字牌组牌游戏。</summary>
    Lm
}

/// <summary>一个游戏模式的元数据：地址、牌组选项、是否已实现。</summary>
public sealed class GameProfile
{
    public required GameKind Kind { get; init; }
    public required string DisplayName { get; init; }
    public required string BaseUrl { get; init; }

    /// <summary>房主开局时可选的牌组（空表示该游戏无此选项）。</summary>
    public IReadOnlyList<string> DeckOptions { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 可选地图尺寸（空表示该游戏无此选项）。
    ///
    /// 目前只有卡坦岛有：小地图（建议2-4人）/ 中地图（5-6人）/ 大地图（7-8人）。
    /// </summary>
    public IReadOnlyList<string> SizeOptions { get; init; } = Array.Empty<string>();

    /// <summary>可选人数。</summary>
    public IReadOnlyList<int> PlayerCounts { get; init; } = new[] { 2, 3, 4, 5 };

    /// <summary>是否已实现自动化。</summary>
    public bool Implemented { get; init; } = true;

    /// <summary>
    /// 是否必须用大模型（本地算法不可用）。
    ///
    /// 截码战是语言联想游戏：要给「队友能解、对手解不出」的线索，
    /// 本地算法只能给出「关键词前两个字」这种废线索，
    /// 结果是自己误传两次直接输。所以宁可拦住，也不给假 AI。
    /// </summary>
    public bool RequiresLlm { get; init; }

    /// <summary>未实现时的说明。</summary>
    public string? Note { get; init; }

    /// <summary>房间号最大长度。超过这个长度服务器会返回 404，所以入口处就要拦住。</summary>
    public const int MaxRoomIdLength = 8;

    /// <summary>
    /// 校验房间号。返回 null 表示合法，否则返回给用户看的原因。
    ///
    /// 站点自己生成的房间号是「几个小写字母 + 数字」（如 a7k3f9），
    /// 且前端只保留 [a-zA-Z0-9]，所以这里也只放行字母数字。
    /// </summary>
    public static string? ValidateRoomId(string? roomId)
    {
        var s = (roomId ?? string.Empty).Trim();
        if (s.Length == 0) return "请填写房间号";
        if (s.Length > MaxRoomIdLength) return $"房间号最多 {MaxRoomIdLength} 位，当前 {s.Length} 位";

        foreach (var c in s)
        {
            if (c > 127) return "房间号只能是字母或数字，不能包含中文或符号";
            if (!char.IsLetterOrDigit(c)) return "房间号只能是字母或数字";
        }

        return null;
    }

    /// <summary>把用户输入清理成合法房间号（去掉中文/符号，截到 8 位）。</summary>
    public static string SanitizeRoomId(string? roomId)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in (roomId ?? string.Empty).Trim())
        {
            if (c > 127 || !char.IsLetterOrDigit(c)) continue;
            sb.Append(c);
            if (sb.Length >= MaxRoomIdLength) break;
        }
        return sb.ToString();
    }

    public string RoomUrl(string roomId) => $"{BaseUrl.TrimEnd('/')}/{roomId}";

    public override string ToString() => DisplayName;

    public static readonly GameProfile Catan = new()
    {
        Kind = GameKind.Catan,
        DisplayName = "卡坦岛",
        BaseUrl = "https://game.hullqin.cn/ktd",
        Implemented = true,
        Note = "卡坦岛：修村庄/城市/道路要花资源，建造靠点地图。",
        PlayerCounts = new[] { 2, 3, 4, 5, 6, 7, 8 },
        // 地图尺寸：页面上是三选一，文字带人数建议。
        // 小地图建议 2-4 人，中地图 5-6 人，大地图 7-8 人。
        SizeOptions = new[]
        {
            "小地图（建议2-4人）",
            "中地图（建议5-6人）",
            "大地图（建议7-8人）"
        }
    };

    public static readonly GameProfile RailwayUs = new()
    {
        Kind = GameKind.RailwayUs,
        DisplayName = "铁路环游 · 经典",
        BaseUrl = "https://game.hullqin.cn/tlhy",
        DeckOptions = new[] { "基础", "1910", "超级游戏", "大都市" }
    };

    public static readonly GameProfile RailwayEu = new()
    {
        Kind = GameKind.RailwayEu,
        DisplayName = "铁路环游 · 欧洲",
        BaseUrl = "https://game.hullqin.cn/tlhyoz",
        DeckOptions = new[] { "欧洲基础版", "欧洲扩展", "大欧洲", "欧洲大都市" }
    };

    public static readonly GameProfile Nimmt = new()
    {
        Kind = GameKind.Nimmt,
        DisplayName = "牛头王",
        BaseUrl = "https://game.hullqin.cn/ntw",
        // 牌库模式与放牌模式，名字与页面上的选项文字一致
        DeckOptions = new[]
        {
            "用104张全牌【经典】",
            "用人数×10+4张牌",
            "用人数×10+4张牌且轮流选牌"
        },
        Implemented = true,
        Note = "牛头王：每人暗选一张牌同时翻开，按大小接龙，接到第 6 张要吃下整行。",
        // 牛头王最多支持 16 人
        PlayerCounts = new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 }
    };

    public static readonly GameProfile Jmz = new()
    {
        Kind = GameKind.Jmz,
        DisplayName = "截码战",
        BaseUrl = "https://game.hullqin.cn/jmz",
        // 截码战必须双队对抗：红队奇数座位、蓝队偶数座位。
        // 最少 4 人（2v2），最多 8 人（4v4）。
        PlayerCounts = new[] { 4, 5, 6, 7, 8 },
        Implemented = true,
        RequiresLlm = true,
        Note = "截码战：两队各 4 个秘密关键词，加密员给 3 条线索传密码，" +
               "队友解码、对手拦截。先截码 2 次获胜，误传 2 次落败。" +
               "（需要大模型：线索要拿捏「队友能懂、对手不能懂」，本地算法做不到）"
    };

    public static readonly GameProfile Lm = new()
    {
        Kind = GameKind.Lm,
        DisplayName = "拉密",
        BaseUrl = "https://game.hullqin.cn/lm",
        // 经典版 2 张百搭，豪华版 8 张百搭
        DeckOptions = new[] { "经典版（2 百搭）", "豪华版（8 百搭）" },
        PlayerCounts = new[] { 2, 3, 4 },
        Implemented = true,
        Note = "拉密：把手上牌凑成顺组（同色连号）或群组（同号异色），" +
               "首次出牌需破冰（合计 ≥30 分），先出完手牌者胜。"
    };

    public static IReadOnlyList<GameProfile> All { get; } =
        new[] { RailwayUs, RailwayEu, Catan, Nimmt, Jmz, Lm };

    public static GameProfile FromKind(GameKind kind) =>
        All.FirstOrDefault(p => p.Kind == kind) ?? RailwayUs;

    public static GameProfile FromVariant(string? variant) =>
        string.Equals(variant, "eu", StringComparison.OrdinalIgnoreCase) ? RailwayEu
        : string.Equals(variant, "ktd", StringComparison.OrdinalIgnoreCase) ? Catan
        : string.Equals(variant, "ntw", StringComparison.OrdinalIgnoreCase) ? Nimmt
        : string.Equals(variant, "jmz", StringComparison.OrdinalIgnoreCase) ? Jmz
        : string.Equals(variant, "lm", StringComparison.OrdinalIgnoreCase) ? Lm
        : RailwayUs;
}
