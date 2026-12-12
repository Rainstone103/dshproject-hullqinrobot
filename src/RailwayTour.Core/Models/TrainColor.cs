namespace RailwayTour.Core.Models;

/// <summary>车卡颜色（与 hullqin 页面上的中文单字一致）。</summary>
public enum TrainColor
{
    Unknown = 0,
    Purple,  // 紫
    White,   // 白
    Blue,    // 蓝
    Yellow,  // 黄
    Orange,  // 橙
    Black,   // 黑
    Red,     // 红
    Green,   // 绿
    Locomotive // 火车头（万能）
}

public static class TrainColorExtensions
{
    private static readonly Dictionary<TrainColor, string> ToCn = new()
    {
        [TrainColor.Purple] = "紫",
        [TrainColor.White] = "白",
        [TrainColor.Blue] = "蓝",
        [TrainColor.Yellow] = "黄",
        [TrainColor.Orange] = "橙",
        [TrainColor.Black] = "黑",
        [TrainColor.Red] = "红",
        [TrainColor.Green] = "绿",
        [TrainColor.Locomotive] = "火车头",
    };

    private static readonly Dictionary<string, TrainColor> FromCn = new()
    {
        ["紫"] = TrainColor.Purple,
        ["白"] = TrainColor.White,
        ["蓝"] = TrainColor.Blue,
        ["黄"] = TrainColor.Yellow,
        ["橙"] = TrainColor.Orange,
        ["黑"] = TrainColor.Black,
        ["红"] = TrainColor.Red,
        ["绿"] = TrainColor.Green,
        ["火车头"] = TrainColor.Locomotive,
        ["彩虹"] = TrainColor.Locomotive,
        ["locomotive"] = TrainColor.Locomotive,
        ["wild"] = TrainColor.Locomotive,
        ["purple"] = TrainColor.Purple,
        ["white"] = TrainColor.White,
        ["blue"] = TrainColor.Blue,
        ["yellow"] = TrainColor.Yellow,
        ["orange"] = TrainColor.Orange,
        ["black"] = TrainColor.Black,
        ["red"] = TrainColor.Red,
        ["green"] = TrainColor.Green,
    };

    public static string ToChinese(this TrainColor c) => ToCn.TryGetValue(c, out var s) ? s : "?";

    public static TrainColor ParseColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return TrainColor.Unknown;
        var t = text.Trim();
        if (FromCn.TryGetValue(t, out var c)) return c;
        foreach (var kv in FromCn)
        {
            if (t.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        }
        return TrainColor.Unknown;
    }

    public static bool IsColored(this TrainColor c) => c is >= TrainColor.Purple and <= TrainColor.Green;
}
