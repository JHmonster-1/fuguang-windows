using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

internal static class SnipLiteCaptureService
{
    // SnipLite CLI exit code for a capture that ended without producing a result.
    private const int CaptureCancelledExitCode = 6;

    private static async Task<bool> CaptureAsync(string outputPath, bool translateOnConfirm)
    {
        var executable = SnipLiteSettingsService.EnginePath;
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("缺少 SnipLite 截图组件，请重新安装即用。", executable);
        }

        SnipLiteSettingsService.EnsureInitialized();
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        startInfo.ArgumentList.Add("capture");
        startInfo.ArgumentList.Add("--once");
        startInfo.ArgumentList.Add("--wait");
        startInfo.ArgumentList.Add("--out");
        startInfo.ArgumentList.Add(outputPath);
        if (!translateOnConfirm)
        {
            // In ordinary capture, the native toolbar alone can write to this translation destination.
            startInfo.ArgumentList.Add("--jiyong-translate");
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

    public static async Task<BitmapSource?> CaptureImageAsync(bool translateOnConfirm)
    {
        var temporaryDirectory = Directory.CreateTempSubdirectory("jiyong-translation-");
        var outputPath = Path.Combine(temporaryDirectory.FullName, "capture.png");
        try
        {
            if (!await CaptureAsync(outputPath, translateOnConfirm) || !File.Exists(outputPath))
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
