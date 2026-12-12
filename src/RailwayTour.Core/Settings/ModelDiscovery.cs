using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace RailwayTour.Core.Settings;

/// <summary>检测 Key 并拉取该账号真实可用的模型列表。</summary>
public static class ModelDiscovery
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>检测结果。</summary>
    public sealed class Result
    {
        public bool Ok { get; init; }
        public string Message { get; init; } = string.Empty;
        public IReadOnlyList<string> Models { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// 请求 GET {baseUrl}/models 验证 Key，并返回模型 id 列表。
    /// 失败时把服务端返回的错误信息带回去，方便用户判断是 Key 错还是地址错。
    /// </summary>
    public static async Task<Result> ProbeAsync(string baseUrl, string apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return new Result { Ok = false, Message = "请先填模型地址" };
        if (string.IsNullOrWhiteSpace(apiKey))
            return new Result { Ok = false, Message = "请先填 Key" };

        var url = baseUrl.TrimEnd('/') + "/models";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var brief = Brief(body);
                return new Result
                {
                    Ok = false,
                    Message = $"HTTP {(int)resp.StatusCode}: {brief}"
                };
            }

            var models = ParseModels(body);
            return new Result
            {
                Ok = true,
                Message = models.Count > 0 ? $"检测成功，共 {models.Count} 个模型" : "Key 有效，但没返回模型列表",
                Models = models
            };
        }
        catch (TaskCanceledException)
        {
            return new Result { Ok = false, Message = "请求超时" };
        }
        catch (HttpRequestException ex)
        {
            return new Result { Ok = false, Message = $"连接失败: {ex.Message}" };
        }
    }

    /// <summary>解析 /models 响应，兼容 {"data":[{id}]} 和 {"models":[{name}]}。</summary>
    public static IReadOnlyList<string> ParseModels(string json)
    {
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            JsonElement arr;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) &&
                d.ValueKind == JsonValueKind.Array)
                arr = d;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("models", out var m) &&
                     m.ValueKind == JsonValueKind.Array)
                arr = m;
            else if (root.ValueKind == JsonValueKind.Array)
                arr = root;
            else
                return list;

            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
                    continue;
                }
                if (item.ValueKind != JsonValueKind.Object) continue;

                foreach (var key in new[] { "id", "name", "model" })
                {
                    if (!item.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String) continue;
                    var s = v.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) { list.Add(s.Trim()); break; }
                }
            }
        }
        catch (JsonException)
        {
            return list;
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase)
                   .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                   .ToList();
    }

    /// <summary>截断错误信息，避免把整页 HTML 塞进弹窗。</summary>
    private static string Brief(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "(无内容)";
        var s = body.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length <= 160 ? s : s[..160] + "…";
    }
}
