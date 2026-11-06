using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using BambuMonitor.Models;

namespace BambuMonitor.Services;

/// <summary>
/// 本地配置读写。云端 token、局域网访问码属于敏感凭据，使用 Windows DPAPI
/// （CurrentUser 作用域）加密后落盘，只有当前 Windows 用户能解密。
/// 直接 P/Invoke crypt32.dll，不引入 NuGet 依赖；旧版明文 JSON 仍可读，读到后自动升级为密文。
/// </summary>
public static class ConfigService
{
    private const string EncryptedPrefix = "BMBENC1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BambuMonitor.Config.v1");
    private static readonly string AppDirectory = AppContext.BaseDirectory;
    private static readonly string TokenPath = Path.Combine(AppDirectory, "bambu_token.json");
    private static readonly string LanConfigPath = Path.Combine(AppDirectory, "bambu_lan_config.json");
    private static readonly string PrefsPath = Path.Combine(AppDirectory, "bambu_prefs.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static void SaveToken(AppConfig config) =>
        WriteSecure(TokenPath, JsonSerializer.Serialize(config, JsonOptions));

    public static AppConfig? LoadToken()
    {
        var (json, legacy) = ReadSecure(TokenPath);
        if (json == null) return null;
        try
        {
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            // 读到旧明文文件时立即覆写为密文，避免凭据继续以明文留在磁盘上
            if (legacy && config != null) WriteSecure(TokenPath, json);
            return config;
        }
        catch (Exception ex)
        {
            DebugService.LogError("CONFIG", $"解析云端配置失败: {ex.Message}");
            return null;
        }
    }

    public static void ClearToken() => DeleteSecure(TokenPath);

    public static void SaveLanConfig(LanConfig config) =>
        WriteSecure(LanConfigPath, JsonSerializer.Serialize(config, JsonOptions));

    public static LanConfig? LoadLanConfig()
    {
        var (json, legacy) = ReadSecure(LanConfigPath);
        if (json == null) return null;
        try
        {
            var config = JsonSerializer.Deserialize<LanConfig>(json, JsonOptions);
            if (legacy && config != null) WriteSecure(LanConfigPath, json);
            return config;
        }
        catch (Exception ex)
        {
            DebugService.LogError("CONFIG", $"解析局域网配置失败: {ex.Message}");
            return null;
        }
    }

    public static void ClearLanConfig() => DeleteSecure(LanConfigPath);

    // 偏好设置不含敏感信息，保持明文即可
    public static void SavePrefs(AppPrefs prefs)
    {
        try
        {
            File.WriteAllText(PrefsPath, JsonSerializer.Serialize(prefs, JsonOptions));
        }
        catch (Exception ex)
        {
            DebugService.LogError("CONFIG", $"保存偏好设置失败: {ex.Message}");
        }
    }

    public static AppPrefs? LoadPrefs()
    {
        if (!File.Exists(PrefsPath)) return null;
        try
        {
            return JsonSerializer.Deserialize<AppPrefs>(File.ReadAllText(PrefsPath), JsonOptions);
        }
        catch (Exception ex)
        {
            DebugService.LogError("CONFIG", $"解析偏好设置失败: {ex.Message}");
            return null;
        }
    }

    // 供 TLS 指纹库复用同一套加密容器
    internal static string? ReadSecureFile(string path) => ReadSecure(path).Text;

    internal static void WriteSecureFile(string path, string text) => WriteSecure(path, text);

    /// <summary>
    /// 返回解密后的文本，以及该文件是否为旧版明文（需要升级）
    /// </summary>
    private static (string? Text, bool Legacy) ReadSecure(string path)
    {
        if (!File.Exists(path)) return (null, false);
        try
        {
            var text = File.ReadAllText(path);
            if (!text.StartsWith(EncryptedPrefix, StringComparison.Ordinal))
                return (text, true);

            var cipher = Convert.FromBase64String(text[EncryptedPrefix.Length..]);
            return (Encoding.UTF8.GetString(DpapiUnprotect(cipher)), false);
        }
        catch (Exception ex)
        {
            // 解密失败通常意味着换了 Windows 用户/机器，此时要求重新登录而不是回退明文
            DebugService.LogError("CONFIG", $"读取配置失败（可能需要重新登录）: {ex.Message}");
            return (null, false);
        }
    }

    private static void WriteSecure(string path, string text)
    {
        try
        {
            var cipher = DpapiProtect(Encoding.UTF8.GetBytes(text));
            File.WriteAllText(path, EncryptedPrefix + Convert.ToBase64String(cipher));
        }
        catch (Exception ex)
        {
            // 宁可不保存，也绝不降级为明文写入
            DebugService.LogError("CONFIG", $"保存配置失败: {ex.Message}");
        }
    }

    private static void DeleteSecure(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            DebugService.LogError("CONFIG", $"删除配置文件失败: {ex.Message}");
        }
    }

    #region Windows DPAPI

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn, string szDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn, IntPtr ppszDataDescr, ref DataBlob pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, uint dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    // 禁止弹出任何 UI；作用域为当前用户（不加 CRYPTPROTECT_LOCAL_MACHINE）
    private const uint CryptProtectUiForbidden = 0x1;

    private static byte[] DpapiProtect(byte[] plain)
    {
        var plainHandle = GCHandle.Alloc(plain, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new DataBlob { cbData = plain.Length, pbData = plainHandle.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };
            if (!CryptProtectData(ref inBlob, "BambuMonitor", ref entropyBlob,
                    IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var outBlob))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            plainHandle.Free();
            entropyHandle.Free();
        }
    }

    private static byte[] DpapiUnprotect(byte[] cipher)
    {
        var cipherHandle = GCHandle.Alloc(cipher, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new DataBlob { cbData = cipher.Length, pbData = cipherHandle.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { cbData = Entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob,
                    IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var outBlob))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            cipherHandle.Free();
            entropyHandle.Free();
        }
    }

    #endregion
}
