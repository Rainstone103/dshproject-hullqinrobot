namespace RailwayTour.Core.Automation;

/// <summary>
/// 卡坦岛探测脚本的加载入口。
/// 脚本正文放在 CatanProbe.js，作为嵌入资源编译进来。
/// </summary>
public static class CatanProbe
{
    private static string? _cached;

    /// <summary>探测脚本正文。</summary>
    public static string ProbeScript => _cached ??= Load();

    private static string Load()
    {
        var asm = typeof(CatanProbe).Assembly;
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("CatanProbe.js", StringComparison.OrdinalIgnoreCase));

        if (name == null)
        {
            // 兜底：脚本缺失时返回一个最小实现，至少不会崩
            return "(function(){ return JSON.stringify({ phase:'Unknown', url:location.href }); })()";
        }

        using var stream = asm.GetManifestResourceStream(name);
        if (stream == null) return "(function(){ return JSON.stringify({ phase:'Unknown' }); })()";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
