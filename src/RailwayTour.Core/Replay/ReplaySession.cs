using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailwayTour.Core.Replay;

/// <summary>一条回放记录：谁做了什么、AI 怎么想的、当时页面长什么样。</summary>
public sealed class ReplayStep
{
    public int Index { get; set; }

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;

    /// <summary>操作者：座位号 + 名字，如 “#1 AI”。</summary>
    public string Actor { get; set; } = string.Empty;

    public string ActorKind { get; set; } = "AI"; // AI / Player / Other

    /// <summary>动作描述，如 “拿明牌 蓝”。</summary>
    public string ActionText { get; set; } = string.Empty;

    /// <summary>动作的原始 JSON（AI 返回的）。</summary>
    public string? ActionJson { get; set; }

    /// <summary>AI 思考原文。</summary>
    public string? Reasoning { get; set; }

    /// <summary>思考原文的中文翻译。</summary>
    public string? ReasoningTranslated { get; set; }

    /// <summary>动作执行结果。</summary>
    public string Result { get; set; } = string.Empty;

    public bool Success { get; set; }

    /// <summary>执行后快照（PNG 文件相对路径）。</summary>
    public string? SnapshotFile { get; set; }

    /// <summary>执行前的结构化局面（便于文本导出）。</summary>
    public string? SnapshotSummary { get; set; }
}

/// <summary>一局游戏的完整回放。</summary>
public sealed class ReplaySession
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");

    public string RoomId { get; set; } = string.Empty;

    /// <summary>
    /// 游戏名（铁路环游 / 卡坦岛 / 牛头王）。
    /// 之前导出的文本标题硬编码「铁路环游」，牛头王和卡坦岛也被写成铁路环游。
    /// </summary>
    public string GameName { get; set; } = "铁路环游";

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;

    public DateTimeOffset? EndedAt { get; set; }

    public string Result { get; set; } = string.Empty;

    public List<ReplayStep> Steps { get; set; } = new();

    /// <summary>会话目录（快照文件在这里）。</summary>
    [JsonIgnore]
    public string Directory { get; set; } = string.Empty;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ReplaySession? Load(string path)
    {
        try
        {
            var session = JsonSerializer.Deserialize<ReplaySession>(File.ReadAllText(path), JsonOptions);
            if (session != null) session.Directory = Path.GetDirectoryName(path) ?? string.Empty;
            return session;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Save()
    {
        if (string.IsNullOrEmpty(Directory)) return;
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(Path.Combine(Directory, "session.json"), ToJson());
    }

    /// <summary>导出「原文 + 翻译」的思考文本，按步数分隔。</summary>
    public string BuildTranscript()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"# 《{GameName}》对局记录 房间 {RoomId}");
        sb.AppendLine($"开始: {StartedAt:yyyy-MM-dd HH:mm:ss}  结束: {(EndedAt.HasValue ? EndedAt.Value.ToString("yyyy-MM-dd HH:mm:ss") : "-")}");
        if (!string.IsNullOrWhiteSpace(Result)) sb.AppendLine($"结果: {Result}");
        sb.AppendLine();

        foreach (var step in Steps.OrderBy(s => s.Index))
        {
            sb.AppendLine($"## 第 {step.Index} 步 · {step.Timestamp:HH:mm:ss} · {step.Actor}");
            sb.AppendLine($"操作: {step.ActionText}");
            if (!string.IsNullOrWhiteSpace(step.Result)) sb.AppendLine($"结果: {(step.Success ? "成功" : "失败")} - {step.Result}");
            if (!string.IsNullOrWhiteSpace(step.Reasoning))
            {
                sb.AppendLine("思考（原文）:");
                sb.AppendLine(step.Reasoning.Trim());
            }
            if (!string.IsNullOrWhiteSpace(step.ReasoningTranslated))
            {
                sb.AppendLine("思考（中文）:");
                sb.AppendLine(step.ReasoningTranslated.Trim());
            }
            if (!string.IsNullOrWhiteSpace(step.ActionJson))
            {
                sb.AppendLine("动作 JSON:");
                sb.AppendLine("```json");
                sb.AppendLine(step.ActionJson.Trim());
                sb.AppendLine("```");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
