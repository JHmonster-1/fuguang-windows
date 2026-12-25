using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Jiyong.Spike.Services;
using Microsoft.Win32;

namespace Jiyong.Spike;

public partial class ScreenshotTranslationWindow : Window
{
    private readonly BitmapSource? _image;
    private readonly bool _diagnosticsMode;

    public ScreenshotTranslationWindow(VolcengineImageTranslationResult result, bool diagnosticsMode)
    {
        InitializeComponent();
        _image = result.PastedImage;
        _diagnosticsMode = diagnosticsMode;
        TranslationImage.Source = _image;

        if (_image is null)
        {
            TranslationImage.Visibility = Visibility.Collapsed;
            ImageActions.Visibility = Visibility.Collapsed;
            TranslationText.Visibility = Visibility.Visible;
            TranslationText.Text = string.IsNullOrWhiteSpace(result.TranslatedText)
                ? "火山引擎图片翻译未返回可展示的译文。"
                : result.TranslatedText;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_image is null)
        {
            return;
        }

        try
        {
            ScreenCaptureService.CopyImageToClipboard(_image);
            ActionStatus.Text = "译文图已复制。";
        }
        catch (Exception error)
        {
            ActionStatus.Text = $"无法复制译文图：{error.Message}";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_image is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            FileName = "截图翻译.png",
            Filter = "PNG 图片 (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            using var stream = File.Create(dialog.FileName);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_image));
            encoder.Save(stream);
            ActionStatus.Text = "译文图已保存。";
        }
        catch (Exception error)
        {
            ActionStatus.Text = $"无法保存译文图：{error.Message}";
        }
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_image is null)
        {
            return;
        }

        new PinWindow(_image, _diagnosticsMode).Show();
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
