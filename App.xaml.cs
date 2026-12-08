using System.Threading;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Windows;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterNativeLibraryResolver();
        DiagnosticLog.Write($"应用启动，参数：{string.Join(' ', e.Args)}");

        _singleInstanceMutex = new Mutex(true, "JiyongSpike.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            DiagnosticLog.Write("检测到重复实例，准备退出。");
            MessageBox.Show("即用技术 Spike 已在运行。请从系统托盘打开。", "即用", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var diagnosticsMode = e.Args.Contains("--diagnostics", StringComparer.OrdinalIgnoreCase);
        DiagnosticLog.Write($"诊断模式：{diagnosticsMode}");
        var mainWindow = new MainWindow(diagnosticsMode);
        MainWindow = mainWindow;
        mainWindow.Show();
        DiagnosticLog.Write("已调用主窗口 Show。");
        _ = ConfigureSnipLiteAsync();
        _ = WarmUpEverythingRuntimeAsync();
    }

    private static async Task ConfigureSnipLiteAsync()
    {
        try
        {
            SnipLiteSettingsService.EnsureInitialized();
            await SnipLiteSettingsService.ReloadRunningAsync();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"初始化截图组件设置失败：{error.GetType().Name}。");
        }
    }

    private static async Task WarmUpEverythingRuntimeAsync()
    {
        try
        {
            await EverythingRuntimeService.Shared.EnsureRunningAsync();
            DiagnosticLog.Write("Everything 文件搜索运行环境已就绪。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"Everything 文件搜索运行环境预热失败：{error}");
        }
    }

    private static void RegisterNativeLibraryResolver()
    {
        var wrapperAssemblyPath = Path.Combine(AppContext.BaseDirectory, "ZXingCpp.dll");
        if (!File.Exists(wrapperAssemblyPath))
        {
            throw new FileNotFoundException("未找到二维码原生识别包装程序集。", wrapperAssemblyPath);
        }

        var wrapperAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(wrapperAssemblyPath);
        NativeLibrary.SetDllImportResolver(
            wrapperAssembly,
            (libraryName, _, _) =>
            {
                if (!string.Equals(libraryName, "ZXing", StringComparison.OrdinalIgnoreCase))
                {
                    return IntPtr.Zero;
                }

                var nativeLibraryPath = Path.Combine(AppContext.BaseDirectory, "ZXingNative.dll");
                return File.Exists(nativeLibraryPath)
                    ? NativeLibrary.Load(nativeLibraryPath)
                    : IntPtr.Zero;
            });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
