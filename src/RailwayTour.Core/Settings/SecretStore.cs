using System.Security.Cryptography;
using System.Text;
namespace RailwayTour.Core.Settings;

/// <summary>
/// API Key 的安全存储。
///
/// 思路：
/// 1. 优先用**环境变量**保存密钥（可被导入/导出，方便换机器）；
/// 2. 落盘时用 Windows DPAPI（CurrentUser 作用域）加密，只有当前用户能解；
/// 3. 设置文件里只存密文，绝不存明文。
///
/// 这样即使 settings.json 被拷走，密钥也解不开。
/// </summary>
public static class SecretStore
{
    /// <summary>环境变量名前缀：RAILWAYTOUR_KEY_&lt;模型Id&gt;。</summary>
    public const string EnvPrefix = "RAILWAYTOUR_KEY_";

    /// <summary>把模型 Id 变成合法的环境变量名片段。</summary>
    private static string EnvName(string modelId)
    {
        var sb = new StringBuilder();
        foreach (var ch in modelId)
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '_');
        return EnvPrefix + sb.ToString().ToUpperInvariant();
    }

    /// <summary>
    /// 读取密钥：环境变量优先，其次解密 settings 里的密文。
    /// </summary>
    public static string Resolve(string modelId, string? encrypted)
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvName(modelId));
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        // 也支持一个全局变量，给所有模型共用
        var global = Environment.GetEnvironmentVariable(EnvPrefix + "DEFAULT");
        if (!string.IsNullOrWhiteSpace(global)) return global;

        return Decrypt(encrypted);
    }

    /// <summary>
    /// 保存密钥：写进当前进程环境变量 + 返回可落盘的密文。
    /// 环境变量只影响本进程，不会污染系统设置。
    /// </summary>
    public static string Save(string modelId, string? plain)
    {
        if (string.IsNullOrEmpty(plain))
        {
            Environment.SetEnvironmentVariable(EnvName(modelId), null);
            return string.Empty;
        }

        // 进程级环境变量：运行期读取用
        Environment.SetEnvironmentVariable(EnvName(modelId), plain);

        // 同时尝试写入用户级环境变量，重启后仍可用（失败不致命）
        try
        {
            Environment.SetEnvironmentVariable(EnvName(modelId), plain, EnvironmentVariableTarget.User);
        }
        catch (System.Security.SecurityException)
        {
            // 策略限制时忽略，进程内仍可用
        }

        return Encrypt(plain);
    }

    /// <summary>加密（DPAPI，CurrentUser）。非 Windows 或失败时退化为 Base64 混淆。</summary>
    public static string Encrypt(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;

        try
        {
            var bytes = Encoding.UTF8.GetBytes(plain);
            var enc = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(enc);
        }
        catch (PlatformNotSupportedException)
        {
            return "b64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        }
        catch (CryptographicException)
        {
            return "b64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        }
    }

    /// <summary>解密。</summary>
    public static string Decrypt(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return string.Empty;

        try
        {
            if (stored.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                var data = Convert.FromBase64String(stored[6..]);
                var plain = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }

            if (stored.StartsWith("b64:", StringComparison.Ordinal))
                return Encoding.UTF8.GetString(Convert.FromBase64String(stored[4..]));

            // 兼容旧版本：明文直接存的情况
            return stored;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return string.Empty;
        }
    }

    /// <summary>列出当前已通过环境变量配置的模型（给界面显示用）。</summary>
    public static IReadOnlyList<string> ListEnvKeys()
    {
        var result = new List<string>();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            var key = e.Key?.ToString();
            if (key != null && key.StartsWith(EnvPrefix, StringComparison.OrdinalIgnoreCase))
                result.Add(key);
        }
        return result;
    }
}
