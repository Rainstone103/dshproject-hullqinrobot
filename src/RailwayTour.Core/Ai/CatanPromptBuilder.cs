using System.Text;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>卡坦岛给模型看的提示词。</summary>
public static class CatanPromptBuilder
{
    public const string SystemPrompt = """
        你在玩桌游《卡坦岛》(Catan)。你要根据当前页面状态，选出一个合法动作，只输出 JSON。

        规则要点：
        - 资源有 5 种：🌲木头、🧱砖、🐑羊毛、🌾麦、🪨矿。
        - 建造消耗：
          · 修村庄 = 木1 + 砖1 + 羊1 + 麦1 → 1 分，产出 1 份资源
          · 修城市 = 麦2 + 矿3 → 2 分，把已有村庄升级，周围 3 格资源产出**翻倍**
            （只对该城市自己生效，不会让别人受益）
          · 修道路 = 木1 + 砖1 → 扩张用
          · 买发展卡 = 羊1 + 麦1 + 矿1 → 随机发展卡（可能是分数卡或骑士）
        - 建造名额有限（每人）：村庄最多 5 个、城市最多 4 个、道路最多 15 条。
          名额用完就再也建不了，别浪费回合去点。
          注意：城市是由村庄**升级**来的，升级时村庄名额会退回（村庄 -1、城市 +1），
          所以没有自己的村庄时建不了城市。
        - 骰子出 7 会触发强盗：所有人手牌 > 7 要弃掉一半，然后移动强盗。
        - 分数来源：村庄 1 分、城市 2 分、分数卡 1 分、最长道路 +2、最大军队 +2。
        - 最长道路：连续道路 ≥5 条才有资格，归最长的那位；并列谁都不拿。
          **它是 +2 分，等于两个村庄**，比多铺一条无关的路值钱得多。
          所以修路时优先「接在已有道路链的末端延长它」，
          而不是在地图另一头单独开一段——那样最长链一点没变。
          已经 4 条时，第 5 条就是 +2 分，优先级仅次于「马上能赢」。
        - **2 人局先到 15 分获胜**；3～4 人局先到 10 分获胜。

        策略建议：
        - 优先把村庄升级成城市（周围 3 格产出翻倍，最划算）。
        - 盯着获胜分：快到时优先拿分（建城/建村/买分数卡），别乱铺路。
        - 资源不够时掷骰子，不要浪费回合。
        - 手牌快满（>7）时优先花掉，避免被强盗抢。
        - 什么都建不了就结束回合。

        输出格式（严格 JSON，不要 markdown 代码块）：
        {"op":"<动作>","targetIndex":<目标索引，建造时必填>,"reasoning":"<一句中文思考>"}

        op 只能是：RollDice / BuyHouse / BuyCity / BuyRoad / BuyDevCard / EndTurn / PutHouse / PutRoad
        targetIndex 必须是【可放置目标】列表里的索引。
        """;

