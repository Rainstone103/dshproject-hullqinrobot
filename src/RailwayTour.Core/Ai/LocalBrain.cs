using RailwayTour.Core.Models;
using RailwayTour.Core.Settings;

namespace RailwayTour.Core.Ai;

/// <summary>
/// 本地算法 AI：不联网、不花钱、不需要 Key。
///
/// 用途：
///   1. 没配 API 也能开局（纯本地 AI 斗蛐蛐）；
///   2. 作为兜底 —— 外部模型超时/报错时接管，不让对局卡死。
///
/// 策略是启发式的，不追求最优，但保证**每一步都合法**。
/// </summary>
public static class LocalBrain
{
    /// <summary>本地算法的显示名（设置页里作为内置模型出现）。</summary>
    public const string DisplayName = "本地算法";

    /// <summary>本地算法在模型池里的固定 Id。</summary>
    public const string FixedId = "local-algo";

    /// <summary>判断某个模型是不是内置的本地算法。</summary>
    public static bool IsLocal(ApiEndpoint? model) =>
        model != null &&
        (string.Equals(model.Id, FixedId, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(model.Provider, "本地", StringComparison.OrdinalIgnoreCase) ||
         string.IsNullOrWhiteSpace(model.BaseUrl));

    /// <summary>造一个「本地算法」模型，用于塞进模型池。</summary>
    public static ApiEndpoint CreateEndpoint() => new()
    {
        Id = FixedId,
        Name = DisplayName,
        Nickname = "本地",
        Provider = "本地",
        BaseUrl = string.Empty,      // 空地址 = 不联网
        Model = "heuristic",
        ApiKey = string.Empty,
        Thinking = ThinkingLevel.None,
        UseJsonMode = false,
        PriceInputPerMillion = 0,
        PriceOutputPerMillion = 0
    };

    /// <summary>
    /// 决定下一步。返回 null 表示没有合法动作。
    /// </summary>
    /// <param name="recentFailures">
    /// 最近失败的路线 id（可选）。修路失败通常意味着车卡不够或那条路已被占，
    /// 继续选它只会死循环，所以这里会跳过它们。
    /// </param>
    public static GameAction? Decide(
        GameSnapshot snap,
        bool ticketPhase,
        IReadOnlyCollection<int>? recentFailures = null)
    {
        if (ticketPhase) return DecideTickets(snap);
        if (!snap.IsMyTurn) return null;

        var actions = snap.AvailableActions;

        // 1) 修路优先：挑性价比最高的
        if (actions.Contains("ClaimRoute"))
        {
            var claim = PickBestRoute(snap, recentFailures);
            if (claim != null) return claim;
        }

        var handTotal = snap.Hand.Sum(h => h.Count);

        // 2) 手牌偏少先补牌
        if (handTotal < 6)
        {
            if (actions.Contains("TakeFaceUp"))
            {
                var color = PickMostNeededColor(snap);
                if (color != null) return FaceUp(color.Value, $"手牌只有 {handTotal} 张，拿最缺的{color.Value.ToChinese()}色");
            }

            if (actions.Contains("TakeBlind"))
                return Blind($"手牌只有 {handTotal} 张，盲摸一张");
        }

        // 3) 没路可修就抽车票找目标
        if (actions.Contains("DrawTickets") && snap.MyTickets.Count < 6)
            return new GameAction
            {
                Kind = ActionKind.DrawTickets,
                Reasoning = "本地算法：手头车票不多，抽三张找长途目标"
            };

        // 4) 兜底补牌
        if (actions.Contains("TakeFaceUp"))
        {
            var color = PickMostNeededColor(snap) ?? snap.Market.FirstOrDefault();
            if (color != TrainColor.Unknown)
                return FaceUp(color, "没有可修路线，先补牌");
        }

        if (actions.Contains("TakeBlind"))
            return Blind("盲摸一张过渡");

        return null;
    }

    private static GameAction FaceUp(TrainColor color, string why) => new()
    {
        Kind = ActionKind.TakeFaceUp,
        Color = color,
        Reasoning = $"本地算法：{why}"
    };

    private static GameAction Blind(string why) => new()
    {
        Kind = ActionKind.TakeBlind,
        Reasoning = $"本地算法：{why}"
    };

    /// <summary>
    /// 选一条值得修的路：能付得起、分数高、节数长优先。
    /// 评分 = 得分 * 10 + 节数，避免为了 1 分短途浪费车卡。
    /// </summary>
    private static GameAction? PickBestRoute(GameSnapshot snap, IReadOnlyCollection<int>? skip = null)
    {
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var blocked = skip?.ToHashSet() ?? new HashSet<int>();

        var best = snap.Routes
            .Where(r => !occupied.Contains(r.Id))
            .Where(r => !blocked.Contains(r.Id))
            .Where(r => CanAfford(snap, r))
            .OrderByDescending(r => r.Points * 10 + r.Length)
            .FirstOrDefault();

        if (best == null) return null;

        var pay = PickPayColor(snap, best);
        return new GameAction
        {
            Kind = ActionKind.ClaimRoute,
            RouteId = best.Id,
            UseColor = pay,
            Reasoning = $"本地算法：修 {best}（{best.Points} 分）"
        };
    }

    /// <summary>手上是否有足够同色（含火车头万能）来修这条路。</summary>
    private static bool CanAfford(GameSnapshot snap, Route route)
    {
        if (route.Length <= 0) return false;

        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);
        var loco = hand.TryGetValue(TrainColor.Locomotive, out var l) ? l : 0;

        // 灰路：任意单色都行，只要某色 + 火车头够
        foreach (var kv in hand)
        {
            if (kv.Key == TrainColor.Locomotive) continue;
            if (kv.Value + loco >= route.Length) return true;
        }

        // 彩色路：必须对应颜色
        if (route.Color != TrainColor.Unknown && route.Color != TrainColor.Locomotive)
        {
            var own = hand.TryGetValue(route.Color, out var n) ? n : 0;
            return own + loco >= route.Length;
        }

        return loco >= route.Length;
    }

