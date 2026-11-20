using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Extensions.ManagedClient;
using MQTTnet.Formatter;
using BambuMonitor.Models;

namespace BambuMonitor.Services;

public class MqttService : IDisposable
{
    private IManagedMqttClient? _client;
    private ManagedMqttClientOptions? _options;
    private string? _deviceId;
    private int _pushallSequence;
    private int _ledSequence;
    private Timer? _pushallTimer;
    private readonly SemaphoreSlim _disconnectLock = new SemaphoreSlim(1,1);

    // 局域网模式下限制自动重连次数，防止连接失败时无限循环重试导致资源占用
    private int _consecutiveFailures;
    private bool _everConnected;
    private bool _disconnecting;
    private int _maxReconnectFailures; // 0 = 无限重连（云端模式）
    private const int MaxLanReconnectAttempts = 5;

    public bool IsConnected => _client?.IsConnected ?? false;
    public string? DeviceId => _deviceId;

    public event EventHandler<PrinterStatus>? StatusReceived;
    public event EventHandler<(bool Success, string Message)>? ConnectionStateChanged;

    public async Task ConnectCloudAsync(string uid, string token, string mqttHost, string deviceId)
    {
        DebugService.Log("MQTT", $"========== 连接云端 MQTT ==========");
        DebugService.Log("MQTT", $"MQTT 服务器: {mqttHost}:8883");
        DebugService.Log("MQTT", $"设备 ID: {DebugService.Mask(deviceId)}");
        DebugService.Log("MQTT", $"UID: {DebugService.Mask(uid)}");
        DebugService.Log("MQTT", $"Token: {(string.IsNullOrEmpty(token) ? "未设置" : "已设置")}");

        await DisconnectAsync();
        _deviceId = deviceId;
        // 云端模式保持自动重连（由官方 MQTT 服务器提供稳定连接）
        _maxReconnectFailures = 0;
        _everConnected = false;
        _consecutiveFailures = 0;

        // 云端服务器使用公网证书，按系统证书链严格校验，不再放行任何错误
        var tlsOptions = new MqttClientTlsOptions
        {
            UseTls = true,
            SslProtocol = SslProtocols.Tls12,
            CertificateValidationHandler = ctx => ctx.SslPolicyErrors == SslPolicyErrors.None
        };

        var clientOptions = new MqttClientOptionsBuilder()
            .WithTcpServer(mqttHost, 8883)
            .WithCredentials($"u_{uid}", token)
            .WithTlsOptions(tlsOptions)
            .Build();

        _options = new ManagedMqttClientOptionsBuilder()
            .WithAutoReconnectDelay(TimeSpan.FromSeconds(5))
            .WithClientOptions(clientOptions)
            .Build();

        _client = new MqttFactory().CreateManagedMqttClient();
        _client.ConnectedAsync += OnConnectedAsync;
        _client.DisconnectedAsync += OnDisconnectedAsync;
        _client.ApplicationMessageReceivedAsync += OnMessageReceivedAsync;

        DebugService.Log("MQTT", "正在启动 MQTT 客户端...");
        await _client.StartAsync(_options);
    }

    public async Task ConnectLocalAsync(string ip, string accessCode, string? deviceId = null)
    {
        DebugService.Log("MQTT", $"========== 连接局域网 MQTT ==========");
        DebugService.Log("MQTT", $"IP: {ip}:8883");
        DebugService.Log("MQTT", $"访问码: {(string.IsNullOrEmpty(accessCode) ? "未设置" : "已设置")}");
        DebugService.Log("MQTT", $"设备ID: {(string.IsNullOrEmpty(deviceId) ? "(未填写，将自动发现)" : DebugService.Mask(deviceId))}");

        await DisconnectAsync();
        _deviceId = deviceId;
        // 局域网模式：限制重连次数，连接失败达到上限后停止，避免无限循环
        _maxReconnectFailures = MaxLanReconnectAttempts;
        _everConnected = false;
        _consecutiveFailures = 0;

        // 打印机是自签名证书：只接受首次固定、之后指纹一致的证书，
        // 比无条件 _ => true 安全，同时不会因证书链不受信任而连不上本地设备
        var tlsOptions = new MqttClientTlsOptions
        {
            UseTls = true,
            SslProtocol = SslProtocols.Tls12,
            CertificateValidationHandler = ctx => TlsPinningService.Validate(ip, 8883, ctx.Certificate),
            IgnoreCertificateRevocationErrors = true
        };

        // 关键：Bambu 打印机本地 broker 仅完整支持 MQTT 3.1.1。
        // MQTTnet 默认使用 MQTT 5.0，连接后会被打印机以 NormalDisconnection 断开，
        // 造成"连接→断开→重连"的死循环。必须强制指定 V311。
        var clientOptions = new MqttClientOptionsBuilder()
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .WithTcpServer(ip, 8883)
            .WithCredentials("bblp", accessCode)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithCleanSession()
            .WithTlsOptions(tlsOptions)
            .Build();

        _options = new ManagedMqttClientOptionsBuilder()
            .WithAutoReconnectDelay(TimeSpan.FromSeconds(5))
            .WithClientOptions(clientOptions)
            .Build();

        _client = new MqttFactory().CreateManagedMqttClient();
        _client.ConnectedAsync += OnLocalConnectedAsync;
        _client.DisconnectedAsync += OnDisconnectedAsync;
        _client.ApplicationMessageReceivedAsync += OnLocalMessageReceivedAsync;

        DebugService.Log("MQTT", "正在启动局域网 MQTT 客户端...");
        await _client.StartAsync(_options);
    }

