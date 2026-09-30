using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using Forms = System.Windows.Forms;

namespace Jiyong.Spike.Services;

public sealed class ScreenCaptureResult
{
    public required BitmapSource Image { get; init; }
    public required Rectangle PixelBounds { get; init; }
}

public static class ScreenCaptureService
{
    public static ScreenCaptureResult CaptureVirtualDesktop()
    {
        var timer = Stopwatch.StartNew();
        var bounds = Forms.SystemInformation.VirtualScreen;
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, DrawingPixelFormat.Format32bppArgb);
        var allocationElapsed = timer.ElapsedMilliseconds;
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        var copyElapsed = timer.ElapsedMilliseconds;

        // 直接从 GDI 位图的像素缓冲区创建 WPF 图像，避免 GetHbitmap 再复制出一份
        // 与虚拟桌面等大的 GDI 位图。内存紧张或多屏场景下可显著降低瞬时峰值。
        var bitmapBounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var bitmapData = bitmap.LockBits(
            bitmapBounds,
            ImageLockMode.ReadOnly,
            DrawingPixelFormat.Format32bppArgb);
        try
        {
            if (bitmapData.Stride <= 0)
            {
                throw new InvalidOperationException("屏幕像素缓冲区的行跨度无效。");
            }

            var bufferSize = checked(bitmapData.Stride * bitmapData.Height);
            var source = BitmapSource.Create(
                bitmapData.Width,
                bitmapData.Height,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                bitmapData.Scan0,
                bufferSize,
                bitmapData.Stride);
            source.Freeze();
            DiagnosticLog.Write(
                $"屏幕捕获分段：位图分配 {allocationElapsed} 毫秒，"
                + $"桌面复制 {copyElapsed - allocationElapsed} 毫秒，"
                + $"WPF 图像 {timer.ElapsedMilliseconds - copyElapsed} 毫秒；"
                + $"像素缓冲区 {bufferSize / 1048576.0:0.0} MiB。");

            return new ScreenCaptureResult
            {
                Image = source,
                PixelBounds = bounds
            };
        }
        finally
        {
            bitmap.UnlockBits(bitmapData);
        }
    }

    public static void CopyImageToClipboard(BitmapSource image)
    {
        Exception? lastError = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
                return;
            }
            catch (Exception error)
            {
                lastError = error;
                Thread.Sleep(60);
            }
        }

        throw new InvalidOperationException("剪贴板暂时被其他程序占用，请稍后重试。", lastError);
    }
}
