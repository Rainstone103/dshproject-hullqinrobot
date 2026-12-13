using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 接车票的时机 + 接票前先算进路。
///
/// 用户要求：
///   「ai 在所有车票全部或即将完成且车卡充足，应该可以去接车票。
///     接车票前先衡量该车票所属进路最优解，再决定
///     （增加车票时，三选 1~3；初始选择车票时，3 选 2~3）」
///
/// 修复前的两个问题：
///   1. 抽票条件是 MyTickets.Count &lt; 6，完全不看「手头票还剩多少活」。
///      票做完了还在抽车卡，白耗回合。
///   2. 选票只按 Points 排序取前 2 张，完全不看这张票好不好完成。
///      会留下高分但根本修不通的票，最后扣分。
/// </summary>
public class TicketAcquisitionTests
{
    // ---------- 接票时机 ----------

    [Fact]
    public void DrawsTicketsWhenAllTicketsCompleted()
    {
        // 手头票已全部连通 → 应该去接新票
        var snap = NewSnap(hand: 10, cars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 1);
        // 这张票 A→C 已连通（NeedCars = 0）
        snap.MyTickets.Add(Ticket(100, "A", "C", 10));

        // 没有可修的路（模拟「无事可做」的局面）
        snap.AvailableActions.Remove("ClaimRoute");

        Assert.True(ShouldDraw(snap));
    }

    [Fact]
    public void DrawsTicketsWhenNearlyDoneAndPlentyCards()
    {
        // 还差 2 节，手上 20 张卡 → 即将完成 + 充足
        var snap = NewSnap(hand: 20, cars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 1);
        AddRoute(snap, 2, "B", "C", 2, owner: 0);   // 还差这 2 节
        snap.MyTickets.Add(Ticket(100, "A", "C", 10));

        // 关键：这里要验证「接票优先于抽车卡」，
        // 所以移除 ClaimRoute（否则会先去修那条路，那是正确行为）
        snap.AvailableActions.Remove("ClaimRoute");

        Assert.True(ShouldDraw(snap));
    }

    [Fact]
    public void DoesNotDrawWhenMuchWorkLeft()
    {
        // 还差 20 节，手上只有 5 张卡 → 活太多，先干活
        var snap = NewSnap(hand: 5, cars: 40);
        AddRoute(snap, 1, "A", "B", 10, owner: 0);
        AddRoute(snap, 2, "B", "C", 10, owner: 0);
        snap.MyTickets.Add(Ticket(100, "A", "C", 10));

        Assert.False(ShouldDraw(snap));
    }

    [Fact]
    public void DoesNotDrawWhenCardsAreTight()
    {
        // 还差 3 节，手上只有 3 张卡（不够富余）→ 不接
        var snap = NewSnap(hand: 3, cars: 40);
        AddRoute(snap, 1, "A", "B", 3, owner: 0);
        snap.MyTickets.Add(Ticket(100, "A", "B", 10));

        Assert.False(ShouldDraw(snap));
    }

    [Fact]
    public void DoesNotDrawWhenTrainCarsNearlyGone()
    {
        // 车厢只剩 5 节 → 别再接票，做不完要扣分
        var snap = NewSnap(hand: 30, cars: 5);
        snap.MyTickets.Add(Ticket(100, "A", "B", 10));

        Assert.False(ShouldDraw(snap));
    }

    [Fact]
    public void DoesNotDrawBeyondTicketCap()
    {
        // 已经 6 张票 → 到上限，不再接
        var snap = NewSnap(hand: 30, cars: 40);
        for (var i = 0; i < 6; i++)
            snap.MyTickets.Add(Ticket(100 + i, $"A{i}", $"B{i}", 5));

        Assert.False(ShouldDraw(snap));
    }

    [Fact]
    public void DrawsWhenNoTicketsAtAll()
    {
        var snap = NewSnap(hand: 5, cars: 40);

        Assert.True(ShouldDraw(snap));
    }

    // ---------- 选票时评估进路 ----------

    [Fact]
    public void PrefersReachableTicketOverHighScoreBlocked()
    {
        // 票 A：20 分，但终点被对手完全封死（修不通）
        // 票 B：8 分，只需 1 节就能完成
        var snap = NewSnap(hand: 20, cars: 40);
        AddRoute(snap, 1, "A", "B", 1, owner: 1);
        AddRoute(snap, 2, "B", "C", 1, owner: 1);   // A→C 已连通

        // X 被彻底封死：只有一条对手占着的路
        AddRoute(snap, 3, "X", "Y", 1, owner: 2);
        AddRoute(snap, 4, "Y", "Z", 1, owner: 2);

        snap.OfferedTickets.Add(Ticket(200, "X", "Z", 20));   // 高分但走不通
        snap.OfferedTickets.Add(Ticket(201, "A", "C", 8));    // 低分但已连通

        var action = DecideTickets(snap);

        Assert.NotNull(action);
        Assert.Contains(201, action!.TicketIds!);
    }

