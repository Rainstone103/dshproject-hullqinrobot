using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;

namespace RailwayTour.Core.Replay;

/// <summary>一个窗口的录屏帧（按顺序）。</summary>
public sealed record SlotFrames(string Name, IReadOnlyList<string> Frames);

/// <summary>
/// 多窗口拼接：把每个窗口的同一时刻画面拼到一张画布上，再编码成一个视频。
///
/// 为什么要拼：
///   一局里有多个 AI（有时还有玩家），各开一个浏览器窗口。
///   分别导出就是几个视频，要来回切着看，根本对不上「这一刻大家在干什么」。
///   拼成一个横向长条，谁在动一目了然。
///
/// 窗口太多怎么办（&gt; <see cref="MaxSideBySide"/>）：
///   再并排就每个只剩窄条，字都看不清了。而且所有窗口的**地图是完全一样的**，
///   重复 N 份纯属浪费。所以这时只保留 1 份地图（第一个窗口整页），
///   其余窗口只取底部手牌条，竖着叠在右边。
/// </summary>
[SupportedOSPlatform("windows")]
public static class VideoCollage
{
    /// <summary>超过这个数量就不全并排了，改成「1 份地图 + 手牌条」。</summary>
    public const int MaxSideBySide = 3;

    /// <summary>额外窗口只取底部这个比例（手牌区）。</summary>
    private const double HandStripRatio = 0.30;

    /// <summary>
    /// 按实际画面算出合适的画布尺寸。
    ///
    /// 固定用 960x600 会让窗口画面缩在中间、上下留大片黑边
    /// （窗口是 1085x782 的横向比例，硬塞进竖向画布只能 letterbox）。
    /// 这里按「并排后的列宽 / 画面宽高比」反推高度，铺满不留黑边。
    /// </summary>
    public static (int Width, int Height) SuggestSize(IReadOnlyList<SlotFrames> slots, int targetWidth)
    {
        var usable = slots.Where(s => s.Frames.Count > 0).ToList();
        if (usable.Count == 0) return (targetWidth, targetWidth * 9 / 16);

        // 取第一帧的真实宽高比
        var aspect = 16.0 / 9.0;
        try
        {
            var first = usable[0].Frames[0];
            var bytes = File.ReadAllBytes(first);
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms);
            if (img.Width > 0 && img.Height > 0) aspect = (double)img.Width / img.Height;
        }
        catch
        {
            // 读不到就用 16:9
        }

        var n = usable.Count;
        if (n <= MaxSideBySide)
        {
            var colW = targetWidth / n;
            var h = (int)Math.Round(colW / aspect);
            return (targetWidth, Math.Max(200, h));
        }

