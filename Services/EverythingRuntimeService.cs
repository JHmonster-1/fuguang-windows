using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Jiyong.Spike.Services;

public sealed class EverythingRuntimeService
{
    private const string IpcWindowClass = "EVERYTHING_TASKBAR_NOTIFICATION";
    private const string EngineRelativePath = "Everything\\Everything.exe";
    private const string RuntimeDirectoryName = "Everything";
    private const string ConfigFileName = "Everything.ini";
    private const string DatabaseFileName = "Everything.db";
    private const string ManagedRuntimeMarkerName = "managed-runtime.marker";
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(8);
    private readonly SemaphoreSlim _startupLock = new(1, 1);

    public static EverythingRuntimeService Shared { get; } = new();

    public bool IsIpcAvailable()
    {
        return NativeMethods.FindWindow(IpcWindowClass, null) != IntPtr.Zero;
    }

    public async Task EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        if (IsIpcAvailable())
        {
            return;
        }

        await _startupLock.WaitAsync(cancellationToken);
        try
        {
            if (IsIpcAvailable())
            {
                return;
            }

            var enginePath = Path.Combine(AppContext.BaseDirectory, EngineRelativePath);
            if (!File.Exists(enginePath))
            {
                throw new EverythingUnavailableException(
                    "即用内置的文件搜索组件缺失，请重新安装即用。",
                    new FileNotFoundException("未找到内置 Everything 运行文件。", enginePath));
            }

            var runtimeDirectory = GetRuntimeDirectory();
            Directory.CreateDirectory(runtimeDirectory);
            var configPath = Path.Combine(runtimeDirectory, ConfigFileName);
            var databasePath = Path.Combine(runtimeDirectory, DatabaseFileName);
            WriteManagedConfig(configPath, databasePath);

            var startInfo = new ProcessStartInfo
            {
                FileName = enginePath,
                WorkingDirectory = Path.GetDirectoryName(enginePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("-config");
            startInfo.ArgumentList.Add(configPath);
            startInfo.ArgumentList.Add("-db");
            startInfo.ArgumentList.Add(databasePath);
            startInfo.ArgumentList.Add("-startup");

            var process = Process.Start(startInfo);
            if (process is null)
            {
                throw new EverythingUnavailableException(
                    "无法启动即用内置的文件搜索组件，请重新安装即用。",
                    new InvalidOperationException("Process.Start 未返回进程实例。"));
            }

            await File.WriteAllTextAsync(
                Path.Combine(runtimeDirectory, ManagedRuntimeMarkerName),
                $"Everything 1.4.1.1032{Environment.NewLine}{DateTimeOffset.UtcNow:O}",
                Encoding.UTF8,
                cancellationToken);

            var deadline = DateTime.UtcNow + StartupTimeout;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsIpcAvailable())
                {
                    DiagnosticLog.Write($"内置 Everything 已启动，进程 ID：{process.Id}。");
                    return;
                }

                if (process.HasExited)
                {
                    break;
                }

                await Task.Delay(100, cancellationToken);
            }

            throw new EverythingUnavailableException(
                "即用内置文件搜索组件启动失败，请重新安装即用；若问题持续，请检查 Everything 服务是否可用。",
                new TimeoutException("等待 Everything IPC 就绪超时。"));
        }
        catch (EverythingUnavailableException)
        {
            throw;
        }
        catch (UnauthorizedAccessException error)
        {
            throw new EverythingUnavailableException(
                "无法初始化本地文件索引，请检查当前账户权限后重试。",
                error);
        }
        catch (Exception error)
        {
            throw new EverythingUnavailableException(
                "即用内置文件搜索组件启动失败，请重新安装即用。",
                error);
        }
        finally
        {
            _startupLock.Release();
        }
    }

    private static string GetRuntimeDirectory()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "JiyongSpike",
            RuntimeDirectoryName);
    }

    private static void WriteManagedConfig(string configPath, string databasePath)
    {
        var escapedDatabaseDirectory = Path.GetDirectoryName(databasePath) ?? GetRuntimeDirectory();
        var contents = string.Join(
            Environment.NewLine,
            "[Everything]",
            "app_data=1",
            "run_in_background=1",
            "show_tray_icon=0",
            "show_in_taskbar=0",
            "ipc=1",
            "service_enabled=1",
            "check_for_updates_on_startup=0",
            "update_notification=0",
            $"db_location={escapedDatabaseDirectory}",
            string.Empty);

        File.WriteAllText(configPath, contents, new UTF8Encoding(false));
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr FindWindow(string? className, string? windowName);
    }
}
