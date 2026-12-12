using System.Windows;
using System.Windows.Media;

namespace RailwayTour.App;

/// <summary>
/// 主题切换。
///
/// 实现要点：**不替换资源、只改画刷的 Color**。
/// 所有 XAML 都用 StaticResource 拿到的是同一个 SolidColorBrush 实例，
/// 而 SolidColorBrush 默认没有被 Freeze，所以改它的 Color 会让所有引用处
/// 立刻重绘。这样就不用把 121 处引用全改成 DynamicResource。
/// </summary>
public static class Theme
{
    public enum Mode { Dark, Light }

    public static Mode Current { get; private set; } = Mode.Dark;

    /// <summary>所有主题画刷的 key。XAML 里这些必须用 DynamicResource 引用。</summary>
    public static readonly string[] Keys =
    {
        "BgBrush", "PanelBrush", "CardBrush", "CardHighBrush", "OutlineBrush",
        "AccentBrush", "AccentDarkBrush", "OnAccentBrush",
        "TextBrush", "MutedBrush", "DangerBrush", "OkBrush",
        "LogBgBrush", "LogTextBrush"
    };

    /// <summary>色板：key → 深色/浅色两套值。</summary>
    private static readonly Dictionary<string, (string Dark, string Light)> Palette = new()
    {
        ["BgBrush"] = ("#121316", "#F5F5F7"),
        ["PanelBrush"] = ("#1B1C1F", "#FFFFFF"),
        ["CardBrush"] = ("#23252A", "#FFFFFF"),
        ["CardHighBrush"] = ("#2B2E33", "#ECECF1"),
        ["OutlineBrush"] = ("#3A3D43", "#C9C9D2"),
        ["AccentBrush"] = ("#A8C7FA", "#1B5FC4"),
        ["AccentDarkBrush"] = ("#7EA6F5", "#154A9B"),
        ["OnAccentBrush"] = ("#0A1B33", "#FFFFFF"),
        ["TextBrush"] = ("#F0EFF4", "#1A1B1F"),
        ["MutedBrush"] = ("#B0B4BC", "#5F6470"),
        ["DangerBrush"] = ("#FFB4AB", "#B3261E"),
        ["OkBrush"] = ("#8FD9A8", "#1E7B45"),
        ["LogBgBrush"] = ("#17191D", "#F0F0F4"),
        ["LogTextBrush"] = ("#C9CFDA", "#33363D")
    };

    /// <summary>切换主题；返回切换后的模式。</summary>
    public static Mode Toggle(Application app)
    {
        Current = Current == Mode.Dark ? Mode.Light : Mode.Dark;
        Apply(app);
        return Current;
    }

    /// <summary>
    /// 应用当前主题。
    ///
    /// XAML 里所有主题色都用 DynamicResource 引用，所以只要把 Resources 里
    /// 对应的条目换成新画刷，界面就会立刻重绘。
    /// （StaticResource 在加载时就把实例绑死了，换资源不会生效。）
    /// </summary>
    public static void Apply(Application app)
    {
        foreach (var (key, pair) in Palette)
        {
            var hex = Current == Mode.Dark ? pair.Dark : pair.Light;
            var color = (Color)ColorConverter.ConvertFromString(hex);
            app.Resources[key] = new SolidColorBrush(color);
        }
    }

    public static string Label => Current == Mode.Dark ? "☀️ 亮色" : "🌙 暗色";
}
