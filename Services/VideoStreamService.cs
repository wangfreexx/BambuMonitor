using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Windows.Media.Imaging;

namespace BambuMonitor.Services;

public class VideoStreamService : IDisposable
{
    private TcpClient? _tcpClient;
    private SslStream? _sslStream;
    private CancellationTokenSource? _cts;
    private CancellationToken _stopToken;
    private Task? _streamTask;
    private readonly string _ip;
    private readonly string _accessCode;
    private DateTime _lastFrameLog = DateTime.MinValue;

    // 一帧数据（帧头 + JPEG）的最长等待时间。Bambu 相机待机时帧间隔较长，
    // 但打印机停止推流时必须超时重连，否则 ReadAsync 会永久阻塞、画面停住不动。
    private const int FrameTimeoutSeconds = 30;
    private const int ReconnectDelayMs = 3000;

    public event EventHandler<BitmapImage>? FrameReceived;
    public bool IsRunning { get; private set; }

    public VideoStreamService(string ip, string accessCode)
    {
        _ip = ip;
        _accessCode = accessCode;
        DebugService.Log("VIDEO", $"VideoStreamService 创建: {ip}");
    }

    public async Task<bool> ConnectAsync()
    {
        try
        {
            DebugService.Log("VIDEO", $"正在连接视频流: {_ip}:6000");
            _tcpClient = new TcpClient { NoDelay = true };

            // 注意：TcpClient.ReceiveTimeout 只作用于同步 Receive，对 ReadAsync 完全无效。
            // 真正的读超时由 StreamLoopAsync 中的 CancellationToken 实现。
            using (var connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                await _tcpClient.ConnectAsync(_ip, 6000, connectCts.Token);
            DebugService.Log("VIDEO", "TCP 连接成功，开始 TLS 握手...");

            // 注意：验证回调只能设置在 SslClientAuthenticationOptions 中，
            // 不能同时在 SslStream 构造函数里设置，否则会抛出 InvalidOperationException
            var sslStream = new SslStream(_tcpClient.GetStream(), false);
            // 先记录引用，握手或认证失败时 Disconnect() 才能把它一并释放
            _sslStream = sslStream;
            using (var handshakeCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = _ip,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12,
                    // 视频端口 6000 用的自签名证书可能与 8883 不同，按端口分别做指纹固定
                    RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                        TlsPinningService.Validate(_ip, 6000, cert)
                }, handshakeCts.Token);
            }
            DebugService.Log("VIDEO", "TLS 握手成功");

            // 发送认证包（共 80 字节，参考官方生态实现）：
            //   [0..3]   包长度 = 0x40 (64)
            //   [4..7]   命令 = 0x3000
            //   [8..15]  保留位（0）
            //   [16..47] 用户名 "bblp"，不足 32 字节补零
            //   [48..79] 访问码，不足 32 字节补零
            var username = "bblp"u8.ToArray();
            var password = System.Text.Encoding.ASCII.GetBytes(_accessCode);
            var authPacket = new byte[80];
            BitConverter.GetBytes(0x40).CopyTo(authPacket, 0);
            BitConverter.GetBytes(0x3000).CopyTo(authPacket, 4);
            Array.Copy(username, 0, authPacket, 16, Math.Min(username.Length, 32));
            Array.Copy(password, 0, authPacket, 48, Math.Min(password.Length, 32));
            await _sslStream.WriteAsync(authPacket);
            DebugService.Log("VIDEO", "认证包已发送");

            return true;
        }
        catch (Exception ex)
        {
            DebugService.LogError("VIDEO", $"视频连接错误: {ex.Message}");
            Disconnect();
            return false;
        }
    }

    public void Start()
    {
        if (IsRunning) return;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        // 保存 token 值：Dispose() 释放 CTS 之后，后台循环仍可安全地读取该 token
        _stopToken = _cts.Token;
        _streamTask = Task.Run(StreamLoopAsync);
        DebugService.Log("VIDEO", "视频流线程已启动");
    }

    public void Stop()
    {
        DebugService.Log("VIDEO", "停止视频流...");
        IsRunning = false;
        _cts?.Cancel();
        Disconnect();
    }

    private async Task StreamLoopAsync()
    {
        DebugService.Log("VIDEO", "进入视频流接收循环");

        while (IsRunning && !_stopToken.IsCancellationRequested)
        {
            try
            {
                // 连接断开（读超时/对端关闭/解析异常）后自动重连，保证画面能恢复
                if (_sslStream == null)
                {
                    DebugService.Log("VIDEO", "视频流连接已断开，正在重连...");
                    if (!await ConnectAsync())
                    {
                        await WaitOrCancel(ReconnectDelayMs);
                        continue;
                    }
                    DebugService.LogSuccess("VIDEO", "视频流重连成功");
                }

                // 每帧独立超时：覆盖「帧头 + 帧数据」整体，避免半帧永久卡住。
                // 与停止 token 链接，主动停止时能立刻中止读操作。
                using var frameCts = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
                frameCts.CancelAfter(TimeSpan.FromSeconds(FrameTimeoutSeconds));

                var header = await ReadExactAsync(16, frameCts.Token);
                if (header == null)
                {
                    DebugService.LogWarning("VIDEO", "读取帧头失败/超时（连接已关闭），等待重连");
                    Disconnect();
                    await WaitOrCancel(ReconnectDelayMs);
                    continue;
                }

                var payloadSize = BitConverter.ToUInt32(header, 0);
                if (payloadSize == 0 || payloadSize > 5_000_000)
                {
                    // 帧长度非法说明读取已错位，直接重连恢复，避免继续读脏数据
                    DebugService.LogWarning("VIDEO", $"非法帧长度: {payloadSize}，重新连接恢复");
                    Disconnect();
                    await WaitOrCancel(ReconnectDelayMs);
                    continue;
                }

                var jpegData = await ReadExactAsync((int)payloadSize, frameCts.Token);
                if (jpegData == null)
                {
                    DebugService.LogWarning("VIDEO", "读取帧数据失败/超时（连接已关闭），等待重连");
                    Disconnect();
                    await WaitOrCancel(ReconnectDelayMs);
                    continue;
                }

                if (jpegData.Length > 2 && jpegData[0] == 0xFF && jpegData[1] == 0xD8 &&
                    jpegData[^2] == 0xFF && jpegData[^1] == 0xD9)
                {
                    // 当前已在线程池线程，直接解码即可，无需再套一层 Task.Run
                    BitmapImage? bitmap;
                    try
                    {
                        using var ms = new MemoryStream(jpegData);
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.StreamSource = ms;
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.EndInit();
                        img.Freeze();   // 冻结后才能跨线程交给 UI
                        bitmap = img;
                    }
                    catch (Exception ex)
                    {
                        DebugService.LogWarning("VIDEO", $"JPEG 解码失败: {ex.Message}");
                        bitmap = null;
                    }

                    if (bitmap != null)
                    {
                        // Debug 下逐帧写控制台开销很大，会明显拖慢帧率，这里做节流
                        var now = DateTime.Now;
                        if ((now - _lastFrameLog).TotalSeconds >= 2)
                        {
                            _lastFrameLog = now;
                            DebugService.Log("VIDEO", $"视频帧接收中: {jpegData.Length} 字节");
                        }
                        FrameReceived?.Invoke(this, bitmap);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // 主动停止时（IsRunning 已为 false）抛出的 I/O 中止异常属正常现象，不记录为错误
                if (IsRunning)
                    DebugService.LogError("VIDEO", $"视频流错误: {ex.Message}");
                Disconnect();
                await WaitOrCancel(ReconnectDelayMs);
            }
        }

        DebugService.Log("VIDEO", "视频流循环结束");
        IsRunning = false;
        Disconnect();
    }

    private async Task WaitOrCancel(int delayMs)
    {
        try { await Task.Delay(delayMs, _stopToken); }
        catch (OperationCanceledException) { }
    }

    private async Task<byte[]?> ReadExactAsync(int count, CancellationToken ct)
    {
        var stream = _sslStream;
        if (stream == null) return null;

        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int chunk;
            try
            {
                chunk = await stream.ReadAsync(buffer.AsMemory(read, count - read), ct);
            }
            catch (OperationCanceledException)
            {
                // 主动停止或帧超时，交给上层决定退出还是重连
                return null;
            }
            catch (IOException)
            {
                // 取消异步读 / 连接被重置时 SslStream 也可能抛 IOException
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }

            if (chunk == 0) return null;
            read += chunk;
        }
        return buffer;
    }

    private void Disconnect()
    {
        _sslStream?.Close();
        _sslStream?.Dispose();
        _sslStream = null;
        _tcpClient?.Close();
        _tcpClient?.Dispose();
        _tcpClient = null;
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
