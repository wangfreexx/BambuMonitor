using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BambuMonitor.Models;

namespace BambuMonitor.Services;

public class BambuApiService
{
    // 所有实例共享一个 HttpClient：原来每个请求 new HttpClient() 会耗尽套接字，
    // 而且丢掉了 30 秒超时与 User-Agent 设置。
    private static readonly HttpClient SharedClient = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Add("User-Agent", "BambuMonitor/1.0");
        return client;
    }

    public static readonly Dictionary<string, (string Api, string Mqtt)> Regions = new()
    {
        ["全球 (Global)"] = ("https://api.bambulab.com", "us.mqtt.bambulab.com"),
        ["中国 (China)"] = ("https://api.bambulab.cn", "cn.mqtt.bambulab.com"),
    };

    private const string DefaultRegion = "中国 (China)";

    public string Region { get; private set; } = DefaultRegion;
    public string? Token { get; set; }
    public string? Uid { get; set; }

    // 配置里的区域名若损坏，回退默认值而不是抛 KeyNotFoundException
    public string MqttHost => ResolveRegion().Mqtt;
    private string BaseUrl => ResolveRegion().Api;

    private (string Api, string Mqtt) ResolveRegion() =>
        Regions.TryGetValue(Region, out var entry) ? entry : Regions[DefaultRegion];

    public BambuApiService(string region = DefaultRegion)
    {
        Region = Regions.ContainsKey(region) ? region : DefaultRegion;
        DebugService.Log("API", $"BambuApiService 初始化，区域: {Region}");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, $"{BaseUrl}{path}");
        if (!string.IsNullOrEmpty(Token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return request;
    }

    public async Task<LoginResponse> LoginAsync(string email, string password)
    {
        var url = $"{BaseUrl}/v1/user-service/user/login";
        var payload = new { account = email, password };

        DebugService.Log("API", "========== 登录请求 ==========");
        DebugService.Log("API", $"URL: {url}");
        DebugService.Log("API", $"账号: {DebugService.Mask(email)}, 区域: {Region}");
        DebugService.LogJsonSafe("API", JsonSerializer.Serialize(payload));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(payload)
            };
            using var response = await SharedClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJsonSafe("API", responseText);
            response.EnsureSuccessStatusCode();

            var result = JsonSerializer.Deserialize<LoginResponse>(responseText) ?? new LoginResponse();
            if (!string.IsNullOrEmpty(result.AccessToken))
                DebugService.LogSuccess("API", "登录成功，获取到 AccessToken");
            else if (result.LoginType == "verifyCode")
                DebugService.LogWarning("API", "需要验证码（验证码应已自动发送到邮箱/手机）");
            else
                DebugService.LogError("API", $"登录失败: {result.Message}");

            return result;
        }
        catch (Exception ex)
        {
            DebugService.LogError("API", $"登录请求异常: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// 验证码登录 - 根据 OpenBambuAPI，只需要 account + code，不需要 tfaKey
    /// </summary>
    public async Task<LoginResponse> LoginWithCodeAsync(string email, string code)
    {
        var url = $"{BaseUrl}/v1/user-service/user/login";
        var payload = new { account = email, code };

        DebugService.Log("API", "========== 验证码登录请求 ==========");
        DebugService.Log("API", $"账号: {DebugService.Mask(email)}, 区域: {Region}");
        DebugService.LogJsonSafe("API", JsonSerializer.Serialize(payload));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(payload)
            };
            using var response = await SharedClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJsonSafe("API", responseText);
            response.EnsureSuccessStatusCode();

            var result = JsonSerializer.Deserialize<LoginResponse>(responseText) ?? new LoginResponse();
            if (!string.IsNullOrEmpty(result.AccessToken))
                DebugService.LogSuccess("API", "验证码登录成功");
            else
                DebugService.LogError("API", $"验证码登录失败: {result.Message}");

            return result;
        }
        catch (Exception ex)
        {
            DebugService.LogError("API", $"验证码登录异常: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public async Task<UserProfile> GetProfileAsync()
    {
        DebugService.Log("API", "========== 获取用户信息 ==========");
        DebugService.Log("API", $"凭据状态: {(string.IsNullOrEmpty(Token) ? "未设置" : "已设置")}");

        try
        {
            using var request = CreateRequest(HttpMethod.Get, "/v1/design-user-service/my/preference");
            using var response = await SharedClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJsonSafe("API", responseText);
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(responseText);
            var root = doc.RootElement;
            var profile = new UserProfile();

            if (root.TryGetProperty("uid", out var uidElement))
            {
                // uid 可能是数字或字符串
                profile.Uid = uidElement.ValueKind == JsonValueKind.Number
                    ? uidElement.GetInt64().ToString()
                    : uidElement.GetString() ?? string.Empty;
            }
            else
            {
                DebugService.LogWarning("API", "响应中未找到 uid 字段");
            }

            profile.Name = root.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString() ?? "未知用户"
                : "未知用户";

            if (string.IsNullOrEmpty(profile.Uid))
            {
                if (root.TryGetProperty("userId", out var userIdElement))
                    profile.Uid = userIdElement.GetString() ?? string.Empty;
                else if (root.TryGetProperty("id", out var idElement))
                    profile.Uid = idElement.GetString() ?? string.Empty;
            }

            DebugService.LogSuccess("API", $"获取用户信息成功: {profile.Name} (UID: {profile.Uid})");
            return profile;
        }
        catch (Exception ex)
        {
            DebugService.LogError("API", $"获取用户信息异常: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public async Task<DeviceListResponse> GetDevicesAsync()
    {
        DebugService.Log("API", "========== 获取设备列表 ==========");
        DebugService.Log("API", $"凭据状态: {(string.IsNullOrEmpty(Token) ? "未设置" : "已设置")}");

        try
        {
            using var request = CreateRequest(HttpMethod.Get, "/v1/iot-service/api/user/bind");
            using var response = await SharedClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJsonSafe("API", responseText);
            response.EnsureSuccessStatusCode();

            var result = JsonSerializer.Deserialize<DeviceListResponse>(responseText) ?? new DeviceListResponse();
            if (result.Message == "success")
                DebugService.LogSuccess("API", $"获取设备列表成功，共 {result.Devices.Count} 台设备");
            else
                DebugService.LogWarning("API", $"获取设备列表返回: {result.Message}");

            return result;
        }
        catch (Exception ex)
        {
            DebugService.LogError("API", $"获取设备列表异常: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public async Task<int> requestverifycodeAsync(string email)
    {
        var url = $"{BaseUrl}/v1/user-service/user/sendsmscode";
        var payload = new { phone = email, type = "codeLogin" };

        DebugService.Log("API", "========== 请求发送验证码 ==========");
        DebugService.LogJsonSafe("API", JsonSerializer.Serialize(payload));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(payload)
            };
            using var response = await SharedClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJsonSafe("API", responseText);
            response.EnsureSuccessStatusCode();

            DebugService.LogSuccess("API", "请求发送验证码成功");
            return 1;
        }
        catch (Exception ex)
        {
            DebugService.LogError("API", $"请求发送验证码: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }
}
