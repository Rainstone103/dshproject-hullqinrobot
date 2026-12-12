using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using System.Text;

namespace RailwayTour.Core.Replay;

/// <summary>
/// 把一系列 PNG 快照合成「每步停留 1 秒」的无声视频。
/// 优先 ffmpeg（H.264 mp4）；没有 ffmpeg 时用 Windows Media Foundation（系统自带，同样输出 mp4）。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VideoComposer
{
    public sealed record Frame(string PngPath, int HoldMs);

    /// <summary>最近一次合成用的后端，便于界面显示。</summary>
    public string LastBackend { get; private set; } = "未知";

    /// <summary>合成视频。返回输出文件路径。</summary>
    public string Compose(IReadOnlyList<Frame> frames, string outputPath, int width, int height, int fps = 10)
    {
        if (frames.Count == 0) throw new InvalidOperationException("没有可用的快照帧");

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var ffmpeg = FindFfmpeg();
        if (ffmpeg != null)
        {
            try
            {
                ComposeWithFfmpeg(ffmpeg, frames, outputPath, width, height, fps);
                LastBackend = "ffmpeg";
                return outputPath;
            }
            catch (Exception)
            {
                // 落到 Media Foundation
            }
        }

        ComposeWithMediaFoundation(frames, outputPath).GetAwaiter().GetResult();
        LastBackend = "Windows Media Foundation";
        return outputPath;
    }

    // ---------------------------------------------------------------- ffmpeg

    public static string? FindFfmpeg()
    {
        var dirs = new List<string> { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "tools") };
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        dirs.AddRange(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            foreach (var n in new[] { "ffmpeg.exe", "ffmpeg" })
            {
                try
                {
                    var full = Path.Combine(d.Trim(), n);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException) { }
            }
        }

        foreach (var guess in new[]
                 {
                     @"C:\ffmpeg\bin\ffmpeg.exe",
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin", "ffmpeg.exe")
                 })
        {
            if (File.Exists(guess)) return guess;
        }

        return null;
    }

    private static void ComposeWithFfmpeg(string ffmpeg, IReadOnlyList<Frame> frames, string outputPath, int width, int height, int fps)
    {
        var listPath = Path.Combine(Path.GetTempPath(), "railwaytour_concat_" + Guid.NewGuid().ToString("N") + ".txt");
        var sb = new StringBuilder();
        foreach (var f in frames)
        {
            var secs = Math.Max(0.2, f.HoldMs / 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            sb.AppendLine($"file '{f.PngPath.Replace("\\", "/").Replace("'", @"'\''")}'");
            sb.AppendLine($"duration {secs}");
        }
        sb.AppendLine($"file '{frames[^1].PngPath.Replace("\\", "/").Replace("'", @"'\''")}'");
        File.WriteAllText(listPath, sb.ToString());

        var vf = $"scale={width}:{height}:force_original_aspect_ratio=decrease," +
                 $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=0x283246,fps={fps},format=yuv420p";
        var args = $"-y -f concat -safe 0 -i \"{listPath}\" -vf \"{vf}\" -c:v libx264 -pix_fmt yuv420p -an \"{outputPath}\"";

        var psi = new ProcessStartInfo(ffmpeg, args)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 ffmpeg");
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(TimeSpan.FromMinutes(10));
        try { File.Delete(listPath); } catch (IOException) { }

        if (proc.ExitCode != 0 || !File.Exists(outputPath))
            throw new InvalidOperationException("ffmpeg 失败: " + stderr);
    }

    // ------------------------------------------------ Windows Media Foundation

    /// <summary>
    /// 用 WinRT MediaComposition 渲染。注意：每个 MediaClip 必须绑定自己的 StorageFile，
    /// 复用同一个 StorageFile 会抛 “Element is already in use”。
    /// </summary>
    private static async Task ComposeWithMediaFoundation(IReadOnlyList<Frame> frames, string outputPath)
    {
        var full = Path.GetFullPath(outputPath);
        var folderPath = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(folderPath);

        // 先把每帧复制成独立文件，避免同一个 StorageFile 被多个 MediaClip 引用
        var staging = Path.Combine(Path.GetTempPath(), "railwaytour_frames_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            var composition = new Windows.Media.Editing.MediaComposition();
            var index = 0;
            foreach (var f in frames)
            {
                var copy = Path.Combine(staging, $"f{index++:D5}.png");
                File.Copy(f.PngPath, copy, true);

                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(copy);
                var clip = await Windows.Media.Editing.MediaClip
                    .CreateFromImageFileAsync(file, TimeSpan.FromMilliseconds(Math.Max(200, f.HoldMs)));
                composition.Clips.Add(clip);
            }

            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folderPath);
            var outFile = await folder.CreateFileAsync(
                Path.GetFileName(full),
                Windows.Storage.CreationCollisionOption.ReplaceExisting);

            // 必须显式给编码参数，否则 RenderToFileAsync 用默认高码率，
            // 一分钟的录屏能到 70MB+（实测 47 帧 52MB）。
            // 这里按「画面尺寸 + 2Mbps」编码，文字类画面足够清晰，体积降一个数量级。
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(
                Windows.Media.MediaProperties.VideoEncodingQuality.HD720p);

            if (profile.Video != null)
            {
                profile.Video.Bitrate = 2_000_000;   // 2 Mbps
                profile.Video.FrameRate.Numerator = 10;
                profile.Video.FrameRate.Denominator = 1;
            }

            var result = await composition.RenderToFileAsync(outFile, Windows.Media.Editing.MediaTrimmingPreference.Fast, profile);
            if (!File.Exists(full))
                throw new InvalidOperationException($"MediaComposition 渲染失败: {result}");
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------------------- 缩放

    public static Bitmap LoadScaled(string path, int width, int height)
    {
        using var src = Image.FromFile(path);
        var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(0x28, 0x32, 0x46));
        var scale = Math.Min((float)width / src.Width, (float)height / src.Height);
        var w = Math.Max(1, (int)(src.Width * scale));
        var h = Math.Max(1, (int)(src.Height * scale));
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(src, (width - w) / 2, (height - h) / 2, w, h);
        return bmp;
    }
}
