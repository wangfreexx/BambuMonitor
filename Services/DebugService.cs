using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BambuMonitor.Services;

public static class DebugService
{
#if DEBUG
    private static bool _consoleAllocated = false;
    private static readonly object Lock = new();
#endif

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    /// <summary>
    /// 在 Debug 模式下分配控制台窗口，用于输出调试信息
    /// </summary>
    public static void InitializeConsole()
    {
#if DEBUG
        lock (Lock)
        {
            if (!_consoleAllocated && GetConsoleWindow() == IntPtr.Zero)
            {
                AllocConsole();
                _consoleAllocated = true;
                Console.OutputEncoding = System.Text.Encoding.UTF8;
                Console.WriteLine("═══════════════════════════════════════════");
                Console.WriteLine("  拓竹打印机监控 - 调试控制台");
                Console.WriteLine("═══════════════════════════════════════════");
                Console.WriteLine();
            }
        }
#endif
    }

    /// <summary>
    /// 输出调试信息（仅在 DEBUG 模式下输出到控制台）
    /// </summary>
    [Conditional("DEBUG")]
    public static void Log(string message)
    {
#if DEBUG
        var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
        Console.WriteLine($"[{timestamp}] {message}");
#endif
    }

    /// <summary>
    /// 输出带标签的调试信息
    /// </summary>
    [Conditional("DEBUG")]
    public static void Log(string tag, string message)
    {
#if DEBUG
        Log($"[{tag}] {message}");
#endif
    }

    /// <summary>
    /// 输出错误信息
    /// </summary>
    [Conditional("DEBUG")]
    public static void LogError(string tag, string message)
    {
#if DEBUG
        var oldColor = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Red;
        Log($"[{tag}] 错误: {message}");
        Console.ForegroundColor = oldColor;
#endif
    }

    /// <summary>
    /// 输出成功信息
    /// </summary>
    [Conditional("DEBUG")]
    public static void LogSuccess(string tag, string message)
    {
#if DEBUG
        var oldColor = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Green;
        Log($"[{tag}] 成功: {message}");
        Console.ForegroundColor = oldColor;
#endif
    }

    /// <summary>
    /// 输出警告信息
    /// </summary>
    [Conditional("DEBUG")]
    public static void LogWarning(string tag, string message)
    {
#if DEBUG
        var oldColor = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Yellow;
        Log($"[{tag}] 警告: {message}");
        Console.ForegroundColor = oldColor;
#endif
    }

    /// <summary>
    /// 输出 JSON 内容（自动格式化）
    /// </summary>
    [Conditional("DEBUG")]
    public static void LogJson(string tag, string json)
    {
#if DEBUG
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(json);
            var formatted = System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            Log($"[{tag}] JSON 内容:");
            foreach (var line in formatted.Split('\n'))
            {
                Console.WriteLine($"    {line}");
            }
        }
        catch
        {
            // 解析失败时也不能把原始报文打出来，里面可能含 token / 密码
            Log($"[{tag}] 原始内容: {RedactJson(json)}");
        }
#endif
    }

    /// <summary>
    /// 输出 JSON，但自动把敏感字段的值替换为 ***。
    /// 登录请求（密码/验证码）、登录响应（accessToken）等一律走这个方法。
    /// </summary>
    [Conditional("DEBUG")]
    public static void LogJsonSafe(string tag, string json)
    {
#if DEBUG
        LogJson(tag, RedactJson(json));
#endif
    }

    /// <summary>
    /// 普通日志里展示凭据/账号时使用的掩码，例如 ab***yz (长度 24)
    /// </summary>
    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "(空)";
        if (value.Length <= 4) return new string('*', value.Length);
        return $"{value[..2]}***{value[^2..]} (长度 {value.Length})";
    }

    private static readonly Regex SensitiveJsonValue = new(
        "\"(?<key>password|passwd|pwd|code|accessToken|access_token|refreshToken|token|tfaKey|tfa_key|access_code|authorization|phone|email|account)\"\\s*:\\s*\"(?:[^\"\\\\]|\\\\.)*\"",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string RedactJson(string json)
    {
        if (string.IsNullOrEmpty(json)) return json;
        try
        {
            return SensitiveJsonValue.Replace(json,
                m => $"\"{m.Groups["key"].Value}\": \"***\"");
        }
        catch
        {
            // 正则万一出问题，宁可什么都不输出，也不要泄漏原文
            return "(已隐藏：日志脱敏失败)";
        }
    }
}
