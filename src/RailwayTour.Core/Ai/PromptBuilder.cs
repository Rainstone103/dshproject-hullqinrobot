using System.Text;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>把游戏快照 + 规则压成 prompt，并约束模型只输出 JSON。</summary>
public static class PromptBuilder
{
    public const string SystemPrompt = """
你是《铁路环游》(Ticket to Ride) 的顶尖玩家，正在通过网页自动化代替人类操作。

【规则要点】
- 每回合只能做一件事：拿车卡（拿 2 张）、修一条铁路、或抽车票。
- 拿车卡：第一张可拿明牌或暗抽；明牌是火车头时本回合只能拿这 1 张；第二张只能拿明牌中的普通色（不能再拿火车头）。
- 修铁路：支付等于节数的同色车卡，火车头可当任意色。灰路可用任意单一颜色。每回合只能修一条且必须一次修完。
- 车票：完成任务（把自己的两座城市用车轨连起来）得分，未完成扣分。
- 游戏在某位玩家车箱 ≤2 时进入最后一轮，之后每人再走一次结束。
- 最长连续路线额外 +10 分（并列都加）。

【路线规划技巧（高手必备，务必运用）】

· 自己修好的路免费通行
  你的铁路网是资产。寻路时走自己的路不花车卡，所以可以「借道」——
  但要权衡下一条。

· 最长铁路 +10 分，比省 1 站更值钱
  这是最容易被忽略的取舍：如果你已经有一条长链，
  新修的路**能接上去延长它**，远好过抄既有网络省一两张牌。
  反过来说：为了接进既有线而绕 1 站，是亏的——
  那 1 站既没省多少，也没让最长链变长。
  判断标准：这条路能让最长链变长吗？能就优先。

  **主动争取那 10 分**：实战数据表明，输掉一局常常就差这 10 分。
  车票都规划完之后，如果手里还有富余车卡，
  应该继续从自己主干线的**两端向外延伸**，去抢最长铁路奖励，
  而不是攒着车卡不动。对手的最长链比你长时更要去争。

· 可以绕路
  不必强行走直线。只要总车卡可接受，绕远但能把最长链串起来是划算的。

· 可以规划多条独立线路
  不同车票不必共用同一条主干。两张票各自走各自最省的线，
  总成本常常比硬凑一条「共用走廊」更低。

· 站点接入既有线
  如果某张票的端点离你的网络只有一小段，先修那一小段接进来，
  剩下全程免费——这是最省的打法。但注意上一条：
  只在「接进来确实省下 3 站以上」时才这么做。

· 先做容易的票
  手上有几张票时，先完成「分数/所需车卡」比值最高的那张。
  做完一张就锁定一份收益，剩下的再从容处理。

· 该接票的时候要接（别做完票还傻抽车卡）
  当手头的票**全部完成或即将完成**、而且**车卡充足**时，
  应该用「抽车票」这个行动去接新票继续赚分，而不是继续攒车卡。
  判断标准：剩下的活（还要修几节）≤ 手上车卡的一半，且手上还有富余。
  例外：车厢快用完（≤6 节）时别再接，做不完反而扣分。

· 接票之前先算进路（重要）
  抽票后会让你三选 1~3（开局是三选 2~3）。
  **不要只看分数**，要先用规划能力估每张票「还要新修几节」，
  再按 分数/(1+所需节数) 排序：
  - 已经连通的票（只需 0 节）→ 必拿，纯赚
  - 高分但要绕半个地图的票 → 慎拿，容易变成扣分
  - 终点已被对手完全封死、根本修不通的票 → 不要拿

【牌组模式（每次开局可能不同，务必按当前模式调整策略）】

· 基础（Base）
  30 张车票，最长路线奖励 +10 分。
  策略：稳扎稳打，优先连成一条主干线，顺带完成顺路的票。

· 1910
  只用 1910 新票（35 张，很多原本没票的城市如拉斯维加斯、华盛顿现在有票）。
  奖励卡换成 **Globetrotter：完成车票数量最多的人 +15 分**（不是最长路线）。
  策略：**重数量轻长度**——宁可多完成几张短票，也不要死磕一张超长票。
  因为奖励看的是「完成张数」，多拿票、多完成是正收益。

· 超级游戏（Mega Game）
  基础 + 1910 两套票合并（约 69 张），**开局发 5 张、至少留 3 张**；
  之后抽票**一次抽 4 张**（不是 3 张），仍只需留 1 张。
  同时有最长路线 +10 和 Globetrotter +15 两个奖励。
  策略：选择更多，容易凑出「一张票顺路带出另一张」的组合；
  开局留 3 张时优先挑能共用同一段主干线的票。

· 大都市（Big Cities）
  只用「大都市」票，每张票至少涉及一个大城市（芝加哥、纽约等）。
  **开局发 5 张、至少留 2 张**；之后抽票一次抽 4 张。
  策略：大城市是交通枢纽，抢占通往大城市的干线价值极高；
  因为所有人都在抢同一批枢纽，**早抢关键路段**比攒长路更重要。

· 传奇角色（若开启）
  开局公开逆序选角，每人一种特殊能力：
  - Arsène Lupin：每局一次，把要修的路当作灰路（可用任意单色）。
  - Captain Nemo：每局一次，一回合最多打出 7 张牌，连修一段连续路径。
  - Irene Adler：算分前可弃掉最多 2 张未完成的车票，不扣分。
  - Phileas Fogg：每局一次，抢走别人已修的一条路（仍需按正常规则付牌）。
  - Mina Harker：每回合修路时，可把一对同色牌当火车头用。
  策略：这些能力是「一次性大牌」，留到关键处用（抢枢纽、补最后一段、弃掉必亏的票）。

【输出要求】
只输出一个 JSON 对象，不要 Markdown、不要解释文字。字段：
{
  "action": "TakeFaceUp" | "TakeBlind" | "DrawTickets" | "ClaimRoute" | "KeepTickets" | "Wait",
  "routeId": 12,                                // 仅 ClaimRoute 时需要，必须是可用路线里的 id
  "useColor": "蓝",                             // 修灰路时必须指定支付颜色
  "payPlan": {"蓝": 2, "火车头": 1},             // 修路时自己决定花哪几张（见下）
  "payReason": "蓝有6张留4张，先花红橙",
  "ticketIds": [7, 12],                         // 仅 KeepTickets 时需要
  "reasoning": "一句话说明为什么这么走（中文，30 字以内）"
}

【付款组合 payPlan（重要）】
修路时你要自己决定用哪几张车卡，不要一律用页面的默认方案。
- 想清楚「哪些颜色要留着修长路」，优先花富余的颜色。
  例：你有 6 张蓝准备修一条 6 节长路，修 2 节短途时就该花红/橙，别动蓝。
- 火车头是万能牌，最珍贵，非必要不用。
- payPlan 的张数总和必须等于路线节数。
- 普通路线只能用该路线的颜色（+火车头）；灰路可用任意单一颜色。
- 不填 payPlan 时程序会按「优先花富余颜色」自动挑，但自己指定更贴合你的长路规划。

【硬性约束】
- 只能选择 availableActions 中列出的动作。
- ClaimRoute 的路线必须出现在 claimableRoutes 中。
- KeepTickets 的票必须来自 offeredTickets，且至少 2 张。
- 不确定时选择 Wait，绝不要编造 id。
""";

