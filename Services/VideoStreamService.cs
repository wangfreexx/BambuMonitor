using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Windows.Media.Imaging;
using BambuMonitor.Services;

namespace BambuMonitor.Services;

public class VideoStreamService : IDisposable
{
    private TcpClient? _tcpClient;
    private SslStream? _sslStream;
    private CancellationTokenSource? _cts;
    private Task? _streamTask;
    private readonly string _ip;
    private readonly string _accessCode;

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
            _tcpClient = new TcpClient();
            _tcpClient.NoDelay = true;
            // 超时放宽到 30 秒：Bambu 相机待机时帧间隔可能较长，
            // 过短的超时会在收到下一帧前断流，导致画面冻结在第一帧
            _tcpClient.ReceiveTimeout = 30000;
            await _tcpClient.ConnectAsync(_ip, 6000);
            DebugService.Log("VIDEO", "TCP 连接成功，开始 TLS 握手...");

            // 注意：验证回调只能设置在 SslClientAuthenticationOptions 中，
            // 不能同时在 SslStream 构造函数里设置，否则会抛出 InvalidOperationException
            var sslStream = new SslStream(_tcpClient.GetStream(), false);
            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = _ip,
                EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12,
                RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true
            });
            _sslStream = sslStream;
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
        const int reconnectDelayMs = 3000;

        while (IsRunning && !_cts!.Token.IsCancellationRequested)
        {
            try
            {
                // 连接断开（读超时/对端关闭/解析异常）后自动重连，保证画面能恢复
                if (_sslStream == null)
                {
                    DebugService.Log("VIDEO", "视频流连接已断开，正在重连...");
                    if (!await ConnectAsync())
                    {
                        await WaitOrCancel(reconnectDelayMs);
                        continue;
                    }
                    DebugService.LogSuccess("VIDEO", "视频流重连成功");
                }

                var header = await ReadExactAsync(16);
                if (header == null || header.Length < 16)
                {
                    DebugService.LogWarning("VIDEO", "读取帧头失败（连接已关闭），等待重连");
                    Disconnect();
                    continue;
                }

                var payloadSize = BitConverter.ToUInt32(header, 0);
                if (payloadSize == 0 || payloadSize > 5_000_000)
                {
                    // 帧长度非法说明读取已错位，直接重连恢复，避免继续读脏数据
                    DebugService.LogWarning("VIDEO", $"非法帧长度: {payloadSize}，重新连接恢复");
                    Disconnect();
                    continue;
                }

                var jpegData = await ReadExactAsync((int)payloadSize);
                if (jpegData == null)
                {
                    DebugService.LogWarning("VIDEO", "读取帧数据失败（连接已关闭），等待重连");
                    Disconnect();
                    continue;
                }

                if (jpegData.Length > 2 && jpegData[0] == 0xFF && jpegData[1] == 0xD8 &&
                    jpegData[^2] == 0xFF && jpegData[^1] == 0xD9)
                {
                    var bitmap = await Task.Run(() =>
                    {
                        try
                        {
                            var img = new BitmapImage();
                            img.BeginInit();
                            img.StreamSource = new MemoryStream(jpegData);
                            img.CacheOption = BitmapCacheOption.OnLoad;
                            img.EndInit();
                            img.Freeze();
                            return img;
                        }
                        catch { return null; }
                    });

                    if (bitmap != null)
                    {
                        DebugService.Log("VIDEO", $"收到视频帧: {jpegData.Length} 字节");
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
                await WaitOrCancel(reconnectDelayMs);
            }
        }

        DebugService.Log("VIDEO", "视频流循环结束");
        IsRunning = false;
        Disconnect();
    }

    private async Task WaitOrCancel(int delayMs)
    {
        try { await Task.Delay(delayMs, _cts!.Token); }
        catch (OperationCanceledException) { }
    }

    private async Task<byte[]?> ReadExactAsync(int count)
    {
        if (_sslStream == null) return null;
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            var chunk = await _sslStream.ReadAsync(buffer, read, count - read);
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