        // 多窗口模式：左边 58% 放地图，高度也按地图比例算
        var mapW = (int)(targetWidth * 0.58);
        var mapH = (int)Math.Round(mapW / aspect);
        return (targetWidth, Math.Max(300, mapH));
    }

    /// <summary>
    /// 把多个窗口的帧拼成一个视频。返回输出路径；帧不足时返回 null。
    /// </summary>
    public static string? Compose(
        IReadOnlyList<SlotFrames> slots,
        string outputPath,
        int width,
        int height,
        int holdMs)
    {
        var usable = slots.Where(s => s.Frames.Count > 0).ToList();
        if (usable.Count == 0) return null;

        var total = usable.Max(s => s.Frames.Count);
        if (total < 2) return null;

        // 高度按画面比例自适应，避免上下黑边
        var size = SuggestSize(usable, width);
        width = size.Width;
        height = size.Height;

        var temp = Path.Combine(Path.GetTempPath(), "railwaytour_collage_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);

        try
        {
            var frames = new List<VideoComposer.Frame>(total);
            for (var i = 0; i < total; i++)
            {
                var file = Path.Combine(temp, $"c{i:D5}.jpg");
                using (var canvas = RenderFrame(usable, i, width, height))
                {
                    canvas.Save(file, ImageFormat.Jpeg);
                }
                frames.Add(new VideoComposer.Frame(file, holdMs));
            }

            var composer = new VideoComposer();
            return composer.Compose(frames, outputPath, width, height);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { /* 临时目录清理失败无所谓 */ }
        }
    }

    /// <summary>
    /// 只渲染一帧拼接图（不编码视频），用于自检和测试。
    /// </summary>
    public static void RenderPreview(
        IReadOnlyList<SlotFrames> slots, string outputPath, int width, int height, int index = 0)
    {
        var usable = slots.Where(s => s.Frames.Count > 0).ToList();
        if (usable.Count == 0) return;

        using var bmp = RenderFrame(usable, index, width, height);
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        bmp.Save(outputPath, ImageFormat.Jpeg);
    }

    /// <summary>把第 index 帧的各窗口画面拼到一张画布上。</summary>
    private static Bitmap RenderFrame(IReadOnlyList<SlotFrames> slots, int index, int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(18, 19, 22));
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var n = slots.Count;

        if (n <= MaxSideBySide)
        {
            // 少量窗口：等宽并排
            var colW = width / n;
            for (var i = 0; i < n; i++)
            {
                using var img = Load(slots[i], index);
                if (img == null) continue;

                // 最后一列吃掉取整误差，避免右侧留黑边
                var x = i * colW;
                var w = i == n - 1 ? width - x : colW;
                DrawFill(g, img, new Rectangle(x, 0, w, height), slots[i].Name);
            }
        }
        else
        {
            // 窗口过多：左边 1 份完整地图，右边竖着叠其余窗口的手牌条
            var mapW = (int)(width * 0.58);

            using (var map = Load(slots[0], index))
            {
                if (map != null) DrawFill(g, map, new Rectangle(0, 0, mapW, height), slots[0].Name);
            }

            var others = n - 1;
            var stripH = height / others;
            for (var i = 1; i < n; i++)
            {
                using var img = Load(slots[i], index);
                if (img == null) continue;

                // 只取底部手牌区
                var srcH = Math.Max(1, (int)(img.Height * HandStripRatio));
                var src = new Rectangle(0, img.Height - srcH, img.Width, srcH);

                var y = (i - 1) * stripH;
                var h = i == n - 1 ? height - y : stripH;
                DrawCrop(g, img, src, new Rectangle(mapW, y, width - mapW, h), slots[i].Name);
            }
        }

        return bmp;
    }

    /// <summary>取第 index 帧；索引超出就沿用最后一帧（各窗口帧数会略有差异）。</summary>
    private static Bitmap? Load(SlotFrames slot, int index)
    {
        if (slot.Frames.Count == 0) return null;
        var path = slot.Frames[Math.Min(index, slot.Frames.Count - 1)];
        try
        {
            // 先读进内存再解码，避免文件句柄被占住
            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            using var src = Image.FromStream(ms);
            return new Bitmap(src);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>整图等比缩放并居中填入目标区域（不裁切）。</summary>
    private static void DrawFill(Graphics g, Bitmap img, Rectangle dest, string label)
    {
        var scale = Math.Min((double)dest.Width / img.Width, (double)dest.Height / img.Height);
        var w = Math.Max(1, (int)(img.Width * scale));
        var h = Math.Max(1, (int)(img.Height * scale));
        var x = dest.X + (dest.Width - w) / 2;
        var y = dest.Y + (dest.Height - h) / 2;

        g.DrawImage(img, new Rectangle(x, y, w, h));
        DrawLabel(g, label, new Rectangle(dest.X, dest.Y, dest.Width, 22));
        DrawBorder(g, dest);
    }

    /// <summary>按源矩形裁切后缩放进目标区域。</summary>
    private static void DrawCrop(Graphics g, Bitmap img, Rectangle src, Rectangle dest, string label)
    {
        g.DrawImage(img, dest, src, GraphicsUnit.Pixel);
        DrawLabel(g, label, new Rectangle(dest.X, dest.Y, dest.Width, 20));
        DrawBorder(g, dest);
    }

    private static void DrawLabel(Graphics g, string text, Rectangle area)
    {
        if (string.IsNullOrWhiteSpace(text) || area.Width < 40) return;
        using var font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var bg = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        using var fg = new SolidBrush(Color.FromArgb(240, 240, 245));

        var size = g.MeasureString(text, font);
        g.FillRectangle(bg, area.X, area.Y, Math.Min(area.Width, size.Width + 12), area.Height);
        g.DrawString(text, font, fg, area.X + 6, area.Y + 2);
    }

    private static void DrawBorder(Graphics g, Rectangle r)
    {
        using var pen = new Pen(Color.FromArgb(90, 160, 190, 255), 1f);
        g.DrawRectangle(pen, r.X, r.Y, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
    }
}
