using System.Windows;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Media;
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

        var language = VolcengineImageTranslationClient.TargetLanguages
            .FirstOrDefault(item => item.Code == result.TargetLanguage).Name ?? result.TargetLanguage;
        ResultInfo.Text = _image is null
            ? $"{language} · 文本译文"
            : $"{language} · {_image.PixelWidth} × {_image.PixelHeight}";
        FitInitialWindowSize();

        if (_image is null)
        {
            TranslationImage.Visibility = Visibility.Collapsed;
            ImageActions.Visibility = Visibility.Collapsed;
            TranslationText.Visibility = Visibility.Visible;
            CopyLabel.Text = "复制译文";
            AutomationProperties.SetName(CopyButton, "复制译文");
            CopyButton.IsEnabled = !string.IsNullOrWhiteSpace(result.TranslatedText);
            TranslationText.Text = string.IsNullOrWhiteSpace(result.TranslatedText)
                ? "火山引擎图片翻译未返回可展示的译文。"
                : result.TranslatedText;
        }
    }

    private void FitInitialWindowSize()
    {
        var workArea = SystemParameters.WorkArea;
        var maxWidth = Math.Max(MinWidth, Math.Min(940, workArea.Width * 0.86));
        var maxHeight = Math.Max(MinHeight, Math.Min(760, workArea.Height * 0.86));
        if (_image is null)
        {
            Width = Math.Clamp(540, MinWidth, maxWidth);
            Height = Math.Clamp(340, MinHeight, maxHeight);
            return;
        }

        // Fit to the translated image's aspect ratio; keep short, wide captures compact.
        const double horizontalChrome = 42;
        const double verticalChrome = 128;
        var availableWidth = Math.Max(1, maxWidth - horizontalChrome);
        var availableHeight = Math.Max(1, maxHeight - verticalChrome);
        var naturalWidth = Math.Max(1, _image.Width);
        var naturalHeight = Math.Max(1, _image.Height);
        var scale = Math.Min(1, Math.Min(availableWidth / naturalWidth, availableHeight / naturalHeight));
        Width = Math.Clamp(Math.Ceiling(naturalWidth * scale + horizontalChrome), MinWidth, maxWidth);
        Height = Math.Clamp(Math.Ceiling(naturalHeight * scale + verticalChrome), MinHeight, maxHeight);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeGlyph is null || MaximizeButton is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Data = Geometry.Parse(maximized
            ? "M 4,3 L 4,1 L 13,1 L 13,10 L 11,10 M 1,4 L 10,4 L 10,13 L 1,13 Z"
            : "M 2,2 L 12,2 L 12,12 L 2,12 Z");
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
        AutomationProperties.SetName(MaximizeButton, maximized ? "还原" : "最大化");
        WindowFrame.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(8);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_image is null)
        {
            if (!CopyButton.IsEnabled) return;
            try
            {
                Clipboard.SetText(TranslationText.Text);
                ActionStatus.Text = "译文已复制";
            }
            catch (Exception error)
            {
                ActionStatus.Text = $"无法复制译文：{error.Message}";
            }
            return;
        }

        try
        {
            ScreenCaptureService.CopyImageToClipboard(_image);
            ActionStatus.Text = "译文图已复制";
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
            ActionStatus.Text = "译文图已保存";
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
