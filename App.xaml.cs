using System.Windows;
using BambuMonitor.Services;

namespace BambuMonitor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DebugService.InitializeConsole();
        DebugService.Log("APP", "应用程序启动");
        base.OnStartup(e);
    }
}
