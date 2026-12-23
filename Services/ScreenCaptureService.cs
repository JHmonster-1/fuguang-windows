using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

public static class ScreenCaptureService
{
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
