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

    /// <summary>AI 的思考文本（回放用）。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reasoning { get; set; }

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
