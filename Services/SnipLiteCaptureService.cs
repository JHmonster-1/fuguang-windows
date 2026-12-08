using System.Diagnostics;

namespace Jiyong.Spike.Services;

internal static class SnipLiteCaptureService
{
    // SnipLite CLI exit code for a capture that ended without producing a result.
    private const int CaptureCancelledExitCode = 6;

    public static async Task CaptureAsync()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "SnipLite");
        var executable = Path.Combine(directory, "sniplite.exe");
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("缺少 SnipLite 截图组件，请重新安装即用。", executable);
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = directory
        };
        startInfo.ArgumentList.Add("capture");
        startInfo.ArgumentList.Add("--once");
        startInfo.ArgumentList.Add("--wait");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 SnipLite 截图组件。");
        await process.WaitForExitAsync();

        if (process.ExitCode != 0 && process.ExitCode != CaptureCancelledExitCode)
        {
            throw new InvalidOperationException($"SnipLite 截图失败（退出代码 {process.ExitCode}）。");
        }
    }
}
