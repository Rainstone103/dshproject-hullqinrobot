using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Models;

public enum ActionKind
{
    Unknown = 0,
    /// <summary>从明牌区拿一张（可能连续两次）。</summary>
    TakeFaceUp,
    /// <summary>从牌堆暗抽一张。</summary>
    TakeBlind,
    /// <summary>抽车票。</summary>
    DrawTickets,
    /// <summary>修建铁路。</summary>
    ClaimRoute,
    /// <summary>选车票阶段：保留车票。</summary>
    KeepTickets,
    /// <summary>等待（不该轮到我就等）。</summary>
    Wait,
    /// <summary>开始游戏（房主）。</summary>
    StartGame
}

public sealed class GameAction
{
    public ActionKind Kind { get; set; } = ActionKind.Unknown;

    /// <summary>拿明牌时的颜色。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrainColor? Color { get; set; }

    /// <summary>修路时的路线 id。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RouteId { get; set; }

    /// <summary>修路/选票时使用的颜色（灰路必须指定）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrainColor? UseColor { get; set; }

    /// <summary>保留哪些车票（票 id）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? TicketIds { get; set; }

    /// <summary>
    /// 修路时自己指定的付款组合：颜色 → 张数。
    ///
    /// 由 AI 决定花哪几张，而不是一律用页面默认的「推荐支付」。
    /// 例如要攒 6 张蓝修长路，修短途时就该花红/橙，别动蓝。
    /// 为空表示让程序按启发式挑。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<TrainColor, int>? PayPlan { get; set; }

    /// <summary>付款理由（回放里能看出它为什么这么花）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PayReason { get; set; }

    /// <summary>AI 的思考文本（回放用）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reasoning { get; set; }

    /// <summary>
    /// AI 想记进自己笔记的重点（可选）。
    ///
    /// 笔记是每个 AI 独立的草稿本（临时、内存、最多 512 KiB），
    /// 用来记跨回合要做的事，例如「攒 6 张蓝修芝加哥→纽约」。
    /// 和上下文压缩无关：压缩只管对话历史，笔记由 AI 自己决定记什么。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public override string ToString() => Kind switch
    {
        ActionKind.TakeFaceUp => $"拿明牌 {Color?.ToChinese()}",
        ActionKind.TakeBlind => "暗抽一张",
        ActionKind.DrawTickets => "抽取车票",
        ActionKind.ClaimRoute => $"修路 #{RouteId}",
        ActionKind.KeepTickets => $"保留车票 [{string.Join(",", TicketIds ?? new List<int>())}]",
        ActionKind.StartGame => "开始游戏",
        ActionKind.Wait => "等待",
        _ => "未知操作"
    };

    /// <summary>把 AI 返回的 JSON 解析成动作，尽量宽容。</summary>
    public static GameAction? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        json = ExtractJsonObject(json);
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var action = new GameAction();

            if (TryGet(root, "action", out var actEl))
            {
                action.Kind = ParseKind(actEl.ValueKind == JsonValueKind.String ? actEl.GetString() : actEl.ToString());
            }
            else if (TryGet(root, "kind", out var kindEl))
            {
                action.Kind = ParseKind(kindEl.ValueKind == JsonValueKind.String ? kindEl.GetString() : kindEl.ToString());
            }

            if (TryGet(root, "color", out var colorEl))
            {
                var c = TrainColorExtensions.ParseColor(colorEl.ValueKind == JsonValueKind.String ? colorEl.GetString() : colorEl.ToString());
                if (c != TrainColor.Unknown) action.Color = c;
            }

            if (TryGet(root, "routeId", out var routeEl) || TryGet(root, "route_id", out routeEl) || TryGet(root, "route", out routeEl))
            {
                if (routeEl.ValueKind == JsonValueKind.Number && routeEl.TryGetInt32(out var rid)) action.RouteId = rid;
                else if (routeEl.ValueKind == JsonValueKind.String && int.TryParse(routeEl.GetString(), out var rid2)) action.RouteId = rid2;
            }

            if (TryGet(root, "useColor", out var ucEl) || TryGet(root, "use_color", out ucEl) || TryGet(root, "payColor", out ucEl))
            {
                var c = TrainColorExtensions.ParseColor(ucEl.ValueKind == JsonValueKind.String ? ucEl.GetString() : ucEl.ToString());
                if (c != TrainColor.Unknown) action.UseColor = c;
            }

