using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace BambuMonitor.Services;

/// <summary>
/// 局域网打印机使用自签名证书，不能像原来那样无条件信任所有证书。
/// 这里按 host:port 做「首次信任 + SHA256 指纹固定」：首次连接记录证书指纹，
/// 之后证书必须完全一致，否则拒绝连接，可防止中间人替换证书。
/// 云端 MQTT 走系统默认证书链校验，不使用本类。
/// 指纹库用 DPAPI 加密保存，避免被外部直接改写。
/// </summary>
public static class TlsPinningService
{
    private static readonly object Sync = new();
    private static readonly string PinPath = Path.Combine(AppContext.BaseDirectory, "bambu_tls_pins.json");
    private static readonly Dictionary<string, string> Pins = LoadPins();

    public static bool Validate(string host, int port, X509Certificate? certificate)
    {
        if (certificate == null) return false;

        try
        {
            using var cert = new X509Certificate2(certificate.Export(X509ContentType.Cert));
            var now = DateTime.Now;
            if (now < cert.NotBefore || now > cert.NotAfter)
            {
                DebugService.LogError("TLS", $"{host}:{port} 证书不在有效期内");
                return false;
            }

            var fingerprint = Convert.ToHexString(SHA256.HashData(cert.RawData));
            var key = $"{host.Trim().ToLowerInvariant()}:{port}";

            lock (Sync)
            {
                if (Pins.TryGetValue(key, out var saved))
                {
                    if (string.Equals(saved, fingerprint, StringComparison.Ordinal)) return true;
                    DebugService.LogError("TLS", $"{key} 证书指纹与首次连接不一致，已拒绝连接");
                    return false;
                }

                Pins[key] = fingerprint;
                SavePins();
                DebugService.LogWarning("TLS", $"{key} 首次连接，已记录证书指纹 {fingerprint[..12]}");
                return true;
            }
        }
        catch (Exception ex)
        {
            DebugService.LogError("TLS", $"证书校验失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 打印机重置/更换自签名证书后，断开局域网连接时清除该设备的指纹，
    /// 下次连接重新记录，避免证书轮换导致永久连不上。
    /// </summary>
    public static void ClearPin(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        var prefix = $"{host.Trim().ToLowerInvariant()}:";

        lock (Sync)
        {
            var keys = new List<string>();
            foreach (var key in Pins.Keys)
                if (key.StartsWith(prefix, StringComparison.Ordinal)) keys.Add(key);

            if (keys.Count == 0) return;
            foreach (var key in keys) Pins.Remove(key);
            SavePins();
            DebugService.Log("TLS", $"已清除 {host} 的证书指纹记录");
        }
    }

    private static Dictionary<string, string> LoadPins()
    {
        try
        {
            var text = ConfigService.ReadSecureFile(PinPath);
            if (string.IsNullOrWhiteSpace(text)) return new(StringComparer.OrdinalIgnoreCase);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(text)
                   ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            DebugService.LogError("TLS", $"读取证书指纹库失败: {ex.Message}");
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SavePins()
    {
        try
        {
            ConfigService.WriteSecureFile(PinPath, JsonSerializer.Serialize(Pins));
        }
        catch (Exception ex)
        {
            DebugService.LogError("TLS", $"保存证书指纹库失败: {ex.Message}");
        }
    }
}
