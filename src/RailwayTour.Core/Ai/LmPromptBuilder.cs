using System.Text;
using System.Text.Json;
using RailwayTour.Core.Models;

namespace RailwayTour.Core.Ai;

/// <summary>模型给出的一回合行动。</summary>
public sealed class LmAiAction
{
    /// <summary>PlaceTiles 或 DrawTile。</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>要出的牌组（每项是一个合法牌组）。</summary>
    public List<List<LmTile>> Groups { get; set; } = new();

    public string Reasoning { get; set; } = string.Empty;
}

/// <summary>
/// 拉密的提示词构造。
///
/// 拉密是纯逻辑游戏，不需要语言联想，所以本地算法（LmRules）就够用。
/// 这里给 LLM 用，主要是让用户选在线模型时也能玩，并且能处理
/// 「要不要重组桌面」这类需要权衡的局面。
/// </summary>
public static class LmPromptBuilder
{
    public const string SystemPrompt = """
        你在玩桌游「拉密」（Rummikub）。目标：最先把自己手牌出完。

        牌组规则（只有两种合法牌组）：
        - 顺组：3 张以上、同色、数字连续。1 只能接 2，不能接 13。
        - 群组：3~4 张、同数字、颜色互不相同。
        - 百搭（wild）可以代替任何一张牌。

        出牌规则：
        - 第一次出牌叫「破冰」：桌面新牌组的数字合计必须 ≥ 30，且只能用自己手牌。
        - 破冰之后，可以把自己手牌接到桌面已有牌组的两端。
        - 出不了牌（或不想出）就摸一张，回合结束。
        - 先出完手牌者获胜。

        策略要点：
        - 破冰前：优先凑出「总分 ≥ 30 且张数最多」的一组或多组。
          百搭尽量留到关键位置，不要浪费在凑分上。
        - 破冰后：优先出张数多的组合（目标是清空手牌，不是攒分）。
        - 不要为了省牌而少出：手牌越少越接近胜利。
        - 如果这一手出不了牌，就摸牌，不要硬凑非法组合。

        只输出 JSON，不要别的话。
        """;

    /// <summary>把当前局面渲染成用户提示。</summary>
    public static string BuildUserPrompt(LmSnapshot snap)
    {
        var sb = new StringBuilder();

        sb.AppendLine("【当前局面】");
        sb.AppendLine($"- 版本：{snap.DeckMode}");
        sb.AppendLine($"- 状态：{(snap.HasBrokenIce ? "已破冰（可以接桌面牌组）" : $"未破冰（首次出牌需合计 ≥{LmRules.BreakIceThreshold} 分）")}");
        sb.AppendLine($"- 手牌 {snap.Hand.Count} 张");
        sb.AppendLine();

        // 手牌
        sb.AppendLine("【我的手牌】");
        sb.AppendLine(RenderTiles(snap.Hand));
        sb.AppendLine();

        // 桌面
        if (snap.Board.Count > 0)
        {
            sb.AppendLine("【桌面已有的牌组】");
            foreach (var g in snap.Board.OrderBy(x => x.Index))
            {
                var kind = ClassifyGroup(g.Tiles);
                sb.AppendLine($"  第{g.Index + 1}组（{kind}）：{RenderTiles(g.Tiles)}");
            }
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("【桌面】空的（还没人出过牌）");
            sb.AppendLine();
        }

        // 规则引擎的建议（给模型参考，避免它给出非法组合）
        var best = LmRules.FindBestPlay(snap);
        if (best.Count > 0)
        {
            sb.AppendLine("【规则引擎算出的可行方案（可参考）】");
            foreach (var g in best)
                sb.AppendLine($"  {RenderTiles(g)}  （{ClassifyGroup(g)}，{LmRules.Score(g)} 分）");
            sb.AppendLine($"  合计 {best.Sum(LmRules.Score)} 分，{best.Sum(g => g.Count)} 张");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("【规则引擎结论】当前手牌凑不出合法牌组，应该摸牌。");
            sb.AppendLine();
        }

        // 任务
        sb.AppendLine("【现在要做】给出这一回合的行动。");
        sb.AppendLine("""
            {"action": "PlaceTiles", "groups": [[{"num": 3, "color": "red"}, {"num": 4, "color": "red"}, {"num": 5, "color": "red"}]], "reasoning": "..."}
            """);
        sb.AppendLine("或者出不了牌时：");
        sb.AppendLine("""
            {"action": "DrawTile", "reasoning": "..."}
            """);
        sb.AppendLine();
        sb.AppendLine("颜色只能写 red / black / blue / orange；百搭写 \"wild\": true。");
        sb.AppendLine("groups 里每个数组必须是一个合法牌组，且所有牌都必须来自我的手牌。");

        return sb.ToString();
    }

