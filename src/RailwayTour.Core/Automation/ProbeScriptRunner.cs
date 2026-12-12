using System.IO;
using System.Reflection;

namespace RailwayTour.Core.Automation;

/// <summary>加载内嵌的 ProbeScript.js。</summary>
public static class ProbeScriptRunner
{
    private static string? _cached;

    public static string Script => _cached ??= Load();

    private static string Load()
    {
        var asm = typeof(ProbeScriptRunner).Assembly;
        var name = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("ProbeScript.js", StringComparison.OrdinalIgnoreCase));

        if (name != null)
        {
            using var stream = asm.GetManifestResourceStream(name);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }

        // 回退：磁盘上的文件（开发期）
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Automation", "ProbeScript.js"),
            Path.Combine(AppContext.BaseDirectory, "ProbeScript.js")
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) return File.ReadAllText(c);
        }

        throw new InvalidOperationException("找不到 ProbeScript.js 资源");
    }
}