    private async Task OnConnectedAsync(MqttClientConnectedEventArgs arg)
    {
        if (_client == null || string.IsNullOrEmpty(_deviceId)) return;
        _everConnected = true;
        _consecutiveFailures = 0;
        DebugService.LogSuccess("MQTT", "云端 MQTT 已连接");
        DebugService.Log("MQTT", $"订阅主题: device/{_deviceId}/report");
        await _client.SubscribeAsync($"device/{_deviceId}/report");
        ConnectionStateChanged?.Invoke(this, (true, "已连接 (云)"));
        StartPushallLoop();
    }

    private async Task OnLocalConnectedAsync(MqttClientConnectedEventArgs arg)
    {
        if (_client == null) return;
        _everConnected = true;
        _consecutiveFailures = 0;
        DebugService.LogSuccess("MQTT", "局域网 MQTT 已连接");

        // 优先订阅具体主题（与官方客户端一致，避免通配符订阅不被本地 broker 支持）
        if (!string.IsNullOrEmpty(_deviceId))
        {
            DebugService.Log("MQTT", $"订阅主题: device/{_deviceId}/report");
            await _client.SubscribeAsync($"device/{_deviceId}/report");
        }
        else
        {
            DebugService.Log("MQTT", "订阅主题: device/+/report（等待自动发现设备）");
            await _client.SubscribeAsync("device/+/report");
        }

        ConnectionStateChanged?.Invoke(this, (true, "已连接 (本地)"));
        StartPushallLoop();
    }