    /// <summary>把一组牌渲染成文本。</summary>
    private static string RenderTiles(IEnumerable<LmTile> tiles) =>
        string.Join(" ", tiles.Select(t => t.Wild ? "[百搭]" : $"{t.Num}{LmTile.ColorText(t.Color)}"));

    /// <summary>
    /// 解析模型输出。
    ///
    /// 模型经常在 JSON 外面包一层 ```json ``` 或者说几句废话，
    /// 所以先截取第一个 { 到最后一个 }。
    /// 解析失败返回 null，调用方会退回本地算法 —— 绝不能因为
    /// 模型抽风就让 Bot 卡死不出牌。
    /// </summary>
    public static LmAiAction? Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        var text = content.Trim();

        // 去掉 ```json 围栏
        if (text.Contains("```"))
        {
            var start = text.IndexOf("```", StringComparison.Ordinal);
            var end = text.LastIndexOf("```", StringComparison.Ordinal);
            if (end > start + 3)
                text = text[(start + 3)..end];
            text = text.Trim();
            if (text.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                text = text[4..].Trim();
        }

        var l = text.IndexOf('{');
        var r = text.LastIndexOf('}');
        if (l < 0 || r <= l) return null;

        try
        {
            using var doc = JsonDocument.Parse(text[l..(r + 1)]);
            var root = doc.RootElement;

            var action = root.TryGetProperty("action", out var a) ? a.GetString() : null;
            var reasoning = root.TryGetProperty("reasoning", out var rs) ? rs.GetString() : null;

            if (string.IsNullOrWhiteSpace(action)) return null;

            var result = new LmAiAction
            {
                Action = action.Trim(),
                Reasoning = reasoning ?? string.Empty
            };

            // 解析 groups
            if (root.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in groups.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.Array) continue;

                    var tiles = new List<LmTile>();
                    foreach (var t in g.EnumerateArray())
                    {
                        if (t.ValueKind != JsonValueKind.Object) continue;

                        var wild = t.TryGetProperty("wild", out var w) && w.ValueKind == JsonValueKind.True;
                        var num = t.TryGetProperty("num", out var n) && n.TryGetInt32(out var nv) ? nv : 0;
                        var colorText = t.TryGetProperty("color", out var c) ? c.GetString() : null;

                        tiles.Add(new LmTile
                        {
                            Num = wild ? 0 : num,
                            Label = wild ? "🌝" : num.ToString(),
                            Wild = wild,
                            WildKind = wild ? LmWildKind.Normal : LmWildKind.None,
                            Color = wild ? LmColor.Wild : ParseColor(colorText)
                        });
                    }

                    if (tiles.Count > 0) result.Groups.Add(tiles);
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static LmColor ParseColor(string? s) => (s ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "red" => LmColor.Red,
        "black" => LmColor.Black,
        "blue" => LmColor.Blue,
        "orange" => LmColor.Orange,
        _ => LmColor.Unknown
    };

    /// <summary>判断一组牌是顺组还是群组。</summary>
    private static string ClassifyGroup(IReadOnlyList<LmTile> tiles)
    {
        var normal = tiles.Where(t => !t.Wild).ToList();
        if (normal.Count == 0) return "未知";
        if (normal.All(t => t.Num == normal[0].Num)) return "群组";
        return "顺组";
    }
}