    /// <summary>挑一种支付颜色：优先用数量刚好够的颜色，把火车头省下来。</summary>
    private static TrainColor? PickPayColor(GameSnapshot snap, Route route)
    {
        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);

        if (route.Color != TrainColor.Unknown && route.Color != TrainColor.Locomotive)
            return route.Color;

        // 灰路：选「刚好够且不含火车头」的颜色，否则随便一种够的
        var candidates = hand
            .Where(kv => kv.Key != TrainColor.Locomotive && kv.Value >= route.Length)
            .OrderBy(kv => kv.Value)
            .Select(kv => (TrainColor?)kv.Key)
            .ToList();

        if (candidates.Count > 0) return candidates[0];

        var withLoco = hand
            .Where(kv => kv.Key != TrainColor.Locomotive)
            .OrderByDescending(kv => kv.Value)
            .Select(kv => (TrainColor?)kv.Key)
            .FirstOrDefault();

        return withLoco;
    }

    /// <summary>找手牌里最缺的颜色（明牌区有就优先拿）。</summary>
    private static TrainColor? PickMostNeededColor(GameSnapshot snap)
    {
        var available = snap.Market
            .Where(c => c != TrainColor.Unknown)
            .Distinct()
            .ToList();

        if (available.Count == 0) return null;

        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);

        // 火车头最值钱，明牌有就拿
        if (available.Contains(TrainColor.Locomotive)) return TrainColor.Locomotive;

        return available
            .OrderBy(c => hand.TryGetValue(c, out var n) ? n : 0)
            .ThenBy(_ => Random.Shared.Next())
            .First();
    }

    /// <summary>选票阶段：保留分数最高的两张。</summary>
    private static GameAction? DecideTickets(GameSnapshot snap)
    {
        var offered = snap.OfferedTickets;
        if (offered.Count < 2) return null;

        var keep = offered
            .OrderByDescending(t => t.Points)
            .Take(2)
            .Select(t => t.Id)
            .ToList();

        return new GameAction
        {
            Kind = ActionKind.KeepTickets,
            TicketIds = keep,
            Reasoning = $"本地算法：保留分数最高的 {keep.Count} 张车票"
        };
    }
}
