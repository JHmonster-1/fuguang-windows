using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fuguang.Spike.Services;

namespace Fuguang.Spike;

public partial class PinWindow : Window
{
    private readonly BitmapSource? _image;
    private readonly string? _text;

    public PinWindow(BitmapSource image, bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }
        _image = image;
        PinnedContent.Content = new Image
        {
            Source = image,
            Stretch = Stretch.Uniform
        };

        var ratio = image.PixelHeight == 0 ? 1 : (double)image.PixelWidth / image.PixelHeight;
        Width = Math.Clamp(420 * ratio, 280, 760);
        Height = Math.Clamp(Width / Math.Max(0.2, ratio) + 38, 180, 620);
        DiagnosticLog.Write($"图片钉图窗口构造完成，诊断模式：{diagnosticsMode}。");
    }

    public PinWindow(string text, bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }
        _text = text;
        PinnedContent.Content = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 16,
            Padding = new Thickness(10)
        };
        DiagnosticLog.Write($"文字钉图窗口构造完成，诊断模式：{diagnosticsMode}。");
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.08 : 0.92;
        Width = Math.Clamp(Width * factor, MinWidth, 1200);
        Height = Math.Clamp(Height * factor, MinHeight, 900);
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsInitialized)
        {
            Opacity = e.NewValue;
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_image is not null)
        {
            ScreenCaptureService.CopyImageToClipboard(_image);
        }
        else if (_text is not null)
        {
            Clipboard.SetText(_text);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