    [Fact]
    public void PrefersCheaperTicketOverExpensiveHigherScore()
    {
        // 票 A：10 分，需 1 节 → 比值 5.0
        // 票 B：15 分，需 10 节 → 比值 1.36
        var snap = NewSnap(hand: 30, cars: 40);
        AddRoute(snap, 1, "A", "B", 1, owner: 0);

        AddRoute(snap, 2, "X", "Y", 10, owner: 0);

        snap.OfferedTickets.Add(Ticket(300, "A", "B", 10));
        snap.OfferedTickets.Add(Ticket(301, "X", "Y", 15));

        var action = DecideTickets(snap);

        Assert.NotNull(action);
        // A 性价比更高，应该优先保留
        Assert.Contains(300, action!.TicketIds!);
    }

    [Fact]
    public void KeepsAtLeastTwoOnInitialChoice()
    {
        // 开局（手上没票）三选 → 至少留 2 张
        var snap = NewSnap(hand: 20, cars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 0);
        AddRoute(snap, 2, "B", "C", 2, owner: 0);
        AddRoute(snap, 3, "C", "D", 2, owner: 0);

        snap.OfferedTickets.Add(Ticket(400, "A", "B", 5));
        snap.OfferedTickets.Add(Ticket(401, "B", "C", 6));
        snap.OfferedTickets.Add(Ticket(402, "C", "D", 7));

        var action = DecideTickets(snap);

        Assert.NotNull(action);
        Assert.True(action!.TicketIds!.Count >= 2,
            $"开局至少要留 2 张，实际留了 {action.TicketIds.Count} 张");
    }

    [Fact]
    public void CanKeepOnlyOneWhenAddingTickets()
    {
        // 已有票时三选，允许只留 1 张（不好就少拿）
        var snap = NewSnap(hand: 20, cars: 40);
        snap.MyTickets.Add(Ticket(99, "P", "Q", 5));

        AddRoute(snap, 1, "A", "B", 1, owner: 0);

        snap.OfferedTickets.Add(Ticket(400, "A", "B", 10));
        snap.OfferedTickets.Add(Ticket(401, "X", "Y", 3));   // 修不通
        snap.OfferedTickets.Add(Ticket(402, "M", "N", 3));   // 修不通

        var action = DecideTickets(snap);

        Assert.NotNull(action);
        Assert.True(action!.TicketIds!.Count >= 1);
    }

    [Fact]
    public void NeverKeepsMoreThanThree()
    {
        var snap = NewSnap(hand: 40, cars: 40);
        for (var i = 0; i < 6; i++)
            AddRoute(snap, i + 1, $"C{i}", $"C{i + 1}", 1, owner: 0);
        for (var i = 0; i < 6; i++)
            snap.OfferedTickets.Add(Ticket(500 + i, $"C{i}", $"C{i + 1}", 5));

        var action = DecideTickets(snap);

        Assert.NotNull(action);
        Assert.True(action!.TicketIds!.Count <= 3,
            $"最多留 3 张，实际 {action.TicketIds.Count} 张");
    }

    [Fact]
    public void ReasoningExplainsRouteEvaluation()
    {
        var snap = NewSnap(hand: 20, cars: 40);
        AddRoute(snap, 1, "A", "B", 2, owner: 0);
        snap.OfferedTickets.Add(Ticket(600, "A", "B", 10));
        snap.OfferedTickets.Add(Ticket(601, "A", "B", 5));

        var action = DecideTickets(snap);

        Assert.NotNull(action);
        // 理由里要说明「需 N 节」，让日志能看出是算过进路的
        Assert.Contains("需", action!.Reasoning);
    }

    // ---------- 辅助 ----------

    private static bool ShouldDraw(GameSnapshot snap)
    {
        // 通过公开的 Decide 走一遍：能返回 DrawTickets 说明判定为「该接票」
        var action = LocalBrain.Decide(snap, ticketPhase: false);
        return action?.Kind == ActionKind.DrawTickets;
    }

    private static GameAction? DecideTickets(GameSnapshot snap)
        => LocalBrain.Decide(snap, ticketPhase: true);

    private static GameSnapshot NewSnap(int hand, int cars)
    {
        var snap = new GameSnapshot
        {
            RoomId = "t",
            Phase = GamePhase.Playing,
            IsMyTurn = true
        };
        snap.Seats.Add(new PlayerSeat { Seat = 1, IsMe = true, Occupied = true, TrainCars = cars });
        snap.Seats.Add(new PlayerSeat { Seat = 2, Occupied = true, TrainCars = 40 });

        // 必须声明可用动作，否则 Decide 里的 actions.Contains 全 false，
        // 永远返回 null（测试就白测了）。
        snap.AvailableActions.Add("DrawTickets");
        snap.AvailableActions.Add("TakeBlind");
        snap.AvailableActions.Add("TakeFaceUp");
        snap.AvailableActions.Add("ClaimRoute");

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
