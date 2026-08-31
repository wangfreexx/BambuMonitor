using BambuMonitor.Models;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Principal;
using System.Text.Json;

namespace BambuMonitor.Services;

public class BambuApiService
{
    private readonly HttpClient _httpClient = new();

    public static readonly Dictionary<string, (string Api, string Mqtt)> Regions = new()
    {
        ["全球 (Global)"] = ("https://api.bambulab.com", "us.mqtt.bambulab.com"),
        ["中国 (China)"] = ("https://api.bambulab.cn", "cn.mqtt.bambulab.com"),
    };

    public string Region { get; private set; } = "中国 (China)";
    public string? Token { get; set; }
    public string? Uid { get; set; }
    public string MqttHost => Regions[Region].Mqtt;

    public BambuApiService(string region = "中国 (China)")
    {
        Region = region;
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "BambuMonitor/1.0");
        _httpClient.Timeout = TimeSpan.FromSeconds(30);
        DebugService.Log("API", $"BambuApiService 初始化，区域: {region}");
    }

    private string BaseUrl => Regions[Region].Api;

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

        DebugService.Log("API", $"========== 登录请求 ==========");
        DebugService.Log("API", $"URL: {url}");
        DebugService.Log("API", $"账号: {email}");
        DebugService.Log("API", $"区域: {Region}");
        DebugService.LogJson("API", System.Text.Json.JsonSerializer.Serialize(payload));

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = JsonContent.Create(payload);
            request.Headers.Add("User-Agent", "BambuMonitor/1.0");

            DebugService.Log("API", "正在发送请求...");
            var response = await _httpClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJson("API", responseText);

            response.EnsureSuccessStatusCode();
            var result = System.Text.Json.JsonSerializer.Deserialize<LoginResponse>(responseText) ?? new LoginResponse();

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

        DebugService.Log("API", $"========== 验证码登录请求 ==========");
        DebugService.Log("API", $"URL: {url}");
        DebugService.Log("API", $"账号: {email}");
        DebugService.LogJson("API", System.Text.Json.JsonSerializer.Serialize(payload));

        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = JsonContent.Create(payload);
            request.Headers.Add("User-Agent", "BambuMonitor/1.0");

            var response = await _httpClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJson("API", responseText);

            response.EnsureSuccessStatusCode();
            var result = System.Text.Json.JsonSerializer.Deserialize<LoginResponse>(responseText) ?? new LoginResponse();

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
        var url = $"{BaseUrl}/v1/design-user-service/my/preference";
        DebugService.Log("API", $"========== 获取用户信息 ==========");
        DebugService.Log("API", $"URL: {url}");
        DebugService.Log("API", $"Token: {(Token?.Length > 20 ? Token[..20] + "..." : Token)}");

        try
        {
            HttpClient client = new HttpClient();
            //var request = CreateRequest(HttpMethod.Get, url);
            AuthenticationHeaderValue authentication = new AuthenticationHeaderValue("Bearer", Token);
            client.DefaultRequestHeaders.Authorization = authentication;
            var response = await client.GetAsync(url);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJson("API", responseText);

            response.EnsureSuccessStatusCode();

            using var doc = System.Text.Json.JsonDocument.Parse(responseText);
            var root = doc.RootElement;

            var profile = new UserProfile();

            if (root.TryGetProperty("uid", out var uidElement))
            {
                // uid 可能是数字或字符串
                if (uidElement.ValueKind == System.Text.Json.JsonValueKind.Number)
                    profile.Uid = uidElement.GetInt64().ToString();
                else
                    profile.Uid = uidElement.GetString() ?? string.Empty;
                DebugService.Log("API", $"获取到 uid: {profile.Uid}");
            }
            else
            {
                DebugService.LogWarning("API", "响应中未找到 uid 字段");
                profile.Uid = string.Empty;
            }

            if (root.TryGetProperty("name", out var nameElement))
            {
                profile.Name = nameElement.GetString() ?? "未知用户";
            }
            else
            {
                DebugService.LogWarning("API", "响应中未找到 name 字段，使用默认值");
                profile.Name = "未知用户";
            }

            if (string.IsNullOrEmpty(profile.Uid))
            {
                DebugService.LogWarning("API", "uid 为空，尝试从其他字段获取...");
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
        var url = $"{BaseUrl}/v1/iot-service/api/user/bind";
        DebugService.Log("API", $"========== 获取设备列表 ==========");
        DebugService.Log("API", $"URL: {url}");
        DebugService.Log("API", $"Token: {(Token?.Length > 20 ? Token[..20] + "..." : Token)}");
        try
        {
            HttpClient client = new HttpClient();
            //var request = CreateRequest(HttpMethod.Get, url);
            AuthenticationHeaderValue authentication = new AuthenticationHeaderValue("Bearer", Token);
            client.DefaultRequestHeaders.Authorization = authentication;
            var response = await client.GetAsync(url);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJson("API", responseText);

            response.EnsureSuccessStatusCode();
            var result = System.Text.Json.JsonSerializer.Deserialize<DeviceListResponse>(responseText) ?? new DeviceListResponse();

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
        DebugService.Log("API", $"========== 请求发送验证码 ==========");
        DebugService.Log("API", $"URL: {url}");
        var payload = new { phone=email, type="codeLogin"};
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = JsonContent.Create(payload);
            request.Headers.Add("User-Agent", "BambuMonitor/1.0");

            var response = await _httpClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();

            DebugService.Log("API", $"HTTP 状态码: {(int)response.StatusCode} {response.StatusCode}");
            DebugService.LogJson("API", responseText);

            response.EnsureSuccessStatusCode();
            int result=0;
            if ((int)response.StatusCode==200)
            {
                result= 1;
            }
            if (result==1)
                DebugService.LogSuccess("API", $"请求发送验证码");
            else
                DebugService.LogWarning("API", $"请求发送验证码: {result}");

            return result;
        }
        catch (Exception ex)
        {
            DebugService.LogError("API", $"请求发送验证码: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }
}
