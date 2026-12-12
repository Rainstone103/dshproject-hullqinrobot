using System.Runtime.Versioning;
using System.Diagnostics;

namespace RailwayTour.Core.Replay;

/// <summary>
/// 连续录屏：按固定间隔抓画面，停止时合成 mp4。
///
/// 为什么不再用「每步一张图」：
///   一步一张只能看到「决策后的瞬间」，看不到出牌动画、看不到别人怎么动，
///   回放出来像幻灯片。连续录屏才是真正的「录像」，节奏和当时一致。
///
/// 帧率默认 1 fps（一局牛头王 5～10 分钟约 300～600 帧，mp4 几 MB），
/// 够看清每一步，也不至于把磁盘写爆。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScreenRecorder : IDisposable
{
    private readonly Func<CancellationToken, Task<byte[]?>> _capture;
    private readonly string _frameDir;
    private readonly int _intervalMs;
    private readonly int _maxFrames;
    private readonly int _jpegQuality;

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private int _frameCount;
    private bool _disposed;

    /// <summary>已录制的帧数。</summary>
    public int FrameCount => _frameCount;

    /// <summary>是否正在录制。</summary>
    public bool IsRecording => _loop is { IsCompleted: false };

    /// <summary>帧文件所在目录。</summary>
    public string FrameDirectory => _frameDir;

    public ScreenRecorder(
        Func<CancellationToken, Task<byte[]?>> capture,
        string frameDir,
        int intervalMs = 1000,
        int maxFrames = 3600,
        int jpegQuality = 70)
    {
        _capture = capture;
        _frameDir = frameDir;
        _intervalMs = Math.Max(200, intervalMs);
        _maxFrames = Math.Max(1, maxFrames);
        _jpegQuality = Math.Clamp(jpegQuality, 30, 95);
    }

    /// <summary>开始录制（幂等）。</summary>
    public void Start()
    {
        if (IsRecording || _disposed) return;

        Directory.CreateDirectory(_frameDir);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => LoopAsync(token), token);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _frameCount < _maxFrames)
        {
            try
            {
                var png = await _capture(ct);
                if (png is { Length: > 0 })
                {
                    // 存 JPEG 而不是 PNG：同一画面 PNG 约 1MB、JPEG(70) 约 100KB，
                    // 一局几百帧能差出一个数量级。视频最终要重新编码，画质损失可接受。
                    var jpg = ToJpeg(png, _jpegQuality);
                    var file = Path.Combine(_frameDir, $"frame-{_frameCount:D5}.jpg");
                    await File.WriteAllBytesAsync(file, jpg ?? png, ct);
                    _frameCount++;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 单帧抓失败（页面在跳转等）跳过，不中断录制
            }

            try
            {
                await Task.Delay(_intervalMs, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>把 PNG 字节转成 JPEG（体积小一个数量级）。失败返回 null。</summary>
    private static byte[]? ToJpeg(byte[] png, int quality)
    {
        try
        {
            using var input = new MemoryStream(png);
            using var bmp = new System.Drawing.Bitmap(input);
            using var output = new MemoryStream();

            var codec = System.Drawing.Imaging.ImageCodecInfo
                .GetImageEncoders()
                .FirstOrDefault(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);

            if (codec != null)
            {
                using var pars = new System.Drawing.Imaging.EncoderParameters(1);
                pars.Param[0] = new System.Drawing.Imaging.EncoderParameter(
                    System.Drawing.Imaging.Encoder.Quality, (long)quality);
                bmp.Save(output, codec, pars);
            }
            else
            {
                bmp.Save(output, System.Drawing.Imaging.ImageFormat.Jpeg);
            }

            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>停止录制，返回所有帧（按顺序）。</summary>
    public async Task<IReadOnlyList<string>> StopAsync()
    {
        if (_cts != null)
        {
            await _cts.CancelAsync();
            if (_loop != null)
            {
                try { await _loop; } catch { /* 取消正常 */ }
            }
            _cts.Dispose();
            _cts = null;
            _loop = null;
        }

        if (!Directory.Exists(_frameDir)) return Array.Empty<string>();

        // 兼容旧的 png 帧名
        return Directory.GetFiles(_frameDir, "frame-*.*")
            .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 停止录制并合成视频。返回视频路径（帧太少时返回 null）。
    /// </summary>
    public async Task<string?> StopAndComposeAsync(
        string outputPath, int width, int height, int holdMs = 1000)
    {
        var frames = await StopAsync();
        if (frames.Count < 2) return null;

        var list = frames
            .Select(f => new VideoComposer.Frame(f, holdMs))
            .ToList();

        return await Task.Run(() =>
        {
            var composer = new VideoComposer();
            return composer.Compose(list, outputPath, width, height);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