    /// <summary>把快照渲染成给模型看的文本。</summary>
    public static string BuildUserPrompt(CatanSnapshot snap, IReadOnlyList<string>? history = null)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"【阶段】{PhaseText(snap.Phase)}");
        sb.AppendLine($"【是否我的回合】{(snap.IsMyTurn ? "是" : "否")}");
        sb.AppendLine($"【我是】玩家{snap.MySeat}{(snap.IsOwner ? "（房主）" : "")}");
        sb.AppendLine($"【当前分数】{snap.VictoryPoints} / {snap.WinPoints} 分（我的村庄{snap.MyVillages} 城市{snap.MyCities} 分数卡{snap.DevCards.Vp}）");

        // 最长道路状态：+2 分，等于两个村庄，必须让模型看见进度
        var roadLen = CatanLongestRoad.Length(snap);
        var roadNeed = CatanLongestRoad.MissingForBonus(snap);
        var roadState = roadNeed == 0
            ? $"已拿到 +2 分（最长 {roadLen} 条）"
            : $"最长 {roadLen} 条，还差 {roadNeed} 条拿 +2 分";
        sb.AppendLine($"【最长道路】{roadState} · 我的道路 {snap.MyRoads} 条");
        sb.AppendLine($"【建造名额】村庄 {snap.MyVillages}/{CatanRules.MaxVillages} · " +
                      $"城市 {snap.MyCities}/{CatanRules.MaxCities} · 道路 {snap.MyRoads}/{CatanRules.MaxRoads}" +
                      (snap.VictoryPoints >= snap.WinPoints ? "  ← 已达到获胜分！" : ""));
        if (!string.IsNullOrWhiteSpace(snap.StatusText))
            sb.AppendLine($"【页面提示】{snap.StatusText}");
        sb.AppendLine();

        sb.AppendLine("【我的手牌】");
        sb.AppendLine($"  {snap.Resources}  合计 {snap.Resources.Total} 张");
        if (snap.DevCards.Total > 0)
            sb.AppendLine($"  发展卡：{snap.DevCards}");
        sb.AppendLine();

        sb.AppendLine("【银行剩余】");
        sb.AppendLine($"  {snap.Bank}  发展卡 {snap.BankDev} 张");
        sb.AppendLine();

        sb.AppendLine("【其他玩家】");
        foreach (var s in snap.Seats)
        {
            if (s.IsMe) continue;
            sb.AppendLine($"  玩家{s.Seat}：{(s.Occupied ? "在座" : "空位")}{(s.IsOwner ? " 房主" : "")}");
        }
        sb.AppendLine();

        sb.AppendLine("【我能做的事】");
        if (snap.AvailableActions.Count == 0) sb.AppendLine("  （无，等待）");
        foreach (var a in snap.AvailableActions)
            sb.AppendLine($"  - {ActionText(a)}");
        sb.AppendLine();

        // 建造可行性
        sb.AppendLine("【建造可行性】");
        AppendAfford(sb, snap, CatanOp.BuyHouse, "修村庄", snap.CanBuildHouse);
        AppendAfford(sb, snap, CatanOp.BuyCity, "修城市", snap.CanBuildCity);
        AppendAfford(sb, snap, CatanOp.BuyRoad, "修道路", snap.CanBuildRoad);
        AppendAfford(sb, snap, CatanOp.BuyDevCard, "买发展卡", snap.CanBuyDev);
        sb.AppendLine();

        // 可放置目标
        sb.AppendLine("【可放置目标】（targetIndex 用这里的索引）");
        if (snap.PlaceTargets.Count == 0)
        {
            sb.AppendLine("  （当前没有可放置的位置）");
        }
        else
        {
            for (var i = 0; i < snap.PlaceTargets.Count; i++)
            {
                var t = snap.PlaceTargets[i];
                sb.AppendLine($"  [{i}] 坐标({t.Cx:0.#},{t.Cy:0.#})");
            }
        }
        sb.AppendLine();

        if (history is { Count: > 0 })
        {
            sb.AppendLine("【最近操作】");
            foreach (var h in history.TakeLast(8)) sb.AppendLine($"  {h}");
            sb.AppendLine();
        }

        sb.AppendLine("请输出下一步动作的 JSON。");
        return sb.ToString();
    }

    private static void AppendAfford(StringBuilder sb, CatanSnapshot snap, CatanOp op, string name, bool buttonUsable)
    {
        var cost = CatanResourceExtensions.CostOf(op);
        var costText = cost == null ? "免费"
            : string.Join(" ", cost.Select(kv => $"{kv.Key.ToChinese()}{kv.Value}"));
        var afford = snap.Resources.CanAfford(cost);
        var missing = snap.Resources.MissingText(cost);

        var status = !buttonUsable ? "按钮不可用"
            : afford ? "✅ 可建"
            : $"❌ 资源不足（{missing}）";

        // 名额用完时明确说出来，否则模型会一直尝试点一个置灰的按钮
        var quota = op switch
        {
            CatanOp.BuyHouse when !snap.CanPlaceMoreVillages =>
                $"  ← 村庄名额已满（{CatanRules.MaxVillages} 个）",
            CatanOp.BuyCity when snap.MyCities >= CatanRules.MaxCities =>
                $"  ← 城市名额已满（{CatanRules.MaxCities} 个）",
            CatanOp.BuyCity when snap.MyVillages == 0 =>
                "  ← 没有自己的村庄可升级",
            CatanOp.BuyRoad when !snap.CanPlaceMoreRoads =>
                $"  ← 道路名额已满（{CatanRules.MaxRoads} 条）",
            _ => string.Empty
        };

        sb.AppendLine($"  {name}（{costText}）：{status}{quota}");
    }

    private static string PhaseText(string phase) => phase switch
    {
        "Home" => "主页",
        "Waiting" => "等待开局",
        "SetupHouse" => "开局放村庄",
        "SetupRoad" => "开局放道路",
        "Playing" => "对局中",
        "Finished" => "已结束",
        _ => "未知"
    };

    private static string ActionText(string a) => a switch
    {
        "RollDice" => "掷骰子",
        "BuildHouse" => "修村庄",
        "BuildCity" => "修城市",
        "BuildRoad" => "修道路",
        "BuyDevCard" => "买发展卡",
        "Trade" => "交易",
        "EndTurn" => "结束回合",
        "PlaceHouse" => "放村庄（开局）",
        "PlaceRoad" => "放道路（开局）",
        "SitDown" => "入座",
        _ => a
    };
}