    public static string BuildUserPrompt(GameSnapshot snap, IReadOnlyList<ChatTurn>? history = null, string? notes = null, string? deckName = null, IReadOnlyDictionary<int, string>? myRoutes = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【当前局面】");
        if (!string.IsNullOrWhiteSpace(deckName))
            sb.AppendLine($"牌组模式: {deckName}（按该模式的策略打，见系统提示里的模式说明）");
        sb.AppendLine($"阶段: {DescribePhase(snap.Phase)}");
        sb.AppendLine($"房间: {snap.RoomId}  轮到我: {(snap.IsMyTurn ? "是" : "否")}");
        if (!string.IsNullOrWhiteSpace(snap.TurnText)) sb.AppendLine($"回合提示: {snap.TurnText}");
        if (!string.IsNullOrWhiteSpace(snap.StatusText)) sb.AppendLine($"状态: {snap.StatusText}");
        sb.AppendLine($"我的座位: {snap.MySeatNumber}  我的得分: {snap.MyScore}  剩余车箱: {snap.MyTrainCars}");
        sb.AppendLine();

        sb.AppendLine("【玩家】");
        foreach (var s in snap.Seats)
            sb.AppendLine($"- 座位{s.Seat}: {(s.IsMe ? "我" : string.IsNullOrEmpty(s.Emoji) ? "对手" : s.Emoji)} 车箱{s.TrainCars} 手牌{s.HandCount} 车票{s.TicketCount} 得分{s.Score}{(s.IsOwner ? " [房主]" : "")}{(s.Occupied ? "" : " [空座]")}");
        sb.AppendLine();

        sb.AppendLine("【我的手牌】");
        sb.AppendLine(snap.Hand.Count == 0 ? "(空)" : string.Join("  ", snap.Hand.Select(h => h.ToString())));
        sb.AppendLine();

        sb.AppendLine("【明牌区】");
        sb.AppendLine(snap.Market.Count == 0 ? "(无)" : string.Join("  ", snap.Market.Select(c => c.ToChinese())));
        sb.AppendLine($"牌堆 {snap.DeckCount} · 弃牌 {snap.DiscardCount} · 车票堆 {snap.TicketDeckCount}");
        sb.AppendLine();

        if (snap.MyTickets.Count > 0)
        {
            sb.AppendLine("【我的车票】");
            foreach (var t in snap.MyTickets) sb.AppendLine($"- id={t.Id} {t}");
            sb.AppendLine();
        }

        if (snap.Phase == GamePhase.TicketChoice && snap.OfferedTickets.Count > 0)
        {
            sb.AppendLine("【待选车票 offeredTickets】");
            foreach (var t in snap.OfferedTickets) sb.AppendLine($"- id={t.Id} {t} {(t.Selected ? "(已选)" : "")}");
            sb.AppendLine();
        }

        var claimable = ComputeClaimable(snap);

        // 现在付得起的路，按「是否在车票规划上」排序。
        //
        // 之前只按分数排，模型很容易挑到高分但和车票无关的路
        // （用户截图：车票是洛杉矶→纽约，AI 去修洛杉矶→拉斯维加斯）。
        // 现在规划内的排最前面并明确标记，模型优先看到它们。
        var plannedIds = RailwayTour.Core.Ai.RoutePlanner.BuildPlan(snap)
            .Select(p => p.Route.Id)
            .ToHashSet();

        claimable = claimable
            .OrderByDescending(o => plannedIds.Contains(o.Route.Id))
            .ThenByDescending(o => o.Route.Points)
            .ToList();

        sb.AppendLine("【claimableRoutes（现在能修的路线）】");
        if (claimable.Count == 0) sb.AppendLine("(无)");
        foreach (var r in claimable)
        {
            var mark = plannedIds.Contains(r.Route.Id) ? "⭐在车票规划上 " : string.Empty;
            sb.AppendLine($"- id={r.Route.Id} {mark}{r.Route} 需支付 {r.PayColor.ToChinese()}×{r.Need} 得分{r.Route.Points}");
        }
        sb.AppendLine();

        // ---------- 车票路径规划 ----------
        //
        // 这里以前是「地图上还空着的路线（节选）」——列 60 条随机路线，
        // 模型就从里面随便挑一条，于是出现「修洛杉矶→拉斯维加斯」
        // 这种和车票毫不相干的路（用户截图反馈）。
        //
        // 现在改成：程序先按车票做 Dijkstra 寻路，把**规划出的路径**摆给模型看，
        // 并明确告诉它「修路只能在这条路径上选」。模型负责判断时机和付款组合，
        // 但不再需要自己在地图上乱找。
        var plan = RailwayTour.Core.Ai.RoutePlanner.BuildPlan(snap);

        // 先报进度：哪些已经修好了。
        // 不告诉模型「你修过哪些路」，它不知道进度，会重复规划或以为没修。
        if (myRoutes is { Count: > 0 })
        {
            sb.AppendLine("【我已经修好的路】");
            foreach (var kv in myRoutes.OrderBy(k => k.Key))
                sb.AppendLine($"- id={kv.Key} {kv.Value} ✅ 已完成");
            sb.AppendLine("（这些不要再修，也别再为它们规划）");
            sb.AppendLine();

            // 最长铁路对比：让模型知道该不该去争那 10 分。
            // 只说「+10 分」模型不会主动去抢，必须给出「我 vs 对手」的具体差距。
            var myChain = RoutePlanner.LongestChain(snap);
            var oppBest = snap.Seats
                .Where(s => !s.IsMe)
                .Select(s => RoutePlanner.LongestChain(snap, RoutePlanner.RoutesOwnedBy(snap, s.Seat)))
                .DefaultIfEmpty(0)
                .Max();

            sb.AppendLine("【最长铁路】");
            sb.AppendLine($"- 我的最长连续铁路：{myChain} 节");
            sb.AppendLine($"- 对手最长：{oppBest} 节");
            if (myChain >= oppBest)
                sb.AppendLine($"- 目前我领先（+10 分是我的）。守住它：别让对手超过 {myChain} 节。");
            else
                sb.AppendLine($"- 我落后 {oppBest - myChain} 节，**那 10 分在对手手里**。" +
                              $"要继续向外延伸自己的主干线去抢，至少要超过 {oppBest} 节。");
            sb.AppendLine();
        }

        // 对手占了哪些路：这决定「原计划还走不走得通」。
        // 只报「被占但不是我修的」，避免和上面重复。
        var occupiedSet = snap.OccupiedRouteIds.ToHashSet();
        var opponentRoutes = snap.Routes
            .Where(r => occupiedSet.Contains(r.Id))
            .Where(r => myRoutes == null || !myRoutes.ContainsKey(r.Id))
            .ToList();

        if (opponentRoutes.Count > 0)
        {
            sb.AppendLine("【已被对手占用的路】");
            foreach (var r in opponentRoutes.Take(30))
            {
                var who = r.OwnerSeat > 0 ? $"玩家{r.OwnerSeat}" : "对手";
                sb.AppendLine($"- id={r.Id} {r} ❌ {who}已修建");
            }
            sb.AppendLine("（这些路你走不了；如果它们切断了你的车票路径，要考虑绕行或改目标）");
            sb.AppendLine();
        }

        // 双线：同一对城市有两条平行路。
        // 规则：2～3 人局只能占用其中 1 条；4～5 人局两条都能用。
        // 模型不知道这点，就会把「另一条平行线」当成可用备选。
        var doubles = snap.Routes
            .Where(r => r.ParallelCount > 1)
            .GroupBy(r => (A: r.CityA, B: r.CityB))
            .Select(g => g.OrderBy(x => x.Id).ToList())
            .ToList();

        if (doubles.Count > 0)
        {
            var players = Math.Max(2, snap.Seats.Count(s => s.Occupied));
            sb.AppendLine($"【双线路（当前 {players} 人局）】");
            foreach (var pair in doubles.Take(12))
            {
                var a = pair[0];
                var ids = string.Join(" / ", pair.Select(p => $"#{p.Id}"));
                var anyOccupied = pair.Any(p => occupiedSet.Contains(p.Id));
                var note = players >= 4
                    ? "两条都能修"
                    : anyOccupied ? "已被占 1 条，另一条也不能再修（少人局双线只能占 1 条）" : "两条里只能选一条修";
                sb.AppendLine($"- {a.CityA}—{a.CityB}：{ids}（{note}）");
            }
            sb.AppendLine();
        }

        if (plan.Count > 0)
        {
            sb.AppendLine("【你的车票路径规划（修路请只在这条路径上选）】");
            foreach (var step in plan)
            {
                var afford = RailwayTour.Core.Ai.RoutePlanner.CanAfford(snap, step.Route) ? "✅ 现在付得起" : "⏳ 车卡还不够";
                sb.AppendLine($"- id={step.Route.Id} {step.Route} 服务车票「{step.TicketText}」 {afford}");
            }
            sb.AppendLine();
            sb.AppendLine("说明：上面这些路段是把你的车票连起来的最省路径（多张票共用的路段只列一次）。");
            sb.AppendLine("修路时**优先从这些 id 里选**；只有它们都修不了（车卡不够/被对手占了）时，");
            sb.AppendLine("才考虑修别的路做过渡。不要在地图上随便挑一条不相干的路。");
            sb.AppendLine();
        }
        else if (snap.MyTickets.Count > 0)
        {
            sb.AppendLine("【车票路径规划】");
            sb.AppendLine("你的车票已经全部连通，或暂时无法规划。可以抽新票，或修路为下一张票做准备。");
            sb.AppendLine();
        }

        sb.AppendLine("【availableActions】");
        foreach (var a in snap.AvailableActions) sb.AppendLine($"- {a}");
        sb.AppendLine();

        if (history is { Count: > 0 })
        {
            sb.AppendLine("【最近几步】");
            foreach (var h in history.TakeLast(8))
                sb.AppendLine($"- {h.Speaker}: {h.Text}");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(notes))
        {
            sb.AppendLine("【我的笔记】（你之前记下的重点，跨回合有效）");
            sb.AppendLine(notes.TrimEnd());
            sb.AppendLine();
        }

        sb.AppendLine("现在输出一个 JSON 对象。");
        return sb.ToString();
    }

