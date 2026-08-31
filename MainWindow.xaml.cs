using System.Windows;
using System.Windows.Controls;
using BambuMonitor.ViewModels;

namespace BambuMonitor;

public partial class MainWindow : Window
{
    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 绑定局域网密码框
        if (LanPasswordBox != null)
        {
            LanPasswordBox.PasswordChanged += (s, ev) =>
            {
                ViewModel.LanAccessCode = LanPasswordBox.Password;
            };
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        ViewModel.Dispose();
    }
}
