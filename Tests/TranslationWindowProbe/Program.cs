using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Jiyong.Spike;
using Jiyong.Spike.Services;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            foreach (var (w, h, dpi) in new[] { (200, 60, 96), (960, 208, 96), (120, 1000, 96), (900, 195, 144) })
            {
                var stride = w * 4;
                var pixels = new byte[stride * h];
                Array.Fill(pixels, (byte)255);
                var source = BitmapSource.Create(w, h, dpi, dpi, PixelFormats.Bgra32, null, pixels, stride);
                source.Freeze();
                var window = new ScreenshotTranslationWindow(new VolcengineImageTranslationResult(
                    source, "fixture", "fixture", "en", "zh"), false);
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var image = (Image)window.FindName("TranslationImage");
                    var info = (TextBlock)window.FindName("ResultInfo");
                    var copy = (Button)window.FindName("CopyButton");
                    if (window.WindowStyle != WindowStyle.None || window.ResizeMode != ResizeMode.CanResize
                        || image.Source != source || image.StretchDirection != StretchDirection.DownOnly
                        || !copy.IsEnabled || !info.Text.Contains($"{w} × {h}")
                        || window.ActualWidth < window.MinWidth || window.ActualHeight < window.MinHeight
                        || window.ActualWidth > Math.Max(window.MinWidth, SystemParameters.WorkArea.Width * 0.86) + 2
                        || window.ActualHeight > Math.Max(window.MinHeight, SystemParameters.WorkArea.Height * 0.86) + 2)
                        throw new InvalidOperationException($"Image result layout failed: {w}×{h} ({dpi} DPI).");
                    if (w > 3 * h && window.Height > 440)
                        throw new InvalidOperationException("Wide screenshot window contains excessive vertical space.");
                }
                finally { window.Close(); }
            }

            var textWindow = new ScreenshotTranslationWindow(new VolcengineImageTranslationResult(
                null, "fixture", "translated text", "en", "zh"), false);
            try
            {
                textWindow.Show();
                textWindow.UpdateLayout();
                var textBox = (TextBox)textWindow.FindName("TranslationText");
                var imageActions = (StackPanel)textWindow.FindName("ImageActions");
                var copy = (Button)textWindow.FindName("CopyButton");
                if (textBox.Visibility != Visibility.Visible || textBox.Text != "translated text"
                    || imageActions.Visibility != Visibility.Collapsed || !copy.IsEnabled
                    || ((TextBlock)textWindow.FindName("CopyLabel")).Text != "复制译文")
                    throw new InvalidOperationException("Text-only result layout failed.");
            }
            finally { textWindow.Close(); }

            Console.WriteLine("Translation result windows verified: small, wide, tall, 144 DPI source, and text-only.");
        }
        finally { app.Shutdown(); }
    }
}
