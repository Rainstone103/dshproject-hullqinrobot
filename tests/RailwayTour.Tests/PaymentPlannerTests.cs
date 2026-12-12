using RailwayTour.Core.Ai;
using RailwayTour.Core.Models;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 修路付款的颜色选择。
///
/// 需求（用户原话）：「有时候需要涉及到后续资源分配（我要做6个蓝色的一条路），
/// 它给你分配了俩蓝色，你就需要改。」
///
/// 也就是：页面的「推荐支付」只保证合法，不保证划算。
/// 要能在合法前提下，优先花富余的颜色，把攒着的颜色留下来。
/// </summary>
public class PaymentPlannerTests
{
    private static Dictionary<TrainColor, int> Hand(params (TrainColor, int)[] items) =>
        items.ToDictionary(x => x.Item1, x => x.Item2);

    [Fact]
    public void PrefersAbundantColorOverScarce()
    {
        // 6 张蓝（要留着修长路）、5 张红（富余）
        // 修一条 3 节的路，应该花红不花蓝
        var hand = Hand((TrainColor.Blue, 6), (TrainColor.Red, 5));
        var reserve = new Dictionary<TrainColor, int> { [TrainColor.Blue] = 4 };

        var plan = PaymentPlanner.Choose(hand, 3, requiredColor: null, reserve);

        Assert.NotNull(plan);
        Assert.Equal(3, plan!.Total);
        Assert.False(plan.Use.ContainsKey(TrainColor.Blue), "不该动要留的蓝");
        Assert.Equal(3, plan.Use[TrainColor.Red]);
    }

    [Fact]
    public void UsesScarceColorWhenNothingElseLeft()
    {
        // 只有蓝色可用时，为了修路还是得花（保底不能把自己卡死）
        var hand = Hand((TrainColor.Blue, 5));
        var reserve = new Dictionary<TrainColor, int> { [TrainColor.Blue] = 4 };

        var plan = PaymentPlanner.Choose(hand, 2, requiredColor: null, reserve);

        Assert.NotNull(plan);
        Assert.Equal(2, plan!.Total);
        // 5 张留 4 张 → 只有 1 张富余，剩下 1 张只能动保底
        Assert.True(plan.Use.ContainsKey(TrainColor.Blue));
    }

    [Fact]
    public void LocomotiveIsLastResort()
    {
        // 有普通颜色可用时不动火车头
        var hand = Hand((TrainColor.Blue, 5), (TrainColor.Locomotive, 3));

        var plan = PaymentPlanner.Choose(hand, 2, requiredColor: null);

        Assert.NotNull(plan);
        Assert.False(plan!.Use.ContainsKey(TrainColor.Locomotive), "有普通颜色就不该花火车头");
    }

    [Fact]
    public void LocomotiveFillsGapWhenNeeded()
    {
        // 本色只有 1 张，需要 3 张 → 用 2 张火车头补
        var hand = Hand((TrainColor.Blue, 1), (TrainColor.Locomotive, 3));

        var plan = PaymentPlanner.Choose(hand, 3, requiredColor: TrainColor.Blue);

        Assert.NotNull(plan);
        Assert.Equal(1, plan!.Use[TrainColor.Blue]);
        Assert.Equal(2, plan.Use[TrainColor.Locomotive]);
    }

    [Fact]
    public void RequiredColorRouteUsesThatColor()
    {
        // 普通路线只能用指定颜色（+火车头）
        var hand = Hand((TrainColor.Blue, 5), (TrainColor.Red, 5));

        var plan = PaymentPlanner.Choose(hand, 3, requiredColor: TrainColor.Red);

        Assert.NotNull(plan);
        Assert.Equal(3, plan!.Use[TrainColor.Red]);
        Assert.False(plan.Use.ContainsKey(TrainColor.Blue), "指定红色的路线不该用蓝");
    }

    [Fact]
    public void ReturnsNullWhenNotEnoughCards()
    {
        var hand = Hand((TrainColor.Blue, 2));

        var plan = PaymentPlanner.Choose(hand, 5, requiredColor: null);

        Assert.Null(plan);
    }

    [Fact]
    public void ReturnsNullWhenRequiredColorMissing()
    {
        // 指定颜色一张都没有，火车头也不够 → 付不了
        var hand = Hand((TrainColor.Blue, 5), (TrainColor.Locomotive, 1));

        var plan = PaymentPlanner.Choose(hand, 3, requiredColor: TrainColor.Red);

        Assert.Null(plan);
    }

    [Fact]
    public void IgnoresZeroAndUnknownColors()
    {
        var hand = Hand((TrainColor.Blue, 0), (TrainColor.Unknown, 5), (TrainColor.Red, 3));

        var plan = PaymentPlanner.Choose(hand, 2, requiredColor: null);

        Assert.NotNull(plan);
        Assert.Equal(2, plan!.Total);
        Assert.False(plan.Use.ContainsKey(TrainColor.Unknown));
    }

    [Fact]
    public void FindConflictsDetectsWastedReservedColor()
    {
        // 推荐支付花了 2 张蓝，而蓝是要留的 → 有冲突
        var recommended = new Dictionary<TrainColor, int>
        {
            [TrainColor.Blue] = 2,
            [TrainColor.Red] = 1
        };
        var reserve = new Dictionary<TrainColor, int> { [TrainColor.Blue] = 4 };

        var conflicts = PaymentPlanner.FindConflicts(recommended, reserve);

        Assert.Single(conflicts);
        Assert.Equal(TrainColor.Blue, conflicts[0].Color);
        Assert.Equal(2, conflicts[0].Wasted);
    }

    [Fact]
    public void FindConflictsIgnoresLocomotive()
    {
        // 火车头不算「浪费预留色」（它本来就是万能牌）
        var recommended = new Dictionary<TrainColor, int> { [TrainColor.Locomotive] = 2 };
        var reserve = new Dictionary<TrainColor, int> { [TrainColor.Locomotive] = 3 };

        var conflicts = PaymentPlanner.FindConflicts(recommended, reserve);

        Assert.Empty(conflicts);
    }

    [Fact]
    public void PlanDescribeIsReadable()
    {
        var plan = new PaymentPlanner.Plan(
            new Dictionary<TrainColor, int> { [TrainColor.Blue] = 2, [TrainColor.Locomotive] = 1 },
            "测试");

        var text = plan.Describe();

        Assert.Contains("蓝2", text);
        Assert.Contains("火车头1", text);
        Assert.Equal(3, plan.Total);
    }

    [Fact]
    public void MixedColorRouteCombinesAbundantColors()
    {
        // 「任意同色」可以混色：6 蓝 + 5 红 + 4 黄，修 5 节
        // 蓝要留 4 → 富余 2；红富余 5；黄富余 4
        // 应该先花红/黄，不动蓝
        var hand = Hand(
            (TrainColor.Blue, 6),
            (TrainColor.Red, 5),
            (TrainColor.Yellow, 4));
        var reserve = new Dictionary<TrainColor, int> { [TrainColor.Blue] = 4 };

        var plan = PaymentPlanner.Choose(hand, 5, requiredColor: null, reserve);

        Assert.NotNull(plan);
        Assert.Equal(5, plan!.Total);
        Assert.False(plan.Use.ContainsKey(TrainColor.Blue), "蓝要留着修长路");
    }
}
