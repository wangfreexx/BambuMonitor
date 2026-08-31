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
            _tcpClient.ReceiveTimeout = 10000;
            await _tcpClient.ConnectAsync(_ip, 6000);
            DebugService.Log("VIDEO", "TCP 连接成功，开始 TLS 握手...");

            var sslStream = new SslStream(_tcpClient.GetStream(), false, (sender, cert, chain, errors) => true);
            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = _ip,
                EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12,
                RemoteCertificateValidationCallback = (sender, cert, chain, errors) => true
            });
            _sslStream = sslStream;
            DebugService.Log("VIDEO", "TLS 握手成功");

            // 发送认证包
            var username = "bblp"u8.ToArray();
            var password = System.Text.Encoding.ASCII.GetBytes(_accessCode);
            var authPacket = new byte[72];
            BitConverter.GetBytes(0x40).CopyTo(authPacket, 0);
            BitConverter.GetBytes(0x3000).CopyTo(authPacket, 4);
            Array.Copy(username, 0, authPacket, 8, username.Length);
            Array.Copy(password, 0, authPacket, 40, password.Length);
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
        if (_sslStream == null) return;
        DebugService.Log("VIDEO", "进入视频流接收循环");

        while (IsRunning && !_cts!.Token.IsCancellationRequested)
        {
            try
            {
                var header = await ReadExactAsync(16);
                if (header == null || header.Length < 16) break;

                var payloadSize = BitConverter.ToUInt32(header, 0);
                if (payloadSize == 0 || payloadSize > 5_000_000) continue;

                var jpegData = await ReadExactAsync((int)payloadSize);
                if (jpegData == null) break;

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
                        FrameReceived?.Invoke(this, bitmap);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                DebugService.LogError("VIDEO", $"视频流错误: {ex.Message}");
                break;
            }
        }

        DebugService.Log("VIDEO", "视频流循环结束");
        Disconnect();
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
