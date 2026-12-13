using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 特殊屏幕比适配。
///
/// 用户反馈：一台 2880x1920 @200% 的电脑上界面放不下。
///
/// 关键换算：WPF 的 Width/Height 是 DIP（设备无关像素），
/// 已经包含了 DPI 缩放，所以 2880x1920 物理像素在 200% 下
/// 逻辑工作区只有约 1440x960。
///
/// 旧代码写死 Height=960 Width=1500：
///   · 宽度 1500 &gt; 1440 → 窗口横向超出屏幕
///   · 用户必须拖窗口才能看到右边的「开始游戏」按钮
/// 这正是「未适配特殊屏幕比」。
/// </summary>
public class ScreenFitTests
{
    /// <summary>复刻 MainWindow.FitToScreen 的计算。</summary>
    private static (double w, double h) Fit(double workW, double workH,
                                           double designW = 1500, double designH = 960,
                                           double maxRatio = 0.92,
                                           double minW = 900, double minH = 600)
    {
        if (workW <= 0 || workH <= 0) return (designW, designH);

        var w = Math.Min(designW, workW * maxRatio);
        var h = Math.Min(designH, workH * maxRatio);

        return (Math.Max(w, minW), Math.Max(h, minH));
    }

    [Fact]
    public void FitsIn2880x1920At200Percent()
    {
        // 2880x1920 物理 @200% → 1440x960 逻辑（任务栏约 48 逻辑高）
        var (w, h) = Fit(1440, 912);

        Assert.True(w <= 1440, $"宽度 {w} 超出工作区 1440");
        Assert.True(h <= 912, $"高度 {h} 超出工作区 912");
        Assert.Equal(1324.8, w, 1);
        Assert.Equal(839.04, h, 1);
    }

    [Fact]
    public void FitsIn4KAt200Percent()
    {
        // 3840x2160 物理 @200% → 1920x1080 逻辑（任务栏约 48 逻辑高）
        var (w, h) = Fit(1920, 1032);

        Assert.True(w <= 1920);
        Assert.True(h <= 1032);

        // 宽：1500 比 1920*0.92=1766 小 → 用设计宽度 1500
        Assert.Equal(1500, w, 1);
        // 高：1032*0.92=949.44 比设计高度 960 小 → 用 949.44
        Assert.Equal(949.44, h, 1);
    }

    [Fact]
    public void FitsIn1366x768At100Percent()
    {
        // 老笔记本常见分辨率
        var (w, h) = Fit(1366, 728);

        Assert.True(w <= 1366);
        Assert.True(h <= 728);
        Assert.Equal(1256.72, w, 1);
        Assert.Equal(669.76, h, 1);
    }

    [Fact]
    public void FitsIn2560x1600At150Percent()
    {
        // 2560x1600 @150% → 约 1706x1066 逻辑
        var (w, h) = Fit(1706, 1018);

        Assert.True(w <= 1706);
        Assert.True(h <= 1018);
    }

    [Fact]
    public void NeverBelowMinimumSize()
    {
        // 极小工作区（比如 800x600）也不能算出比 MinWidth/MinHeight 还小的窗口
        var (w, h) = Fit(800, 600);

        Assert.True(w >= 900, $"宽度 {w} 小于最小 900");
        Assert.True(h >= 600, $"高度 {h} 小于最小 600");
    }

    [Fact]
    public void HandlesZeroWorkArea()
    {
        // 某些远程桌面/无显示器环境会返回 0，不能崩，也不能把窗口设成 0
        var (w, h) = Fit(0, 0);

        Assert.Equal(1500, w, 1);
        Assert.Equal(960, h, 1);
    }

    [Fact]
    public void DesignSizeUsedWhenScreenIsLarge()
    {
        // 大屏不必撑满，用设计尺寸更好看
        var (w, h) = Fit(3840, 2000);

        Assert.Equal(1500, w, 1);
        Assert.Equal(960, h, 1);
    }

    [Fact]
    public void XamlNoLongerHardcodesWindowSize()
    {
        // 回归保护：XAML 里不能再出现写死的 Height/Width
        var xaml = File.ReadAllText(FindXaml());

        var windowTag = xaml[..xaml.IndexOf('>', StringComparison.Ordinal)];
        Assert.DoesNotContain("Height=\"960\"", windowTag);
        Assert.DoesNotContain("Width=\"1500\"", windowTag);
    }

    [Fact]
    public void XamlHasMinimumSize()
    {
        var xaml = File.ReadAllText(FindXaml());

        Assert.Contains("MinWidth=", xaml);
        Assert.Contains("MinHeight=", xaml);
    }

    [Fact]
    public void XamlColumnsAreAdaptive()
    {
        var xaml = File.ReadAllText(FindXaml());

        // 主页/设置/回放左栏都不能再是固定像素宽
        Assert.DoesNotContain("<ColumnDefinition Width=\"460\"/>", xaml);
        Assert.DoesNotContain("<ColumnDefinition Width=\"380\"/>", xaml);
        Assert.DoesNotContain("<ColumnDefinition Width=\"320\"/>", xaml);
    }

    private static string FindXaml()
    {
        // 优先用 csproj 复制到输出目录的那一份（不依赖源码树位置）
        var copied = Path.Combine(AppContext.BaseDirectory, "AppXaml", "MainWindow.xaml");
        if (File.Exists(copied)) return copied;

        // 兜底：从 cwd / 程序集位置向上找源码树
        var seeds = new List<string> { Directory.GetCurrentDirectory(), AppContext.BaseDirectory };
        foreach (var seed in seeds)
        {
            var dir = seed;
            for (var i = 0; i < 15 && dir != null; i++)
            {
                var candidate = Path.Combine(dir, "src", "RailwayTour.App", "MainWindow.xaml");
                if (File.Exists(candidate)) return candidate;
                dir = Path.GetDirectoryName(dir);
            }
        }

        throw new FileNotFoundException(
            $"找不到 MainWindow.xaml（找过 {copied}）");
    }
}
