using System.Drawing;
using System.Drawing.Imaging;
using RailwayTour.Core.Replay;
using Xunit;

namespace RailwayTour.Tests;

/// <summary>
/// 多窗口拼接。
///
/// 需求：多个 AI（有时还有玩家）各开一个窗口，
/// 回放要拼成一个视频，不能一个窗口一个视频（对不上时间）。
/// 窗口过多时只保留 1 份地图（所有窗口的地图是一样的，重复没意义）。
/// </summary>
public class VideoCollageTests
{
    /// <summary>造一张纯色测试图，模拟某个窗口的一帧。</summary>
    private static string MakeFrame(string dir, string name, Color color, int w = 400, int h = 300)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(color);
        bmp.Save(path, ImageFormat.Jpeg);
        return path;
    }

    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "railway-collage-" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public void TwoWindowsAreSideBySide()
    {
        var dir = TempDir();
        try
        {
            var a = new[] { MakeFrame(dir, "a0.jpg", Color.Red), MakeFrame(dir, "a1.jpg", Color.Red) };
            var b = new[] { MakeFrame(dir, "b0.jpg", Color.Blue), MakeFrame(dir, "b1.jpg", Color.Blue) };

            var outFile = Path.Combine(dir, "preview.jpg");
            VideoCollage.RenderPreview(
                new[] { new SlotFrames("AI", a), new SlotFrames("ai", b) },
                outFile, 800, 300);

            Assert.True(File.Exists(outFile));

            using var img = Image.FromFile(outFile);
            Assert.Equal(800, img.Width);
            Assert.Equal(300, img.Height);

            using var bmp = new Bitmap(img);
            // 左半是红、右半是蓝 → 说明确实是左右拼接，而不是叠在一起
            var left = bmp.GetPixel(200, 150);
            var right = bmp.GetPixel(600, 150);

            Assert.True(left.R > 150 && left.B < 100, $"左侧应为红，实际 {left}");
            Assert.True(right.B > 150 && right.R < 100, $"右侧应为蓝，实际 {right}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void TooManyWindowsKeepOnlyOneMap()
    {
        // 5 个窗口 > MaxSideBySide(3) → 左边 1 份完整地图，右边竖叠其余手牌条。
        // 判据：左侧中段是地图色，右侧被分成多条（不同颜色竖向排列）。
        var dir = TempDir();
        try
        {
            var slots = new List<SlotFrames>();
            var colors = new[] { Color.Red, Color.Lime, Color.Blue, Color.Yellow, Color.Magenta };
            for (var i = 0; i < 5; i++)
            {
                var frames = new[] { MakeFrame(dir, $"s{i}.jpg", colors[i], 400, 300) };
                slots.Add(new SlotFrames($"AI{i}", frames));
            }

            var outFile = Path.Combine(dir, "preview.jpg");
            VideoCollage.RenderPreview(slots, outFile, 1000, 500);

            Assert.True(File.Exists(outFile));

            using var bmp = new Bitmap(Image.FromFile(outFile));

            // 左边（地图区）应该是第一个窗口的红色
            var mapPixel = bmp.GetPixel(200, 250);
            Assert.True(mapPixel.R > 150 && mapPixel.B < 100, $"地图区应为红，实际 {mapPixel}");

            // 右边应该有多个不同颜色的横条（4 个窗口竖向叠放）
            var rightColors = new HashSet<string>();
            for (var y = 20; y < 480; y += 10)
            {
                var p = bmp.GetPixel(800, y);
                rightColors.Add($"{p.R},{p.G},{p.B}");
            }
            Assert.True(rightColors.Count >= 3, $"右侧应有多个不同色条，实际只有 {rightColors.Count} 种");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void MissingFramesReuseLastAvailable()
    {
        // 各窗口帧数会略有差异，短的窗口沿用最后一帧，不能让视频后半段变黑
        var dir = TempDir();
        try
        {
            var longSlot = new[]
            {
                MakeFrame(dir, "L0.jpg", Color.Red),
                MakeFrame(dir, "L1.jpg", Color.Red),
                MakeFrame(dir, "L2.jpg", Color.Red)
            };
            var shortSlot = new[] { MakeFrame(dir, "S0.jpg", Color.Blue) };

            var outFile = Path.Combine(dir, "preview.jpg");
            VideoCollage.RenderPreview(
                new[] { new SlotFrames("long", longSlot), new SlotFrames("short", shortSlot) },
                outFile, 600, 200, index: 2);   // 第 2 帧，短的只有 1 帧

            using var bmp = new Bitmap(Image.FromFile(outFile));
            var right = bmp.GetPixel(450, 100);
            Assert.True(right.B > 150, $"短窗口应沿用最后一帧（蓝），实际 {right}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SuggestedSizeAvoidsLetterbox()
    {
        // 固定 960x600 会让 1085x782 的窗口缩在中间、上下留大片黑边。
        // 画布高度应该按画面比例算出来，铺满。
        var dir = TempDir();
        try
        {
            var frames = new[] { MakeFrame(dir, "f.jpg", Color.Red, 1085, 782) };
            var slots = new[] { new SlotFrames("AI1", frames), new SlotFrames("AI2", frames) };

            var (w, h) = VideoCollage.SuggestSize(slots, 1600);

            Assert.Equal(1600, w);
            // 两列各 800 宽，比例 1085:782 → 高约 577
            Assert.InRange(h, 550, 600);
            // 不能是 900 那种竖向画布（那就是黑边的来源）
            Assert.True(h < 700, $"高度不该超过 700，实际 {h}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SuggestedSizeScalesWithWindowCount()
    {
        var dir = TempDir();
        try
        {
            var frames = new[] { MakeFrame(dir, "f.jpg", Color.Red, 1000, 700) };
            var one = new[] { new SlotFrames("A", frames) };
            var three = new[]
            {
                new SlotFrames("A", frames),
                new SlotFrames("B", frames),
                new SlotFrames("C", frames)
            };

            var (_, h1) = VideoCollage.SuggestSize(one, 1200);
            var (_, h3) = VideoCollage.SuggestSize(three, 1200);

            // 单个窗口最宽 → 最高；三个并排每个更窄 → 更矮
            Assert.True(h1 > h3, $"单窗口 {h1} 应高于三窗口 {h3}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void EmptyInputReturnsNull()
    {
        var result = VideoCollage.Compose(
            Array.Empty<SlotFrames>(), Path.Combine(TempDir(), "x.mp4"), 800, 600, 1000);

        Assert.Null(result);
    }

    [Fact]
    public void SingleFrameIsNotEnoughForVideo()
    {
        var dir = TempDir();
        try
        {
            var one = new[] { MakeFrame(dir, "only.jpg", Color.Red) };
            var result = VideoCollage.Compose(
                new[] { new SlotFrames("AI", one) },
                Path.Combine(dir, "x.mp4"), 800, 600, 1000);

            Assert.Null(result);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
