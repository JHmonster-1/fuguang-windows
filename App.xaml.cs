using System.Threading;
using System.Windows;
using Fuguang.Spike.Services;

namespace Fuguang.Spike;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DiagnosticLog.Write($"应用启动，参数：{string.Join(' ', e.Args)}");

        _singleInstanceMutex = new Mutex(true, "FuguangSpike.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            DiagnosticLog.Write("检测到重复实例，准备退出。");
            MessageBox.Show("浮光技术 Spike 已在运行。请从系统托盘打开。", "浮光", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var diagnosticsMode = e.Args.Contains("--diagnostics", StringComparer.OrdinalIgnoreCase);
        DiagnosticLog.Write($"诊断模式：{diagnosticsMode}");
        var mainWindow = new MainWindow(diagnosticsMode);
        MainWindow = mainWindow;
        mainWindow.Show();
        DiagnosticLog.Write("已调用主窗口 Show。");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
