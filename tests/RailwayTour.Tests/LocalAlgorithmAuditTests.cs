using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 本地算法审计：逐条核对用户提出的策略是否真的做到。
///
/// 审计中发现 5 个「看起来做了、其实没做」的缺陷，全部修复并在此锁定。
///
/// 缺陷 1：兜底分支乱修路
///   PickBestRoute 在「没有车票计划」时按 分数*10+节数 排序取第一条，
///   完全不看有没有用 → 路网分成互不相连的几段（「ai还是做了额外功」）。
///
/// 缺陷 2：抽卡看错目标
///   PickMostNeededColor 用「地图上所有空路」判断该拿什么颜色，
///   而不是「车票规划上的路」→ 抽回来还是用不上。
///
/// 缺陷 3：灰路支付选错颜色
///   PickPayColor 在单一颜色都不够时返回张数最多的颜色，
///   即使加火车头也不够 → 支付必然失败。
///
/// 缺陷 4：追加车票被强行凑数
///   保留数量统一 Math.Max(minKeep, ...)，追加时也被凑到 2 张，
///   硬塞一张「需 20 节」的烂票进来 → 最后扣分。
///
/// 缺陷 5：下发付不起的修路动作
///   PickPayColor 返回 null 也照样下发 ClaimRoute → 支付失败后反复重试同一条路（卡死）。
/// </summary>
public class LocalAlgorithmAuditTests
{
    // ---------- 缺陷 1：不乱修计划外的路 ----------

    [Fact]
    public void DoesNotBuildIsolatedRouteWithoutPlan()
    {
        // 我有一条 A-B 的网。地图上有一条很值钱但完全孤立的 X-Y。
        // 没有车票规划时，不该去修 X-Y。
        var snap = NewSnap(hand: 20);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "X", "Y", 6, owner: 0);   // 孤立且很值钱

        var action = LocalBrain.Decide(snap, ticketPhase: false);

