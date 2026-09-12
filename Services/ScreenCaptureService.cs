using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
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
        var bounds = Forms.SystemInformation.VirtualScreen;
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        // 截图属于无损内存数据，无需先压缩为 PNG 再解码。高分辨率和多屏场景下，
        // PNG 编解码会占据截图唤起时间的大部分；直接从 GDI 位图创建 WPF 图像可避免这次往返。
        var bitmapHandle = bitmap.GetHbitmap();
        BitmapSource source;
        try
        {
            source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmapHandle,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
        }
        finally
        {
            DeleteObject(bitmapHandle);
        }

        return new ScreenCaptureResult
        {
            Image = source,
            PixelBounds = bounds
        };
    }

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr objectHandle);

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