            if (TryGet(root, "ticketIds", out var tEl) || TryGet(root, "ticket_ids", out tEl) || TryGet(root, "tickets", out tEl))
            {
                var list = new List<int>();
                if (tEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in tEl.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var v)) list.Add(v);
                        else if (item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString(), out var v2)) list.Add(v2);
                    }
                }
                else if (tEl.ValueKind == JsonValueKind.String)
                {
                    foreach (var piece in (tEl.GetString() ?? string.Empty).Split(new[] { ',', ' ', '[', ']' }, StringSplitOptions.RemoveEmptyEntries))
                        if (int.TryParse(piece, out var v3)) list.Add(v3);
                }
                if (list.Count > 0) action.TicketIds = list;
            }

            if (TryGet(root, "reasoning", out var rEl) || TryGet(root, "thinking", out rEl) || TryGet(root, "reason", out rEl) || TryGet(root, "thought", out rEl))
            {
                action.Reasoning = rEl.ValueKind == JsonValueKind.String ? rEl.GetString() : rEl.ToString();
            }

            // 付款组合：{"payPlan":{"蓝":2,"火车头":1}} 或 {"payPlan":[{"color":"蓝","count":2}]}
            if (TryGet(root, "payPlan", out var ppEl) || TryGet(root, "pay_plan", out ppEl) || TryGet(root, "pay", out ppEl))
            {
                var plan = new Dictionary<TrainColor, int>();
                if (ppEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in ppEl.EnumerateObject())
                    {
                        var c = TrainColorExtensions.ParseColor(p.Name);
                        if (c == TrainColor.Unknown) continue;
                        var n = p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var v) ? v : 0;
                        if (n > 0) plan[c] = n;
                    }
                }
                else if (ppEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in ppEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (!TryGet(item, "color", out var cEl)) continue;
                        var c = TrainColorExtensions.ParseColor(cEl.ValueKind == JsonValueKind.String ? cEl.GetString() : cEl.ToString());
                        if (c == TrainColor.Unknown) continue;
                        var n = TryGet(item, "count", out var nEl) && nEl.ValueKind == JsonValueKind.Number && nEl.TryGetInt32(out var v) ? v : 0;
                        if (n > 0) plan[c] = n;
                    }
                }
                if (plan.Count > 0) action.PayPlan = plan;
            }

            if (TryGet(root, "payReason", out var prEl) || TryGet(root, "pay_reason", out prEl))
            {
                action.PayReason = prEl.ValueKind == JsonValueKind.String ? prEl.GetString() : prEl.ToString();
            }

            return action.Kind == ActionKind.Unknown ? null : action;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        foreach (var p in root.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    public static ActionKind ParseKind(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ActionKind.Unknown;
        var t = text.Trim().ToLowerInvariant().Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty);
        return t switch
        {
            "takefaceup" or "faceup" or "drawfaceup" or "takemarket" or "拿明牌" or "取明牌" => ActionKind.TakeFaceUp,
            "takeblind" or "blind" or "drawblind" or "takefromdeck" or "暗抽" or "暗抽一张" or "摸牌" => ActionKind.TakeBlind,
            "drawtickets" or "tickets" or "drawdestination" or "抽车票" or "抽取车票" or "拿车票" => ActionKind.DrawTickets,
            "claimroute" or "claim" or "build" or "修路" or "修建铁路" or "占路" => ActionKind.ClaimRoute,
            "keeptickets" or "keep" or "保留车票" or "选车票" => ActionKind.KeepTickets,
            "wait" or "等待" or "pass" => ActionKind.Wait,
            "startgame" or "start" or "开始游戏" => ActionKind.StartGame,
            _ => ActionKind.Unknown
        };
    }

    /// <summary>从模型输出里抠出第一个 JSON 对象（兼容 ```json 代码块和前后废话）。</summary>
    public static string ExtractJsonObject(string text)
    {
        var t = text.Trim();
        var fence = t.IndexOf("```", StringComparison.Ordinal);
        if (fence >= 0)
        {
            var afterFence = t.IndexOf('\n', fence);
            if (afterFence > 0)
            {
                var end = t.IndexOf("```", afterFence, StringComparison.Ordinal);
                if (end > afterFence) t = t.Substring(afterFence + 1, end - afterFence - 1);
            }
        }

        var start = t.IndexOf('{');
        if (start < 0) return t;
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = start; i < t.Length; i++)
        {
            var ch = t[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '"') inString = true;
            else if (ch == '{') depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0) return t.Substring(start, i - start + 1);
            }
        }
        return t.Substring(start);
    }
}