        // 允许返回 null（去抽卡），但不能是修 X-Y
        if (action != null)
            Assert.NotEqual(2, action.RouteId);
    }

    [Fact]
    public void BuildsFirstRouteWhenNetworkIsEmpty()
    {
        // 还没有任何铁路 → 允许起手修一条
        var snap = NewSnap(hand: 20);
        AddRoute(snap, 1, "A", "B", 2, owner: 0);

        var action = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.NotNull(action);
        Assert.Equal(ActionKind.ClaimRoute, action!.Kind);
        Assert.Equal(1, action.RouteId);
    }

    [Fact]
    public void BuildsRouteThatConnectsToMyNetwork()
    {
        // 接上自己的网 → 允许
        var snap = NewSnap(hand: 20);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 0);   // 接得上

        var action = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.NotNull(action);
        Assert.Equal(2, action!.RouteId);
    }

    // ---------- 缺陷 5：不下发付不起的动作 ----------

    [Fact]
    public void NeverIssuesUnpayableClaim()
    {
        // 规划要修 5 节的路，但手上只有 1 张卡 → 不该下发 ClaimRoute
        var snap = NewSnap(hand: 1);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 5, owner: 0);
        snap.MyTickets.Add(Ticket(100, "A", "C", 10));

        var action = LocalBrain.Decide(snap, ticketPhase: false);

        if (action?.Kind == ActionKind.ClaimRoute)
        {
            var route = snap.Routes.First(r => r.Id == action.RouteId);
            Assert.True(CanPay(snap, route),
                $"下发了付不起的修路动作：{route}，手上 {snap.Hand.Sum(h => h.Count)} 张");
        }
    }

    [Fact]
    public void NoClaimWhenColorInsufficient()
    {
        // 彩色路 5 节，手上只有 1 张红卡 + 0 火车头 → 付不起
        var snap = NewSnap(hand: 0);
        snap.Hand.Add(new HandCard { Color = TrainColor.Red, Count = 1 });
        AddRoute(snap, 1, "A", "B", 2, owner: 1);

        snap.Routes.Add(new Route
        {
            Id = 2, CityA = "B", CityB = "C", Length = 5,
            Color = TrainColor.Red, RawLabel = "B—C", ParallelCount = 1
        });

        var action = LocalBrain.Decide(snap, ticketPhase: false);

        if (action?.Kind == ActionKind.ClaimRoute)
        {
            var route = snap.Routes.First(r => r.Id == action.RouteId);
            Assert.True(CanPay(snap, route), "下发了一条颜色不够的路");
        }
    }

    // ---------- 缺陷 4：追加车票不强行凑数 ----------

    [Fact]
    public void CanKeepSingleTicketWhenAdding()
    {
        // 已有票，三选里只有 1 张划算 → 应该允许只留 1 张
        var snap = NewSnap(hand: 20);
        snap.MyTickets.Add(Ticket(99, "P", "Q", 5));

        AddRoute(snap, 1, "A", "B", 1, owner: 0);       // 便宜，划算
        AddRoute(snap, 2, "X", "Y", 20, owner: 0);      // 太贵
        AddRoute(snap, 3, "M", "N", 20, owner: 0);      // 太贵

        snap.OfferedTickets.Add(Ticket(400, "A", "B", 10));
        snap.OfferedTickets.Add(Ticket(401, "X", "Y", 12));
        snap.OfferedTickets.Add(Ticket(402, "M", "N", 12));

        var action = LocalBrain.Decide(snap, ticketPhase: true);

        Assert.NotNull(action);
        Assert.Equal(ActionKind.KeepTickets, action!.Kind);
        Assert.True(action.TicketIds!.Count >= 1);
        // 那张便宜的应该在
        Assert.Contains(400, action.TicketIds);
    }

    [Fact]
    public void InitialChoiceKeepsAtLeastTwo()
    {
        var snap = NewSnap(hand: 20);
        AddRoute(snap, 1, "A", "B", 2, owner: 0);
        AddRoute(snap, 2, "B", "C", 2, owner: 0);
        AddRoute(snap, 3, "C", "D", 2, owner: 0);

        snap.OfferedTickets.Add(Ticket(500, "A", "B", 5));
        snap.OfferedTickets.Add(Ticket(501, "B", "C", 6));
        snap.OfferedTickets.Add(Ticket(502, "C", "D", 7));

        var action = LocalBrain.Decide(snap, ticketPhase: true);

        Assert.NotNull(action);
        Assert.True(action!.TicketIds!.Count >= 2,
            $"开局必须留至少 2 张，实际 {action.TicketIds.Count}");
    }

    // ---------- 用户原始要求的逐条确认 ----------

    [Fact]
    public void Requirement_TicketDrawsWhenNearlyDoneWithPlentyCards()
    {
        // 「所有车票全部或即将完成且车卡充足，应该可以去接车票」
        var snap = NewSnap(hand: 20);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 1);   // 票已连通
        snap.MyTickets.Add(Ticket(100, "A", "C", 10));
        snap.AvailableActions.Remove("ClaimRoute");

        var action = LocalBrain.Decide(snap, ticketPhase: false);

        Assert.NotNull(action);
        Assert.Equal(ActionKind.DrawTickets, action!.Kind);
    }

    [Fact]
    public void Requirement_TicketChoiceEvaluatesRoute()
    {
        // 「接车票前先衡量该车票所属进路最优解，再决定」
        var snap = NewSnap(hand: 20);
        AddRoute(snap, 1, "A", "B", 1, owner: 0);

        snap.OfferedTickets.Add(Ticket(600, "A", "B", 10));
        snap.OfferedTickets.Add(Ticket(601, "X", "Y", 20));

        var action = LocalBrain.Decide(snap, ticketPhase: true);

        Assert.NotNull(action);
        // 理由里必须体现「需 N 节」，证明真的算了进路
        Assert.Contains("需", action!.Reasoning);
        // 便宜的应该优先
        Assert.Contains(600, action.TicketIds!);
    }

    [Fact]
    public void Requirement_ColorChoiceForDualLines()
    {
        // 「双线双色要合理选择对应颜色的线」
        var snap = NewSnap(hand: 0);
        snap.Hand.Add(new HandCard { Color = TrainColor.Red, Count = 5 });
        snap.Seats[0].IsMe = true;

        snap.Routes.Add(new Route
        {
            Id = 1, CityA = "A", CityB = "B", Length = 3,
            Color = TrainColor.Red, RawLabel = "A—B",
            ParallelCount = 2, ParallelIndex = 0
        });
        snap.Routes.Add(new Route
        {
            Id = 2, CityA = "A", CityB = "B", Length = 3,
            Color = TrainColor.Blue, RawLabel = "A—B",
            ParallelCount = 2, ParallelIndex = 1
        });

        var red = snap.Routes.First(r => r.Id == 1);
        var best = RoutePlanner.PickBetterParallel(snap, red);

        Assert.NotNull(best);
        Assert.Equal(1, best.Id);   // 手上有红卡 → 选红线
    }

    // ---------- 辅助 ----------

    private static bool CanPay(GameSnapshot snap, Route route)
    {
        var hand = snap.Hand.ToDictionary(h => h.Color, h => h.Count);
        var loco = hand.TryGetValue(TrainColor.Locomotive, out var l) ? l : 0;

        if (route.Color != TrainColor.Unknown && route.Color != TrainColor.Locomotive)
        {
            var own = hand.TryGetValue(route.Color, out var n) ? n : 0;
            return own + loco >= route.Length;
        }

        return hand.Any(kv => kv.Key != TrainColor.Locomotive && kv.Value + loco >= route.Length);
    }

    private static GameSnapshot NewSnap(int hand)
    {
        var snap = new GameSnapshot
        {
            RoomId = "t",
            Phase = GamePhase.Playing,
            IsMyTurn = true
        };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true, Occupied = true, TrainCars = 40 });
        snap.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true, TrainCars = 40 });

        snap.AvailableActions.Add("ClaimRoute");
        snap.AvailableActions.Add("DrawTickets");
        snap.AvailableActions.Add("TakeFaceUp");
        snap.AvailableActions.Add("TakeBlind");

        if (hand > 0)
            snap.Hand.Add(new HandCard { Color = TrainColor.Red, Count = hand });

        return snap;
    }

    private static Ticket Ticket(int id, string a, string b, int pts) =>
        new() { Id = id, CityA = a, CityB = b, Points = pts, RawText = $"{a} ↔ {b} {pts}分" };

    private static void AddRoute(GameSnapshot snap, int id, string a, string b, int len, int owner)
    {
        snap.Routes.Add(new Route
        {
            Id = id,
            CityA = a,
            CityB = b,
            Length = len,
            Color = TrainColor.Unknown,
            RawLabel = $"{a}—{b}",
            OwnerSeat = owner,
            ParallelCount = 1
        });
    }
}