    public sealed record ClaimOption(Route Route, TrainColor PayColor, int Need, int Locomotives);

    /// <summary>根据手牌算出当前能修的路线（含灰路的颜色选择）。</summary>
    public static List<ClaimOption> ComputeClaimable(GameSnapshot snap)
    {
        var result = new List<ClaimOption>();
        var occupied = snap.OccupiedRouteIds.ToHashSet();
        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);
        hand.TryGetValue(TrainColor.Locomotive, out var locos);

        foreach (var route in snap.Routes)
        {
            if (occupied.Contains(route.Id)) continue;

            if (route.IsGray)
            {
                foreach (var color in new[]
                         {
                             TrainColor.Purple, TrainColor.White, TrainColor.Blue, TrainColor.Yellow,
                             TrainColor.Orange, TrainColor.Black, TrainColor.Red, TrainColor.Green
                         })
                {
                    hand.TryGetValue(color, out var have);
                    var need = Math.Max(0, route.Length - have);
                    if (need <= locos && locos >= need)
                    {
                        result.Add(new ClaimOption(route, color, route.Length, need));
                        break;
                    }
                }
            }
            else
            {
                hand.TryGetValue(route.Color, out var have);
                var need = Math.Max(0, route.Length - have);
                if (need <= locos && locos >= need)
                    result.Add(new ClaimOption(route, route.Color, route.Length, need));
            }
        }

        return result.OrderByDescending(o => o.Route.Points).ToList();
    }

    public static string DescribePhase(GamePhase phase) => phase switch
    {
        GamePhase.Home => "主页",
        GamePhase.Waiting => "等待室",
        GamePhase.TicketChoice => "选初始车票",
        GamePhase.Playing => "对局中",
        GamePhase.Finished => "已结束",
        _ => "未知"
    };
}

public sealed record ChatTurn(string Speaker, string Text);
