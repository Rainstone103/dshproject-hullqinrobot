using System.Text.Json;

namespace RailwayTour.Core.Automation;

/// <summary>
/// 探测脚本返回值的预处理。
///
/// 探测脚本都以 <c>return JSON.stringify(...)</c> 结尾，WebView2 把结果当成
/// **字符串** 交回来，里面每一层引号都被转义成 <c>\"</c>。
/// 所以经常拿到这种形态：
/// <code>{\"game\":\"ntw\",\"phase\":\"Playing\",...}</code>
/// 直接丢给 JsonDocument.Parse 会抛异常（表现为日志一直刷「探测返回无法解析」）。
/// 这里统一先解一层转义。
///
/// 另一个坑：探测脚本截断 statusText 时可能把 emoji 从中间切断，
/// 留下孤立代理项（<c>\ud83d</c> 没有配对的低位）。
/// System.Text.Json 默认拒绝这种输入，会让整份结果解析失败。
/// </summary>
public static class ProbeJson
{
    /// <summary>解析选项：容忍孤立代理项（探测截断 emoji 时会出现）。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
        // 关键：探测文本里的 emoji 可能被截断成孤立代理项
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>去掉一层 JSON 字符串转义；失败时按字符替换兜底。</summary>
    public static string Unwrap(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim();

        // 完整 JSON 字符串（首尾有引号）：直接反序列化
        if (s.Length > 1 && s[0] == '"' && s[^1] == '"')
        {
            try
            {
                var un = JsonSerializer.Deserialize<string>(s);
                if (!string.IsNullOrWhiteSpace(un)) return FixSurrogates(un.Trim());
            }
            catch (JsonException) { /* 落到下面兜底 */ }
        }

        // 裸转义形态：{\"a\":1}
        if (s.Contains("\\\"", StringComparison.Ordinal) || s.Contains("\\n", StringComparison.Ordinal))
        {
            try
            {
                // 包一层引号再当 JSON 字符串解析，最稳妥
                var un = JsonSerializer.Deserialize<string>("\"" + s.Replace("\"", "\\\"") + "\"");
                if (!string.IsNullOrWhiteSpace(un)) return FixSurrogates(un.Trim());
            }
            catch (JsonException)
            {
                // 手动兜底
            }

            s = s.Replace("\\\"", "\"")
                 .Replace("\\n", "\n")
                 .Replace("\\r", "\r")
                 .Replace("\\t", "\t")
                 .Replace("\\/", "/");
        }

        return FixSurrogates(s.Trim());
    }

    /// <summary>
    /// 把孤立的 \udXXX 转义替换成 U+FFFD，避免 System.Text.Json 直接抛异常。
    /// 只有「高位后面没跟低位」或「低位前面没有高位」时才算孤立。
    /// </summary>
    public static string FixSurrogates(string s)
    {
        if (string.IsNullOrEmpty(s) || !s.Contains("\\u", StringComparison.Ordinal)) return s;

        var sb = new System.Text.StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 5 < s.Length && s[i + 1] == 'u'
                && ushort.TryParse(s.AsSpan(i + 2, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
            {
                var isHigh = code is >= 0xD800 and <= 0xDBFF;
                var isLow = code is >= 0xDC00 and <= 0xDFFF;

                if (isHigh)
                {
                    // 看后面是否紧跟一个低位代理转义
                    var paired = i + 11 < s.Length && s[i + 6] == '\\' && s[i + 7] == 'u'
                        && ushort.TryParse(s.AsSpan(i + 8, 4), System.Globalization.NumberStyles.HexNumber, null, out var next)
                        && next is >= 0xDC00 and <= 0xDFFF;

                    if (!paired)
                    {
                        sb.Append("\\ufffd");   // 孤立高位 → 替换
                        i += 5;
                        continue;
                    }
                }
                else if (isLow)
                {
                    // 低位前面不是高位 → 孤立
                    var prevPaired = i >= 6 && s[i - 6] == '\\' && s[i - 5] == 'u'
                        && ushort.TryParse(s.AsSpan(i - 4, 4), System.Globalization.NumberStyles.HexNumber, null, out var prev)
                        && prev is >= 0xD800 and <= 0xDBFF;

                    if (!prevPaired)
                    {
                        sb.Append("\\ufffd");
                        i += 5;
                        continue;
                    }
                }
            }

            sb.Append(s[i]);
        }

        return sb.ToString();
    }
}
