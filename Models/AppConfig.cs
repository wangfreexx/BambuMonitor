using System.Text.Json.Serialization;

namespace BambuMonitor.Models;

public class AppConfig
{
    [JsonPropertyName("region")]
    public string Region { get; set; } = "全球 (Global)";

    [JsonPropertyName("token")]
    public string Token { get; set; } = string.Empty;
}

public class LanConfig
{
    [JsonPropertyName("ip")]
    public string Ip { get; set; } = string.Empty;

    [JsonPropertyName("access_code")]
    public string AccessCode { get; set; } = string.Empty;

    [JsonPropertyName("device_id")]
    public string DeviceId { get; set; } = string.Empty;
}

public class UserProfile
{
    [JsonPropertyName("uid")]
    public string Uid { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// 应用级偏好设置（与登录/局域网配置无关的独立小配置）
/// </summary>
public class AppPrefs
{
    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "云端";

    [JsonPropertyName("last_device_id")]
    public string LastDeviceId { get; set; } = string.Empty;
}

public class LoginResponse
{
    [JsonPropertyName("loginType")]
    public string? LoginType { get; set; }

    [JsonPropertyName("accessToken")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("tfaKey")]
    public string? TfaKey { get; set; }
}

public class DeviceListResponse
{
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    [JsonPropertyName("devices")]
    public List<DeviceInfo> Devices { get; set; } = new();
}