    private async Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs arg)
    {
        DebugService.LogWarning("MQTT", $"MQTT 已断开: {arg.Reason}");
        StopPushallLoop();

        // 主动断开时不再通知 UI，避免干扰手动断开流程
        if (_disconnecting)
            return;

        _consecutiveFailures++;
        // 局域网模式下：从未成功连接过且失败次数达到上限时，停止重连并清理
        if (_maxReconnectFailures > 0 && !_everConnected && _consecutiveFailures >= _maxReconnectFailures)
        {
            DebugService.LogError("MQTT", $"局域网连接连续失败 {_maxReconnectFailures} 次，停止重连");
            ConnectionStateChanged?.Invoke(this, (false, "连接失败：多次重试无响应（请检查 IP 与访问码）"));
            await DisconnectAsync();
            return;
        }

        ConnectionStateChanged?.Invoke(this, (false, "已断开"));
    }

    private Task OnMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs arg)
    {
        ProcessMessage(arg.ApplicationMessage);
        return Task.CompletedTask;
    }

    private async Task OnLocalMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs arg)
    {
        var topic = arg.ApplicationMessage.Topic;
        var parts = topic.Split('/');
        if (parts.Length >= 2 && string.IsNullOrEmpty(_deviceId))
        {
            _deviceId = parts[1];
            DebugService.Log("MQTT", $"自动发现设备 ID: {DebugService.Mask(_deviceId)}");
            try
            {
                if (_client != null)
                    await _client.SubscribeAsync($"device/{_deviceId}/report");
            }
            catch (Exception ex)
            {
                DebugService.LogError("MQTT", $"订阅设备主题失败: {ex.Message}");
            }
        }
        ProcessMessage(arg.ApplicationMessage);
    }

    private void ProcessMessage(MqttApplicationMessage message)
    {
        try
        {
            var payload = Encoding.UTF8.GetString(message.PayloadSegment);
            DebugService.Log("MQTT", $"收到消息 [{message.Topic}]，长度: {payload.Length}");
            //if (payload.Length >2000) 
            //{
            //    DebugService.LogJson("API", payload);
            //}
            var status = JsonSerializer.Deserialize<PrinterStatus>(payload);
            if (status != null)
            {
                var state = status.Print?.GcodeState ?? "N/A";
                DebugService.Log("MQTT", $"解析成功 - 打印状态: {state}");
                StatusReceived?.Invoke(this, status);

            }
        }
        catch (Exception ex)
        {
            DebugService.LogError("MQTT", $"消息解析失败: {ex.Message}");
        }
    }

    private void StartPushallLoop()
    {
        StopPushallLoop();
        DebugService.Log("MQTT", "启动 pushall 定时器（首次1秒后，之后每5分钟）");
        _pushallTimer = new Timer(_ => _ = SendPushallAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
    }

    private void StopPushallLoop()
    {
        _pushallTimer?.Dispose();
        _pushallTimer = null;
    }

    public async Task<bool> SendPushallAsync()
    {
        if (_client == null || string.IsNullOrEmpty(_deviceId))
        {
            DebugService.LogWarning("MQTT", "无法发送 pushall：客户端未连接或设备ID为空");
            return false;
        }

        _pushallSequence++;
        var payload = new
        {
            pushing = new
            {
                sequence_id = _pushallSequence.ToString(),
                command = "pushall",
                version = 1,
                push_target = 1
            }
        };

        var json = JsonSerializer.Serialize(payload);
        var topic = $"device/{_deviceId}/request";

        DebugService.Log("MQTT", $"发送 pushall [#{_pushallSequence}] -> {topic}");

        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(json)
            .Build();

        await _client.EnqueueAsync(message);
        return true;
    }

    /// <summary>
    /// 控制打印机腔内灯光：on / off / flashing（闪烁时使用下面的时间参数）。
    /// 走局域网 request 主题的 ledctrl 命令，与官方客户端一致。
    /// </summary>
    public async Task<bool> SetChamberLightAsync(string mode)
    {
        if (mode is not ("on" or "off" or "flashing"))
        {
            DebugService.LogWarning("MQTT", $"不支持的灯光模式: {mode}");
            return false;
        }

        if (_client == null || string.IsNullOrEmpty(_deviceId))
        {
            DebugService.LogWarning("MQTT", "无法控制灯光：客户端未连接或设备ID为空");
            return false;
        }

        _ledSequence++;
        var payload = new
        {
            system = new
            {
                sequence_id = _ledSequence.ToString(),
                command = "ledctrl",
                led_node = "chamber_light",
                led_mode = mode,
                led_on_time = 500,
                led_off_time = 500,
                loop_times = 0,
                interval_time = 1000
            }
        };

        var json = JsonSerializer.Serialize(payload);
        var topic = $"device/{_deviceId}/request";
        DebugService.Log("MQTT", $"发送灯光控制 [{mode}] -> {topic}");

        var message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(json)
            .Build();
        await _client.EnqueueAsync(message);
        return true;
    }

    public async Task DisconnectAsync()
    {
        await _disconnectLock.WaitAsync();
        try
        {
            DebugService.Log("MQTT", "正在断开 MQTT 连接...");
            _disconnecting = true;
            StopPushallLoop();

            var client = _client;
            if (client != null)
            {
                await client.StopAsync();
                client.Dispose();
                // 确保只在我们仍持有相同实例时设置为 null
                if (ReferenceEquals(_client, client))
                    _client = null;
            }

            _deviceId = null;
            _everConnected = false;
            _consecutiveFailures = 0;
            DebugService.Log("MQTT", "MQTT 已断开");
        }
        finally
        {
            _disconnecting = false;
            _disconnectLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _pushallTimer?.Dispose();
    }

    // 保留同步 Dispose 供旧代码调用。放到线程池执行异步断开，避免捕获 UI 的
    // SynchronizationContext 造成同步等待死锁；带超时保护，不再 fire-and-forget。
    public void Dispose()
    {
        _pushallTimer?.Dispose();
        _pushallTimer = null;
        try
        {
            var task = Task.Run(async () => await DisconnectAsync().ConfigureAwait(false));
            if (!task.Wait(TimeSpan.FromSeconds(3)))
            {
                DebugService.LogWarning("MQTT", "断开超时，放弃等待");
                // 观察后续异常，避免未观察的任务异常
                _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        catch (Exception ex)
        {
            DebugService.LogError("MQTT", $"释放 MQTT 资源失败: {ex.Message}");
        }
    }
}
