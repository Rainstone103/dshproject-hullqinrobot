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
          · 修城市 = 麦2 + 矿3 → 2 分，产出翻倍（把已有村庄升级）
          · 修道路 = 木1 + 砖1 → 扩张用
          · 买发展卡 = 羊1 + 麦1 + 矿1 → 随机发展卡
        - 骰子出 7 会触发强盗：所有人手牌 > 7 要弃一半，然后移动强盗。
        - 分数来源：村庄 1 分、城市 2 分、分数卡 1 分、最长道路 +2、最大军队 +2。
        - 先到 10 分获胜。

        策略建议：
        - 优先把村庄升级成城市（产出翻倍，最划算）。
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
        sb.AppendLine($"【当前分数】{snap.VictoryPoints} 分（村庄{snap.Villages.Count} 城市{snap.Cities.Count} 分数卡{snap.DevCards.Vp}）");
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

        sb.AppendLine($"  {name}（{costText}）：{status}");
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
