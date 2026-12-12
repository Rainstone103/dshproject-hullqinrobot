using System.Reflection;

namespace RailwayTour.Core.Automation;

/// <summary>加载嵌入的牛头王探测脚本。</summary>
public static class NimmtProbe
{
    private static string? _cached;

    public static string ProbeScript => _cached ??= Load();

    private static string Load()
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("NimmtProbe.js", StringComparison.OrdinalIgnoreCase));

        if (name == null) return Fallback;

        using var s = asm.GetManifestResourceStream(name);
        if (s == null) return Fallback;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>资源没嵌进去时的兜底，避免整局直接崩。</summary>
    private const string Fallback =
        "JSON.stringify({game:'ntw',phase:'Unknown',statusText:'探测脚本缺失',hand:[],rows:[],seats:[]});";
}
