using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

internal static class SnipLiteCaptureService
{
    // SnipLite CLI exit code for a capture that ended without producing a result.
    private const int CaptureCancelledExitCode = 6;

    public static async Task<bool> CaptureAsync(string? outputPath = null)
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
        if (outputPath is not null)
        {
            startInfo.ArgumentList.Add("--out");
            startInfo.ArgumentList.Add(outputPath);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 SnipLite 截图组件。");
        await process.WaitForExitAsync();

        if (process.ExitCode != 0 && process.ExitCode != CaptureCancelledExitCode)
        {
            throw new InvalidOperationException($"SnipLite 截图失败（退出代码 {process.ExitCode}）。");
        }

        return process.ExitCode == 0;
    }

    public static async Task<BitmapSource?> CaptureImageAsync()
    {
        var temporaryDirectory = Directory.CreateTempSubdirectory("jiyong-translation-");
        var outputPath = Path.Combine(temporaryDirectory.FullName, "capture.png");
        try
        {
            if (!await CaptureAsync(outputPath) || !File.Exists(outputPath))
            {
                return null;
            }

            using var input = File.OpenRead(outputPath);
            var image = BitmapFrame.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            image.Freeze();
            return image;
        }
        finally
        {
            try
            {
                temporaryDirectory.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                DiagnosticLog.Write($"清理截图翻译临时目录失败：{error.GetType().Name}。");
            }
        }
    }
}
