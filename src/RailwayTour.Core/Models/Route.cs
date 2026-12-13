using System.Text.RegularExpressions;

namespace RailwayTour.Core.Models;

/// <summary>棋盘上的一条铁路（城市对 + 节数 + 颜色）。</summary>
public sealed class Route
{
    public required int Id { get; init; }
    public required string CityA { get; init; }
    public required string CityB { get; init; }
    public required int Length { get; init; }
    public required TrainColor Color { get; init; }
    /// <summary>页面上的 aria-label，原样保留便于日志与回放。</summary>
    public required string RawLabel { get; init; }
    /// <summary>同名城市对存在双线路时，用于区分（0/1）。</summary>
    public int ParallelIndex { get; init; }

    /// <summary>
    /// 这对城市之间一共有几条平行路线（1 或 2）。
    ///
    /// 美版有「双线」设计：同一对城市有两条并行的路，两人局只能用其中一条，
    /// 三四人局可以两条都修。模型不知道这个就会以为「这条路没了 = 走不通」。
    /// </summary>
    public int ParallelCount { get; set; } = 1;

    /// <summary>
    /// 这条路是谁修的：0 表示没修，1/2/... 是玩家编号（从 aria-label 的「玩家N已修建」读出来）。
    /// </summary>
    public int OwnerSeat { get; set; }

    public int Points => Length switch
    {
        1 => 1,
        2 => 2,
        3 => 4,
        4 => 7,
        5 => 10,
        6 => 15,
        _ => 0
    };

    public bool IsGray => Color == TrainColor.Unknown;

    public override string ToString() => $"{CityA}-{CityB}({Length}节{(IsGray ? "灰" : Color.ToChinese())})";

    private static readonly Regex RoutePattern = new(
        @"^(?<a>[^—\-]+)[—\-](?<b>[^，,]+)[，,]\s*(?<n>\d+)\s*节\s*(?<c>.+)$",
        RegexOptions.Compiled);

    /// <summary>从 aria-label 解析，如 “亚特兰大—迈阿密，5节蓝”。</summary>
    public static Route? Parse(string label, int id, int parallelIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var m = RoutePattern.Match(label.Trim());
        if (!m.Success) return null;

        var colorText = m.Groups["c"].Value.Trim();
        // “任意同色” / “任意颜色” → 灰路
        var color = colorText.Contains("任意", StringComparison.Ordinal)
            ? TrainColor.Unknown
            : TrainColorExtensions.ParseColor(colorText);

        return new Route
        {
            Id = id,
            CityA = m.Groups["a"].Value.Trim(),
            CityB = m.Groups["b"].Value.Trim(),
            Length = int.Parse(m.Groups["n"].Value),
            Color = color,
            RawLabel = label.Trim(),
            ParallelIndex = parallelIndex
        };
    }
}
