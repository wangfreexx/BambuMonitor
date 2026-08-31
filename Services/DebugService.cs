using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BambuMonitor.Services;

public static class DebugService
{
    private static bool _consoleAllocated = false;
    private static readonly object Lock = new();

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
        Log($"[{tag}] ❌ {message}");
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
        Log($"[{tag}] ✅ {message}");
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
        Log($"[{tag}] ⚠️ {message}");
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
            Log($"[{tag}] 原始内容: {json}");
        }
#endif
    }
}
