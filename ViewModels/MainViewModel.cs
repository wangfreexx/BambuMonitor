using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BambuMonitor.Models;
using BambuMonitor.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BambuMonitor.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private BambuApiService _apiService = new();
    private readonly MqttService _mqttService = new();
    private VideoStreamService? _videoService;
    // 防止视频流被重复启动的标志（异步连接期间置位）
    private bool _isVideoStarting;

    // 当前已弹出的视频窗口（同一时间只保留一个，窗口关闭时置空）
    private Views.VideoPopupWindow? _videoPopup;

    // 帧合并：视频帧来自后台线程，只把「最新一帧」投递到 UI 队列。
    // 若每帧都排队，帧率高于 UI 处理能力时 Dispatcher 队列会持续积压，
    // 表现就是画面卡住不动、界面响应变慢。
    private readonly object _frameLock = new();
    private BitmapImage? _pendingFrame;
    private bool _frameUpdateQueued;

    // 缓存上一次的喷嘴/热床目标温度，用于在 MQTT 数据缺失时保持显示
    private double _lastNozzleTarget;
    private double _lastBedTarget;

    [ObservableProperty]
    private string _windowTitle = "拓竹打印机状态监控";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCloudMode))]
    [NotifyPropertyChangedFor(nameof(IsLanMode))]
    private string _currentMode = "云端";

    [ObservableProperty]
    private string _cloudUserInfo = "未登录";

    [ObservableProperty]
    private string _mqttStatus = "● MQTT: 未连接";

    [ObservableProperty]
    private bool _isLoggedIn;

    [ObservableProperty]
    private bool _isPrinterOnline;

    [ObservableProperty]
    private string _lanIp = string.Empty;

    [ObservableProperty]
    private string _lanAccessCode = string.Empty;

    [ObservableProperty]
    private string _lanDeviceId = string.Empty;

    [ObservableProperty]
    private string _lanStatus = string.Empty;

    [ObservableProperty]
    private string _lanDeviceInfo = string.Empty;

    [ObservableProperty]
    private ObservableCollection<DeviceInfo> _devices = new();

    [ObservableProperty]
    private DeviceInfo? _selectedDevice;

    [ObservableProperty]
    private BitmapImage? _videoFrame;

    [ObservableProperty]
    private BitmapImage? _deviceImage;

    [ObservableProperty]
    private string _deviceImageText = string.Empty;

    [ObservableProperty]
    private bool _hasDeviceImage;

    [ObservableProperty]
    private string _printerModel = string.Empty;

    [ObservableProperty]
    private bool _showChamber = true;

    [ObservableProperty]
    private bool _showAuxFans = true;

    [ObservableProperty]
    private bool _debugMode;

    [ObservableProperty]
    private string _rawJson = "{}";

    // 状态字段
    [ObservableProperty] private string _printState = "N/A";
    [ObservableProperty] private string _taskName = "N/A";
    [ObservableProperty] private string _progress = "N/A";
    [ObservableProperty] private int _progressPercent;
    [ObservableProperty] private string _remainingTime = "N/A";
    [ObservableProperty] private string _endTime = "N/A";
    [ObservableProperty] private string _layerInfo = "N/A";
    [ObservableProperty] private string _nozzleDisplay = "N/A";
    [ObservableProperty] private string _bedDisplay = "N/A";
    [ObservableProperty] private string _chamberTemp = "N/A";
    [ObservableProperty] private string _coolingFan = "N/A";
    [ObservableProperty] private string _auxFan1 = "N/A";
    [ObservableProperty] private string _auxFan2 = "N/A";
    [ObservableProperty] private string _heatbreakFan = "N/A";
    [ObservableProperty] private string _wifiSignal = "N/A";
    [ObservableProperty] private string _speedLevel = "N/A";
    [ObservableProperty] private string _sdCard = "N/A";
    [ObservableProperty] private string _amsInfo = "无 AMS";
    [ObservableProperty] private string _chamberLight = "—";
    [ObservableProperty] private Brush _chamberLightBrush = CreateLightBrush(236, 239, 241);
    [ObservableProperty] private Brush _chamberLightDotBrush = CreateLightBrush(158, 158, 158);

    private static Brush CreateLightBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 状态文字与配色统一在这里设置。圆点由界面上的 Ellipse 绘制，
    /// 不再用 emoji 字符，避免字体不支持时显示成方框。
    /// </summary>
    private void UpdateChamberLight(string text)
    {
        ChamberLight = text;
        if (text.Contains("已开"))
        {
            ChamberLightBrush = CreateLightBrush(200, 230, 201);
            ChamberLightDotBrush = CreateLightBrush(67, 160, 71);
        }
        else if (text.Contains("闪烁"))
        {
            ChamberLightBrush = CreateLightBrush(255, 224, 178);
            ChamberLightDotBrush = CreateLightBrush(251, 140, 0);
        }
        else if (text.Contains("失败"))
        {
            ChamberLightBrush = CreateLightBrush(255, 205, 210);
            ChamberLightDotBrush = CreateLightBrush(229, 57, 53);
        }
        else
        {
            ChamberLightBrush = CreateLightBrush(236, 239, 241);
            ChamberLightDotBrush = CreateLightBrush(158, 158, 158);
        }
    }

    public bool IsCloudMode => CurrentMode == "云端";
    public bool IsLanMode => CurrentMode == "局域网";

    public MainViewModel()
    {
        DebugService.Log("MAIN", "MainViewModel 初始化");
        _mqttService.ConnectionStateChanged += OnMqttConnectionStateChanged;
        _mqttService.StatusReceived += OnMqttStatusReceived;

        // 旧版本明文凭据文件在启动时统一升级为加密存储，避免长期以明文留在磁盘上
        ConfigService.LoadLanConfig();
        ConfigService.LoadToken();

        // 加载上次使用的模式（云端/局域网），默认打开上次选择
        var prefs = ConfigService.LoadPrefs();
        if (prefs != null && (prefs.Mode == "局域网" || prefs.Mode == "云端"))
        {
            _currentMode = prefs.Mode;
            DebugService.Log("MAIN", $"加载上次模式: {_currentMode}");
        }

        OnCurrentModeChanged(CurrentMode);

        // 启动时自动恢复上次连接：局域网模式已有 IP 和访问码就直接连接，
        // 云端模式由 TryLoadCloudAsync 自动登录并选中上次设备（见 RefreshDevicesAsync）
        if (IsLanMode && !string.IsNullOrWhiteSpace(LanIp) && !string.IsNullOrWhiteSpace(LanAccessCode))
        {
            DebugService.Log("MAIN", "启动时自动连接上次局域网设备");
            _ = ConnectLanAsync();
        }
    }

    partial void OnCurrentModeChanged(string value)
    {
        DebugService.Log("MAIN", $"模式切换为: {value}");
        // 记住当前选择的模式，下次启动默认打开；保留上次设备记录
        var prefs = ConfigService.LoadPrefs() ?? new AppPrefs();
        prefs.Mode = value;
        ConfigService.SavePrefs(prefs);
        if (value == "局域网")
        {
            _ = DisconnectCloudAsync();
            Devices.Clear();
            ResetStatus();
            LoadLanConfig();
        }
        else
        {
            // 切回云端时，取消局域网连接状态订阅，避免事件泄漏
            _mqttService.ConnectionStateChanged -= OnLanMqttConnectionStateChanged;
            StopVideo();
            _ = DisconnectMqttAsync();
            Devices.Clear();
            ResetStatus();
            _ = TryLoadCloudAsync();
        }
    }

    partial void OnSelectedDeviceChanged(DeviceInfo? value)
    {
        if (value == null) return;
        DebugService.Log("MAIN", $"选择设备: {value.Name} ({DebugService.Mask(value.DeviceId)})");
        IsPrinterOnline = value.Online;
        if (IsCloudMode && !string.IsNullOrEmpty(value.DeviceId))
        {
            // 记住上次选择的云端设备，下次启动自动恢复连接
            var prefs = ConfigService.LoadPrefs() ?? new AppPrefs();
            prefs.LastDeviceId = value.DeviceId;
            ConfigService.SavePrefs(prefs);
        }
        _ = LoadDeviceImageAsync(value.DisplayModel);
        ResetStatus();
        _ = DisconnectMqttAsync();
        if (IsCloudMode && !string.IsNullOrEmpty(_apiService.Uid) && !string.IsNullOrEmpty(_apiService.Token))
        {
            DebugService.Log("MAIN", "连接到云端 MQTT...");
            _ = _mqttService.ConnectCloudAsync(_apiService.Uid, _apiService.Token, _apiService.MqttHost, value.DeviceId);
        }
    }

    [RelayCommand]
    private void SwitchMode(string mode)
    {
        DebugService.Log("MAIN", $"用户切换模式: {mode}");
        CurrentMode = mode;
    }

    [RelayCommand]
    private async Task ConnectLanAsync()
    {
        DebugService.Log("MAIN", $"========== 局域网连接 ==========");
        DebugService.Log("MAIN", $"IP: {LanIp}, 访问码: {(string.IsNullOrEmpty(LanAccessCode) ? "未设置" : "已设置")}, 设备ID: {DebugService.Mask(LanDeviceId)}");

        if (string.IsNullOrWhiteSpace(LanIp) || string.IsNullOrWhiteSpace(LanAccessCode))
        {
            MessageBox.Show("请输入 IP 地址和访问码", "输入不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ConfigService.SaveLanConfig(new LanConfig { Ip = LanIp, AccessCode = LanAccessCode, DeviceId = LanDeviceId });
        LanStatus = "正在连接...";
        StopVideo();
        await DisconnectMqttAsync();

        // 先取消旧订阅再重新订阅，避免重复点击时事件处理器无限累积
        _mqttService.ConnectionStateChanged -= OnLanMqttConnectionStateChanged;
        _mqttService.ConnectionStateChanged += OnLanMqttConnectionStateChanged;
        await _mqttService.ConnectLocalAsync(LanIp, LanAccessCode, LanDeviceId);
    }

    [RelayCommand]
    private async Task DisconnectLanAsync()
    {
        DebugService.Log("MAIN", "========== 断开局域网连接 ==========");
        _mqttService.ConnectionStateChanged -= OnLanMqttConnectionStateChanged;
        StopVideo();
        await DisconnectMqttAsync();
        // 断开时清掉该设备的证书指纹：打印机换过自签名证书后重连可重新记录
        TlsPinningService.ClearPin(LanIp);
        LanStatus = "已断开";
        LanDeviceInfo = "局域网 — 未连接";
        IsPrinterOnline = false;
    }

    private void OnLanMqttConnectionStateChanged(object? sender, (bool Success, string Message) e)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            DebugService.Log("MAIN", $"局域网 MQTT 状态: {e.Success}, {e.Message}");
            if (e.Success)
            {
                LanStatus = "已连接";
                var devId = string.IsNullOrEmpty(_mqttService.DeviceId)
                    ? LanDeviceId
                    : _mqttService.DeviceId!;
                LanDeviceInfo = string.IsNullOrEmpty(devId)
                    ? $"局域网设备 — {LanIp}\n   在线"
                    : $"局域网设备 — {LanIp} (SN: {devId})\n   在线";
                MqttStatus = $"● MQTT: {e.Message}";
                IsPrinterOnline = true;
                _ = StartVideoAsync();
            }
            else
            {
                LanStatus = $"{e.Message}";
                LanDeviceInfo = "局域网 — 连接失败";
                MqttStatus = $"● MQTT: {e.Message}";
                IsPrinterOnline = false;
            }
        });
    }

    [RelayCommand]
    private async Task LoginCloudAsync()
    {
        DebugService.Log("MAIN", "用户点击登录云端按钮");
        if (CurrentMode != "云端")
        {
            MessageBox.Show("当前为局域网模式，请先切换到云端模式", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var loginWindow = new Views.LoginWindow(_apiService);
            loginWindow.Owner = System.Windows.Application.Current.MainWindow;
        DebugService.Log("MAIN", "打开登录窗口...");
        if (loginWindow.ShowDialog() == true && loginWindow.ApiService != null)
        {
            DebugService.LogSuccess("MAIN", "登录窗口返回成功");
            _apiService.Token = loginWindow.ApiService.Token;
            _apiService.Uid = loginWindow.ApiService.Uid;
            IsLoggedIn = true;
            CloudUserInfo = $"{loginWindow.UserName}  |  {_apiService.Region}";
            ConfigService.SaveToken(new AppConfig { Region = _apiService.Region, Token = _apiService.Token ?? string.Empty });
            await RefreshDevicesAsync();
        }
        else
        {
            DebugService.LogWarning("MAIN", "登录窗口返回取消或失败");
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        DebugService.Log("MAIN", "用户退出登录");
        await DisconnectMqttAsync();
        _apiService = new BambuApiService();
        IsLoggedIn = false;
        CloudUserInfo = "未登录";
        ConfigService.ClearToken();
        Devices.Clear();
        ResetStatus();
    }

    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        DebugService.Log("MAIN", "刷新设备列表...");
        if (string.IsNullOrEmpty(_apiService.Token))
        {
            DebugService.LogWarning("MAIN", "Token 为空，无法刷新设备");
            return;
        }

        try
        {
            var response = await _apiService.GetDevicesAsync();
            if (response.Message == "success")
            {
                Devices.Clear();
                foreach (var dev in response.Devices)
                    Devices.Add(dev);

                DebugService.LogSuccess("MAIN", $"设备列表刷新成功，共 {Devices.Count} 台");
                if (Devices.Count > 0)
                {
                    // 优先恢复上次选中的设备，而不是固定选择第一台
                    var lastId = ConfigService.LoadPrefs()?.LastDeviceId;
                    SelectedDevice = Devices.FirstOrDefault(d => d.DeviceId == lastId) ?? Devices[0];
                }
            }
            else
            {
                DebugService.LogWarning("MAIN", $"设备列表返回: {response.Message}");
            }
        }
        catch (Exception ex)
        {
            DebugService.LogError("MAIN", $"刷新设备列表失败: {ex.Message}");
            MessageBox.Show($"刷新设备列表失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task SendPushallAsync()
    {
        DebugService.Log("MAIN", "用户请求 pushall");
        if (!_mqttService.IsConnected)
        {
            MessageBox.Show("MQTT 未连接，无法发送请求", "未连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await _mqttService.SendPushallAsync();
        MqttStatus = "● 已发送 pushall";
        _ = Task.Run(async () =>
        {
            await Task.Delay(2000);
            Application.Current.Dispatcher.Invoke(() =>
                MqttStatus = _mqttService.IsConnected ? "● MQTT: 已连接" : "● MQTT: 已断开");
        });
    }

    [RelayCommand]
    private async Task SetChamberLightAsync(string mode)
    {
        DebugService.Log("MAIN", $"用户控制腔内灯: {mode}");
        if (!IsLanMode || !_mqttService.IsConnected)
        {
            UpdateChamberLight("未连接");
            return;
        }

        var ok = await _mqttService.SetChamberLightAsync(mode);
        if (!ok)
        {
            UpdateChamberLight("发送失败");
            return;
        }

        // 立即在开关旁显示结果，不等设备回包（部分固件不上报灯状态）
        switch (mode)
        {
            case "on": UpdateChamberLight("已开"); break;
            case "off": UpdateChamberLight("已关"); break;
            default: UpdateChamberLight("闪烁中"); break;
        }
    }

    [RelayCommand]
    private void ToggleDebug()
    {
        DebugMode = !DebugMode;
        DebugService.Log("MAIN", $"调试模式: {(DebugMode ? "开启" : "关闭")}");
    }

    [RelayCommand]
    private void ShowVideoPopup()
    {
        DebugService.Log("MAIN", "弹出视频窗口");
        if (VideoFrame == null)
        {
            MessageBox.Show("当前还没有视频画面，请先连接局域网打印机。", "暂无画面",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 已打开就直接激活，避免重复开窗后多个窗口同时抢帧
        if (_videoPopup is { IsVisible: true })
        {
            _videoPopup.Activate();
            return;
        }

        // 只传「第一帧」用于立即出画面，后续帧由 OnVideoFrameReceived -> UpdateFrame 持续推送
        var popup = new Views.VideoPopupWindow(VideoFrame)
        {
            Owner = Application.Current.MainWindow
        };
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_videoPopup, popup)) _videoPopup = null;
        };
        _videoPopup = popup;
        popup.Show();
    }

    private void OnMqttConnectionStateChanged(object? sender, (bool Success, string Message) e)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            DebugService.Log("MAIN", $"MQTT 状态变更: {e.Success}, {e.Message}");
            MqttStatus = $"● MQTT: {e.Message}";
            if (!IsLanMode)
                IsPrinterOnline = e.Success;
        });
    }

    private void OnMqttStatusReceived(object? sender, PrinterStatus status)
    {
        Application.Current.Dispatcher.Invoke(() => UpdateStatus(status));
    }

    private void UpdateStatus(PrinterStatus status)
    {
        var model = IsValidString(status.DeviceModelName) ? status.DeviceModelName
                  : IsValidString(status.DeviceProductName) ? status.DeviceProductName
                  : "";
        if (!string.IsNullOrEmpty(model) && PrinterModel != model)
        {
            PrinterModel = model;
            // 注意 && 优先级高于 ||，原写法少了括号；统一用忽略大小写判断
            var noChamberAux = model.Contains("A1", StringComparison.OrdinalIgnoreCase)
                               && !model.Contains("X1", StringComparison.OrdinalIgnoreCase)
                               && !model.Contains("P1", StringComparison.OrdinalIgnoreCase);
            ShowChamber = !noChamberAux;
            ShowAuxFans = !noChamberAux;
            DebugService.Log("MAIN", $"检测到打印机型号: {model}，腔体/辅扇显示: {ShowChamber}");
        }

        var print = status.Print;
        if (print == null) return;

        // 仅当获取到有效数据时才更新，否则保留原有信息
        // 注意：需同时排除值为字符串 "null" 的情况
        if (IsValidString(print.GcodeState))
        {
            PrintState = print.GcodeState switch
            {
                "IDLE" => "待机",
                "RUNNING" => "打印中",
                "PAUSE" => "暂停",
                "FINISH" => "完成",
                "FAILED" => "失败",
                "PREPARE" => "准备中",
                "SLICING" => "切片中",
                "INIT" => "初始化中",
                _ => print.GcodeState
            };
        }

        if (IsValidString(print.SubtaskName))
            TaskName = print.SubtaskName;

        if (print.McPercent.HasValue)
        {
            Progress = $"{print.McPercent.Value}%";
            ProgressPercent = print.McPercent.Value;
        }

        if (print.McRemainingTime.HasValue)
        {
            var rem = print.McRemainingTime.Value;
            RemainingTime = rem > 0 ? $"{rem / 60}h {rem % 60}m" : "0m";
            if (rem > 0)
            {
                var now = DateTime.Now;
                var end = now.AddMinutes(rem);
                EndTime = $"{end:HH:mm}";
            }
            else EndTime = "-";
        }

        if (print.LayerNum.HasValue && print.TotalLayerNum.HasValue)
            LayerInfo = $"{print.LayerNum.Value} / {print.TotalLayerNum.Value}";
        else if (print.LayerNum.HasValue)
            LayerInfo = print.LayerNum.Value.ToString();

        if (print.NozzleTemper.HasValue)
        {
            // 如果本次有目标温度且有效则更新缓存，否则沿用上次缓存值
            if (print.NozzleTargetTemper.HasValue && print.NozzleTargetTemper.Value > 0)
                _lastNozzleTarget = print.NozzleTargetTemper.Value;

            NozzleDisplay = _lastNozzleTarget > 0
                ? $"{print.NozzleTemper.Value:F1} / {_lastNozzleTarget:F1} °C"
                : $"{print.NozzleTemper.Value:F1} °C";
        }

        if (print.BedTemper.HasValue)
        {
            // 如果本次有目标温度且有效则更新缓存，否则沿用上次缓存值
            if (print.BedTargetTemper.HasValue && print.BedTargetTemper.Value > 0)
                _lastBedTarget = print.BedTargetTemper.Value;

            BedDisplay = _lastBedTarget > 0
                ? $"{print.BedTemper.Value:F1} / {_lastBedTarget:F1} °C"
                : $"{print.BedTemper.Value:F1} °C";
        }

        if (print.ChamberTemper.HasValue)
            ChamberTemp = $"{print.ChamberTemper.Value:F1}°C";

        if (IsValidString(print.CoolingFanSpeed))
            CoolingFan = print.CoolingFanSpeed;

        if (IsValidString(print.BigFan1Speed))
            AuxFan1 = print.BigFan1Speed;

        if (IsValidString(print.BigFan2Speed))
            AuxFan2 = print.BigFan2Speed;

        if (IsValidString(print.HeatbreakFanSpeed))
            HeatbreakFan = print.HeatbreakFanSpeed;

        if (IsValidString(print.WifiSignal))
            WifiSignal = $"{print.WifiSignal}";

        // 腔内灯状态（较新固件会上报 lights_report）
        var light = print.LightsReport?.FirstOrDefault(l =>
            string.Equals(l.Node, "chamber_light", StringComparison.OrdinalIgnoreCase));
        if (light != null && IsValidString(light.Mode))
        {
            switch (light.Mode.ToLowerInvariant())
            {
                case "on": UpdateChamberLight("已开"); break;
                case "off": UpdateChamberLight("已关"); break;
                default: UpdateChamberLight("闪烁中"); break;
            }
        }

        var speedRaw = print.SpeedLvl ?? print.SpdLvl;
        if (speedRaw.HasValue)
        {
            SpeedLevel = speedRaw.Value switch
            {
                1 => "静音",
                2 => "正常",
                3 => "运动",
                4 => "狂暴",
                _ => speedRaw.Value.ToString()
            };
        }

        if (print.SdCard.HasValue)
            SdCard = print.SdCard.Value ? "已插入" : "未插入";

        if (print.Ams?.AmsUnits != null && print.Ams.AmsUnits.Count > 0)
        {
            var lines = new System.Text.StringBuilder();
            foreach (var ams in print.Ams.AmsUnits)
            {
                var humidity = IsValidString(ams.Humidity) ? ams.Humidity : "-";
                var temp = IsValidString(ams.Temp) ? ams.Temp : "-";
                lines.AppendLine($"AMS {ams.Id}: 湿度 {humidity} | 温度 {temp}°C");
                if (ams.Trays != null)
                    foreach (var tray in ams.Trays)
                    {
                        var trayType = IsValidString(tray.TrayType) ? tray.TrayType : "空";
                        var trayColor = IsValidString(tray.TrayColor) ? tray.TrayColor : "-";
                        lines.AppendLine($"  料盘 {tray.Id}: {trayType} ({trayColor})");
                    }
            }
            AmsInfo = lines.ToString().TrimEnd();
        }
        // 如果 AMS 数据为 null，保留原有 AmsInfo 不变

        RawJson = JsonSerializer.Serialize(status, new JsonSerializerOptions { WriteIndented = true });
    }

    private async Task StartVideoAsync()
    {
        try
        {
            DebugService.Log("VIDEO", "启动视频流...");
            if (string.IsNullOrEmpty(LanIp) || string.IsNullOrEmpty(LanAccessCode))
            {
                DebugService.LogWarning("VIDEO", "IP 或访问码为空，无法启动视频");
                return;
            }

            // 防重入：已有正在运行的视频流，或正在启动过程中时，直接跳过，避免重复启动把旧流杀掉
            if (_videoService is { IsRunning: true } || _isVideoStarting)
            {
                DebugService.Log("VIDEO", "视频流已在运行或正在启动，跳过重复启动");
                return;
            }

            _isVideoStarting = true;
            StopVideo();

            _videoService = new VideoStreamService(LanIp, LanAccessCode);
            _videoService.FrameReceived += OnVideoFrameReceived;

            if (await _videoService.ConnectAsync())
            {
                DebugService.LogSuccess("VIDEO", "视频流连接成功");
                _videoService.Start();
            }
            else
            {
                DebugService.LogError("VIDEO", "视频流连接失败");
                StopVideo();
            }
        }
        catch (Exception ex)
        {
            // 视频流失败绝不影响其他功能（MQTT 连接、状态显示等），仅记录日志并清理
            DebugService.LogError("VIDEO", $"视频流启动异常: {ex.Message}");
            StopVideo();
        }
        finally
        {
            _isVideoStarting = false;
        }
    }

    private void OnVideoFrameReceived(object? sender, BitmapImage frame)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        // 只保留最新帧，并且同一时刻只允许一个待处理的 UI 更新。
        // 原来的同步 Dispatcher.Invoke 会阻塞接收线程，帧率高时还会让画面「卡住」。
        lock (_frameLock)
        {
            _pendingFrame = frame;
            if (_frameUpdateQueued) return;
            _frameUpdateQueued = true;
        }

        dispatcher.BeginInvoke(new Action(FlushVideoFrame), DispatcherPriority.Render);
    }

    private void FlushVideoFrame()
    {
        BitmapImage? frame;
        lock (_frameLock)
        {
            frame = _pendingFrame;
            _pendingFrame = null;
            _frameUpdateQueued = false;
        }
        if (frame == null) return;

        // 主窗口靠绑定刷新，弹出窗口需要显式推帧，两者共用同一帧对象
        VideoFrame = frame;
        _videoPopup?.UpdateFrame(frame);
    }

    private void StopVideo()
    {
        DebugService.Log("VIDEO", "停止视频流");
        if (_videoService != null)
        {
            _videoService.FrameReceived -= OnVideoFrameReceived;
            _videoService.Dispose();
        }
        _videoService = null;
        lock (_frameLock) { _pendingFrame = null; }
        VideoFrame = null;
        _videoPopup?.ClearFrame();
    }

    private async Task LoadDeviceImageAsync(string modelName)
    {
        DeviceImageText = string.Empty;
        HasDeviceImage = false;
        DeviceImage = null;

        if (string.IsNullOrEmpty(modelName))
        {
            DeviceImageText = "未知设备";
            return;
        }

        var imgDir = Path.Combine(AppContext.BaseDirectory, "图片库");
        if (!Directory.Exists(imgDir))
        {
            DeviceImageText = "未知设备";
            return;
        }

        var key = modelName.ToLower().Replace(" ", "").Replace("-", "");
        var files = Directory.GetFiles(imgDir, "*.png");
        string? matchedPath = null;

        for (int i = key.Length; i > 0; i--)
        {
            var prefix = key[..i];
            matchedPath = files.FirstOrDefault(f =>
                Path.GetFileNameWithoutExtension(f).ToLower() == prefix);
            if (matchedPath != null) break;
        }

        if (matchedPath != null)
        {
            try
            {
                await Task.Run(() =>
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(matchedPath);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        DeviceImage = bitmap;
                        HasDeviceImage = true;
                    });
                });
            }
            catch
            {
                DeviceImageText = "未知设备";
            }
        }
        else
        {
            DeviceImageText = "未知设备";
        }
    }

    private async Task DisconnectCloudAsync()
    {
        await _mqttService.DisconnectAsync();
    }

    private async Task DisconnectMqttAsync()
    {
        DebugService.Log("MAIN", "断开 MQTT 连接");
        await _mqttService.DisconnectAsync();
        MqttStatus = "● MQTT: 未连接";
        IsPrinterOnline = false;
    }

    private async Task TryLoadCloudAsync()
    {
        DebugService.Log("MAIN", "尝试自动加载云端配置...");
        var saved = ConfigService.LoadToken();
        if (saved == null)
        {
            DebugService.Log("MAIN", "没有保存的云端配置");
            return;
        }

        DebugService.Log("MAIN", $"找到保存的配置，区域: {saved.Region}");
        _apiService = new BambuApiService(saved.Region);
        _apiService.Token = saved.Token;
        try
        {
            var profile = await _apiService.GetProfileAsync();
            _apiService.Uid = profile.Uid;
            IsLoggedIn = true;
            CloudUserInfo = $"{profile.Name}  |  {saved.Region}";
            DebugService.LogSuccess("MAIN", $"自动登录成功: {profile.Name}");
            await RefreshDevicesAsync();
        }
        catch (Exception ex)
        {
            DebugService.LogError("MAIN", $"自动登录失败: {ex.Message}");
            CloudUserInfo = "未登录";
            IsLoggedIn = false;
        }
    }

    private void LoadLanConfig()
    {
        DebugService.Log("MAIN", "加载局域网配置...");
        var saved = ConfigService.LoadLanConfig();
        if (saved != null)
        {
            LanIp = saved.Ip;
            LanAccessCode = saved.AccessCode;
            LanDeviceId = saved.DeviceId;
            LanStatus = "已加载保存的配置";
            DebugService.Log("MAIN", $"已加载配置: {saved.Ip}, 设备ID: {DebugService.Mask(saved.DeviceId)}");
        }
        else
        {
            DebugService.Log("MAIN", "没有保存的局域网配置");
        }
    }

    /// <summary>
    /// 判断字符串是否为有效值（非 null、非空、非字符串 "null"）
    /// </summary>
    private static bool IsValidString([NotNullWhen(true)] string? value) =>
        !string.IsNullOrEmpty(value) &&
        !value.Equals("null", StringComparison.OrdinalIgnoreCase);

    private void ResetStatus()
    {
        PrintState = TaskName = Progress = RemainingTime = EndTime = LayerInfo =
        NozzleDisplay = BedDisplay = ChamberTemp = CoolingFan = AuxFan1 = AuxFan2 =
        HeatbreakFan = WifiSignal = SpeedLevel = SdCard = "N/A";
        ProgressPercent = 0;
        AmsInfo = "无 AMS";
        UpdateChamberLight("—");
        RawJson = "{}";
        _lastNozzleTarget = 0;
        _lastBedTarget = 0;
    }

    public void Dispose()
    {
        DebugService.Log("MAIN", "应用程序关闭，清理资源");
        _mqttService.ConnectionStateChanged -= OnLanMqttConnectionStateChanged;
        StopVideo();
        _videoPopup?.Close();
        _videoPopup = null;
        // Dispose 内部会同步完成断开（带超时保护），不再 fire-and-forget
        _mqttService.Dispose();
    }
}
