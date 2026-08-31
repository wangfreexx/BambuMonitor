using System.Windows;
using BambuMonitor.Models;
using BambuMonitor.Services;

namespace BambuMonitor.Views;

public partial class LoginWindow : Window
{
    public BambuApiService? ApiService { get; private set; }
    public string UserName { get; private set; } = string.Empty;

    private string? _currentEmail;
    private string? _currentPassword;
    private string? _currentRegion;

    // 验证码倒计时
    private System.Timers.Timer? _countdownTimer;
    private int _countdownSeconds;

    public LoginWindow(BambuApiService existingService)
    {
        InitializeComponent();
        ApiService = existingService;
        DebugService.Log("LOGIN", "登录窗口已打开");

        // 登录模式切换事件（XAML 中 wired 会导致 InitializeComponent 前触发空引用）
        PasswordModeRadio.Checked += OnLoginModeChanged;
        CodeModeRadio.Checked += OnLoginModeChanged;

        // 支持回车键提交
        PasswordBox.KeyDown += (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
                LoginButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, LoginButton));
        };
        CodeTextBox.KeyDown += (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
                LoginButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, LoginButton));
        };
    }

    private void OnLoginModeChanged(object? sender, RoutedEventArgs e)
    {
        if (PasswordPanel == null || CodePanel == null) return;
        var isPasswordMode = PasswordModeRadio.IsChecked == true;
        PasswordPanel.Visibility = isPasswordMode ? Visibility.Visible : Visibility.Collapsed;
        CodePanel.Visibility = isPasswordMode ? Visibility.Collapsed : Visibility.Visible;
        if (StatusText != null) StatusText.Text = "";
    }

    // ======== 发送验证码 ========
    private async void OnSendCodeClick(object sender, RoutedEventArgs e)
    {
        var email = CodeEmailTextBox.Text.Trim();
        if (string.IsNullOrEmpty(email))
        {
            StatusText.Text = "请输入邮箱 / 手机号";
            return;
        }

        var regionItem = RegionCombo.SelectedItem as System.Windows.Controls.ComboBoxItem;
        var region = regionItem?.Content?.ToString()?.Replace("System.Windows.Controls.ComboBoxItem: ", "") ?? "全球 (Global)";

        SendCodeButton.IsEnabled = false;
        SendCodeButton.Content = "发送中...";
        StatusText.Text = "";

        try
        {
            var api = new BambuApiService(region);
            var result = await api.requestverifycodeAsync(email);

            if (result == 1)
            {
                StatusText.Foreground = System.Windows.Media.Brushes.Green;
                StatusText.Text = "✅ 验证码已发送";
                StartCodeCountdown();
            }
            else
            {
                StatusText.Foreground = System.Windows.Media.Brushes.Red;
                StatusText.Text = "发送失败，请重试";
                SendCodeButton.IsEnabled = true;
                SendCodeButton.Content = "📨 发送验证码";
            }
        }
        catch (Exception ex)
        {
            StatusText.Foreground = System.Windows.Media.Brushes.Red;
            StatusText.Text = $"发送失败: {ex.Message}";
            DebugService.LogError("LOGIN", $"发送验证码异常: {ex.Message}");
            SendCodeButton.IsEnabled = true;
            SendCodeButton.Content = "📨 发送验证码";
        }
    }

    private void StartCodeCountdown()
    {
        _countdownSeconds = 60;
        CodeCountdown.Text = $"{_countdownSeconds} 秒后可重新发送";
        SendCodeButton.IsEnabled = false;
        SendCodeButton.Content = "发送中...";

        _countdownTimer?.Stop();
        _countdownTimer?.Dispose();
        _countdownTimer = new System.Timers.Timer(1000);
        _countdownTimer.Elapsed += (s, args) =>
        {
            Dispatcher.Invoke(() =>
            {
                _countdownSeconds--;
                if (_countdownSeconds > 0)
                {
                    CodeCountdown.Text = $"{_countdownSeconds} 秒后可重新发送";
                }
                else
                {
                    CodeCountdown.Text = "";
                    SendCodeButton.IsEnabled = true;
                    SendCodeButton.Content = "📨 发送验证码";
                    _countdownTimer?.Stop();
                }
            });
        };
        _countdownTimer.Start();
    }

    // ======== 登录 ========
    private async void OnLoginClick(object sender, RoutedEventArgs e)
    {
        var regionItem = RegionCombo.SelectedItem as System.Windows.Controls.ComboBoxItem;
        var region = regionItem?.Content?.ToString()?.Replace("System.Windows.Controls.ComboBoxItem: ", "") ?? "全球 (Global)";
        _currentRegion = region;

        if (PasswordModeRadio.IsChecked == true)
            await LoginWithPasswordAsync(region);
        else
            await LoginWithCodeAsync(region);
    }

    private async Task LoginWithPasswordAsync(string region)
    {
        var email = PwdEmailTextBox.Text.Trim();
        var password = PasswordBox.Password;

        _currentEmail = email;
        _currentPassword = password;

        DebugService.Log("LOGIN", $"========== 密码登录 ==========");
        DebugService.Log("LOGIN", $"账号: {email}, 区域: {region}");

        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
        {
            StatusText.Text = "请输入账号和密码";
            return;
        }

        LoginButton.IsEnabled = false;
        LoginButton.Content = "登录中...";
        StatusText.Text = "";

        try
        {
            ApiService = new BambuApiService(region);
            var result = await ApiService.LoginAsync(email, password);

            if (result.LoginType == "verifyCode")
            {
                DebugService.Log("LOGIN", "需要验证码，打开验证码输入窗口");
                await AskForCodeAsync(email);
            }
            else if (!string.IsNullOrEmpty(result.AccessToken))
            {
                DebugService.LogSuccess("LOGIN", "直接登录成功");
                ApiService.Token = result.AccessToken;
                await FinishLoginAsync();
            }
            else
            {
                StatusText.Text = result.Message ?? "登录失败";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"{ex.GetType().Name}: {ex.Message}";
            DebugService.LogError("LOGIN", $"登录异常: {ex.Message}");
        }
        finally
        {
            LoginButton.IsEnabled = true;
            LoginButton.Content = "登 录";
        }
    }

    private async Task LoginWithCodeAsync(string region)
    {
        var email = CodeEmailTextBox.Text.Trim();
        var code = CodeTextBox.Text.Trim();

        _currentEmail = email;

        DebugService.Log("LOGIN", $"========== 验证码登录 ==========");
        DebugService.Log("LOGIN", $"账号: {email}, 区域: {region}");

        if (string.IsNullOrEmpty(email))
        {
            StatusText.Text = "请输入邮箱 / 手机号";
            return;
        }
        if (string.IsNullOrEmpty(code))
        {
            StatusText.Text = "请输入验证码";
            return;
        }

        LoginButton.IsEnabled = false;
        LoginButton.Content = "登录中...";
        StatusText.Text = "";

        try
        {
            ApiService = new BambuApiService(region);
            var result = await ApiService.LoginWithCodeAsync(email, code);

            if (!string.IsNullOrEmpty(result.AccessToken))
            {
                DebugService.LogSuccess("LOGIN", "验证码登录成功");
                ApiService.Token = result.AccessToken;
                await FinishLoginAsync();
            }
            else
            {
                StatusText.Text = result.Message ?? "验证码错误或已过期";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"{ex.GetType().Name}: {ex.Message}";
            DebugService.LogError("LOGIN", $"验证码登录异常: {ex.Message}");
        }
        finally
        {
            LoginButton.IsEnabled = true;
            LoginButton.Content = "登 录";
        }
    }

    // ======== 验证码弹窗（密码模式下需要验证码时使用） ========
    private async Task AskForCodeAsync(string email)
    {
        DebugService.Log("LOGIN", "准备打开验证码输入窗口...");

        var codeWindow = new Window
        {
            Title = "输入验证码",
            Width = 400,
            Height = 280,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Background = System.Windows.Media.Brushes.White,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei, Segoe UI, Arial")
        };

        var grid = new System.Windows.Controls.Grid();
        grid.Margin = new Thickness(25);
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });

        // 提示文字
        var prompt = new System.Windows.Controls.TextBlock
        {
            Text = $"验证码理论上已发送到 {email}\n请输入6位验证码:",
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = System.Windows.Media.Brushes.Gray,
            TextWrapping = System.Windows.TextWrapping.Wrap
        };
        System.Windows.Controls.Grid.SetRow(prompt, 0);
        grid.Children.Add(prompt);

        // 验证码输入框
        var codeBox = new System.Windows.Controls.TextBox
        {
            FontSize = 20,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Width = 140,
            TextAlignment = System.Windows.TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(8, 6, 8, 6),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(189, 189, 189)),
            BorderThickness = new Thickness(1)
        };
        System.Windows.Controls.Grid.SetRow(codeBox, 1);
        grid.Children.Add(codeBox);

        // 状态提示
        var codeStatus = new System.Windows.Controls.TextBlock
        {
            Text = "",
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = System.Windows.Media.Brushes.Red,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        System.Windows.Controls.Grid.SetRow(codeStatus, 2);
        grid.Children.Add(codeStatus);

        // 按钮区域
        var btnPanel = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };

        var confirmBtn = new System.Windows.Controls.Button
        {
            Content = "确 认",
            Width = 90,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(63, 81, 181)),
            Foreground = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            FontSize = 14,
            Cursor = System.Windows.Input.Cursors.Hand,
            Margin = new Thickness(0, 0, 10, 0)
        };

        var resendBtn = new System.Windows.Controls.Button
        {
            Content = "重新发送",
            Width = 90,
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(63, 81, 181)),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(63, 81, 181)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            FontSize = 13,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btnPanel.Children.Add(confirmBtn);
        btnPanel.Children.Add(resendBtn);
        System.Windows.Controls.Grid.SetRow(btnPanel, 3);
        grid.Children.Add(btnPanel);

        // 倒计时提示
        var countdownText = new System.Windows.Controls.TextBlock
        {
            Text = "",
            FontSize = 11,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = System.Windows.Media.Brushes.Gray,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        System.Windows.Controls.Grid.SetRow(countdownText, 4);
        grid.Children.Add(countdownText);

        codeWindow.Content = grid;
        codeWindow.Loaded += (s, e) => 
        {
            DebugService.Log("LOGIN", "验证码窗口已显示");
            codeBox.Focus();
        };

        bool verificationCompleted = false;
        System.Timers.Timer? countdownTimer = null;
        int countdownSeconds = 30;

        // 开始倒计时
        countdownText.Text = $"{countdownSeconds} 秒后可重新发送";
        resendBtn.IsEnabled = false;
        countdownTimer = new System.Timers.Timer(1000);
        countdownTimer.Elapsed += (s, e) =>
        {
            Dispatcher.Invoke(() =>
            {
                countdownSeconds--;
                if (countdownSeconds > 0)
                {
                    countdownText.Text = $"{countdownSeconds} 秒后可重新发送";
                }
                else
                {
                    countdownText.Text = "";
                    resendBtn.IsEnabled = true;
                    countdownTimer?.Stop();
                }
            });
        };
        countdownTimer.Start();

        // 确认按钮
        confirmBtn.Click += async (s, ev) =>
        {
            var code = codeBox.Text.Trim();
            if (string.IsNullOrEmpty(code))
            {
                codeStatus.Text = "请输入验证码";
                return;
            }
            if (code.Length != 6 || !code.All(char.IsDigit))
            {
                codeStatus.Text = "验证码应为6位数字";
                return;
            }

            DebugService.Log("LOGIN", $"输入验证码: {code}");
            confirmBtn.IsEnabled = false;
            confirmBtn.Content = "验证中...";
            codeStatus.Text = "";

            try
            {
                DebugService.Log("LOGIN", "正在验证验证码...");
                var result = await ApiService!.LoginWithCodeAsync(email, code);

                if (!string.IsNullOrEmpty(result.AccessToken))
                {
                    DebugService.LogSuccess("LOGIN", "验证码验证成功");
                    ApiService.Token = result.AccessToken;
                    verificationCompleted = true;
                    countdownTimer?.Stop();
                    codeWindow.Close();
                    await FinishLoginAsync();
                }
                else
                {
                    var msg = result.Message ?? "验证码错误或已过期";
                    codeStatus.Text = msg;
                    DebugService.LogError("LOGIN", $"验证码失败: {msg}");
                    confirmBtn.IsEnabled = true;
                    confirmBtn.Content = "确 认";
                }
            }
            catch (Exception ex)
            {
                var errorMsg = $"{ex.GetType().Name}: {ex.Message}";
                codeStatus.Text = errorMsg;
                DebugService.LogError("LOGIN", $"验证码异常: {errorMsg}");
                confirmBtn.IsEnabled = true;
                confirmBtn.Content = "确 认";
            }
        };

        // 返回重试按钮 - 关闭验证码窗口，让用户重新登录
        // 重新发送按钮
        resendBtn.Click += async (s, ev) =>
        {
            DebugService.Log("LOGIN", "用户点击重新发送验证码");
            resendBtn.IsEnabled = false;
            resendBtn.Content = "发送中...";
            codeStatus.Text = "";

            try
            {
                // 重新调用登录接口触发验证码发送
                var result = await ApiService!.requestverifycodeAsync(email);

                if (result == 1)
                {
                    DebugService.LogSuccess("LOGIN", "重新触发验证码发送成功");
                    codeStatus.Foreground = System.Windows.Media.Brushes.Green;
                    codeStatus.Text = "验证码已重新发送";

                    // 重置倒计时
                    countdownSeconds = 30;
                    countdownText.Text = $"{countdownSeconds} 秒后可重新发送";
                    countdownTimer?.Start();
                }
                else
                {
                    codeStatus.Foreground = System.Windows.Media.Brushes.Red;
                    codeStatus.Text = "发送失败，请重试";
                    resendBtn.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                codeStatus.Foreground = System.Windows.Media.Brushes.Red;
                codeStatus.Text = $"发送失败: {ex.Message}";
                DebugService.LogError("LOGIN", $"重发验证码异常: {ex.Message}");
                resendBtn.IsEnabled = true;
            }
            finally
            {
                resendBtn.Content = "重新发送";
            }
        };

        // 支持回车键提交
        codeBox.KeyDown += (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                confirmBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, confirmBtn));
            }
        };

        DebugService.Log("LOGIN", "显示验证码窗口 (ShowDialog)...");
        codeWindow.ShowDialog();
        countdownTimer?.Stop();
        countdownTimer?.Dispose();
        DebugService.Log("LOGIN", $"验证码窗口已关闭，验证结果: {(verificationCompleted ? "成功" : "取消/失败")}");
    }

    private async Task FinishLoginAsync()
    {
        DebugService.Log("LOGIN", "正在获取用户信息...");
        try
        {
            var profile = await ApiService!.GetProfileAsync();
            ApiService.Uid = profile.Uid;
            UserName = profile.Name;
            DebugService.LogSuccess("LOGIN", $"登录流程完成，用户: {UserName}, UID: {profile.Uid}");
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            var msg = $"获取用户信息失败: {ex.GetType().Name}: {ex.Message}";
            StatusText.Text = msg;
            DebugService.LogError("LOGIN", msg);
            if (ex.InnerException != null)
                DebugService.LogError("LOGIN", $"内部异常: {ex.InnerException.Message}");
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DebugService.Log("LOGIN", "用户取消登录");
        DialogResult = false;
        Close();
    }
}
