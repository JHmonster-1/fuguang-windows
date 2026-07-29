using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Fuguang.Spike.Services;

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

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        stream.Position = 0;
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var source = decoder.Frames[0];
        source.Freeze();

        return new ScreenCaptureResult
        {
            Image = source,
            PixelBounds = bounds
        };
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
