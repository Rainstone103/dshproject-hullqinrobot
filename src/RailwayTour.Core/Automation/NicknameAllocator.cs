using System.Text;

namespace RailwayTour.Core.Automation;

/// <summary>
/// 昵称分配：页面限制 1 个汉字 / 1 个表情 / 2 个英文字符。
/// 规则：1 个 AI 叫 AI；2 个叫 AI 和 ai；3 个及以上叫 A1、A2、A3…
/// </summary>
public static class NicknameAllocator
{
    public static string ForIndex(int index, int total)
    {
        if (index < 0) index = 0;
        if (total <= 1) return "AI";
        if (total == 2) return index == 0 ? "AI" : "ai";
        // 3 个及以上：A1、A2、A3…（都是 2 个字符，符合限制）
        return "A" + (index + 1);
    }

    /// <summary>校验是否符合页面的 1 汉字 / 1 表情 / 2 英文 规则。</summary>
    public static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return false;

        var runes = trimmed.EnumerateRunes().ToList();
        if (runes.Count == 1)
        {
            var r = runes[0];
            // 单个汉字或单个表情都行
            return Rune.IsLetterOrDigit(r) || r.Value > 0x2000;
        }
        if (runes.Count == 2)
            return runes.All(r => r.Value < 0x80 && (char.IsLetterOrDigit((char)r.Value)));
        return false;
    }

    /// <summary>把任意输入压成合法昵称。</summary>
    public static string Sanitize(string? name, string fallback = "AI")
    {
        if (string.IsNullOrWhiteSpace(name)) return fallback;
        var trimmed = name.Trim();
        if (IsValid(trimmed)) return trimmed;

        var runes = trimmed.EnumerateRunes().ToList();
        if (runes.Count == 1) return trimmed;
        // 取前两个 ASCII 字符，否则取第一个字符
        var ascii = new string(trimmed.Where(c => c < 128).Take(2).ToArray());
        if (ascii.Length == 2) return ascii;
        if (ascii.Length == 1) return ascii + "1";
        return runes[0].ToString();
    }
}
