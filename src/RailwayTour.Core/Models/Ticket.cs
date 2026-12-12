namespace RailwayTour.Core.Models;

public sealed class Ticket
{
    public required int Id { get; init; }
    public required string CityA { get; init; }
    public required string CityB { get; init; }
    public required int Points { get; init; }
    public required string RawText { get; init; }
    public bool Selected { get; set; }

    public override string ToString() => $"{CityA}↔{CityB}({Points}分)";

    public static Ticket? Parse(string dataTestId, string text, bool selected)
    {
        // data-testid="tlhy-ticket-7"，text 形如 "丹佛 ↔ 埃尔帕索 4 分"
        var idText = dataTestId.Replace("tlhy-ticket-", string.Empty).Trim();
        if (!int.TryParse(idText, out var id)) return null;

        var flat = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        var parts = flat.Split('↔');
        if (parts.Length != 2) return null;

        var a = parts[0].Trim();
        var rest = parts[1].Trim();
        var m = System.Text.RegularExpressions.Regex.Match(rest, @"^(?<b>.+?)\s*(?<p>\d+)\s*分$");
        if (!m.Success) return null;

        return new Ticket
        {
            Id = id,
            CityA = a,
            CityB = m.Groups["b"].Value.Trim(),
            Points = int.Parse(m.Groups["p"].Value),
            RawText = flat.Trim(),
            Selected = selected
        };
    }
}
