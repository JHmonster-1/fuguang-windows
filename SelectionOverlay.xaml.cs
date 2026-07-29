using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Fuguang.Spike.Services;
using Microsoft.Win32;

namespace Fuguang.Spike;

public partial class SelectionOverlay : Window
{
    private readonly ScreenCaptureResult _capture;
    private System.Windows.Point? _startPoint;
    private BitmapSource? _selectedImage;
    private Rect _selectionBounds;
    private bool _isRounded;
    private bool _hasShadow;

    public SelectionOverlay(ScreenCaptureResult capture, bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }

        _capture = capture;
        DesktopImage.Source = capture.Image;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Loaded += SelectionOverlay_Loaded;
        SizeChanged += (_, _) =>
        {
            FullDimmer.Width = ActualWidth;
            FullDimmer.Height = ActualHeight;
            PositionInstruction();
        };
    }

    public event EventHandler<BitmapSource>? SelectionCompleted;

    public event EventHandler<BitmapSource>? PinRequested;

    private void SelectionOverlay_Loaded(object sender, RoutedEventArgs e)
    {
        FullDimmer.Width = ActualWidth;
        FullDimmer.Height = ActualHeight;
        PositionInstruction();
        Activate();
        Focus();
    }

    private void CaptureSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TopToolbar.IsMouseOver || BottomToolbar.IsMouseOver)
        {
            return;
        }

        _selectedImage = null;
        _startPoint = e.GetPosition(CaptureSurface);
        HideToolbars();
        SelectionFrame.Visibility = Visibility.Visible;
        UpdateSelection(_startPoint.Value, _startPoint.Value);
        CaptureSurface.CaptureMouse();
        e.Handled = true;
    }

    private void CaptureSurface_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_startPoint is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        UpdateSelection(_startPoint.Value, e.GetPosition(CaptureSurface));
    }

    private void CaptureSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_startPoint is null)
        {
            return;
        }

        var endPoint = e.GetPosition(CaptureSurface);
        CaptureSurface.ReleaseMouseCapture();
        UpdateSelection(_startPoint.Value, endPoint);
        _startPoint = null;

        if (_selectionBounds.Width < 8 || _selectionBounds.Height < 8)
        {
            ResetSelection();
            return;
        }

        _selectedImage = CreateSelectedImage();
        SelectionSizeText.Text = $"{_selectedImage.PixelWidth} × {_selectedImage.PixelHeight}";
        InstructionPanel.Visibility = Visibility.Collapsed;
        ShowToolbars();
        DiagnosticLog.Write($"截图选区已确认，尺寸：{_selectedImage.PixelWidth}×{_selectedImage.PixelHeight}，等待用户操作。");
        e.Handled = true;
    }

    private void UpdateSelection(System.Windows.Point start, System.Windows.Point end)
    {
        var x = Math.Clamp(Math.Min(start.X, end.X), 0, ActualWidth);
        var y = Math.Clamp(Math.Min(start.Y, end.Y), 0, ActualHeight);
        var right = Math.Clamp(Math.Max(start.X, end.X), 0, ActualWidth);
        var bottom = Math.Clamp(Math.Max(start.Y, end.Y), 0, ActualHeight);
        _selectionBounds = new Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));

        Canvas.SetLeft(SelectionFrame, x);
        Canvas.SetTop(SelectionFrame, y);
        SelectionFrame.Width = _selectionBounds.Width;
        SelectionFrame.Height = _selectionBounds.Height;
        UpdateDimmer();
    }

    private void UpdateDimmer()
    {
        FullDimmer.Visibility = Visibility.Collapsed;
        SetDimmer(DimTop, 0, 0, ActualWidth, _selectionBounds.Top);
        SetDimmer(DimBottom, 0, _selectionBounds.Bottom, ActualWidth, Math.Max(0, ActualHeight - _selectionBounds.Bottom));
        SetDimmer(DimLeft, 0, _selectionBounds.Top, _selectionBounds.Left, _selectionBounds.Height);
        SetDimmer(DimRight, _selectionBounds.Right, _selectionBounds.Top, Math.Max(0, ActualWidth - _selectionBounds.Right), _selectionBounds.Height);
    }

    private static void SetDimmer(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = width;
        element.Height = height;
        element.Visibility = width > 0 && height > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private BitmapSource CreateSelectedImage()
    {
        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        var crop = new Int32Rect(
            Math.Clamp((int)Math.Round(_selectionBounds.X * scaleX), 0, _capture.Image.PixelWidth - 1),
            Math.Clamp((int)Math.Round(_selectionBounds.Y * scaleY), 0, _capture.Image.PixelHeight - 1),
            Math.Clamp((int)Math.Round(_selectionBounds.Width * scaleX), 1, _capture.Image.PixelWidth),
            Math.Clamp((int)Math.Round(_selectionBounds.Height * scaleY), 1, _capture.Image.PixelHeight));

        if (crop.X + crop.Width > _capture.Image.PixelWidth)
        {
            crop.Width = _capture.Image.PixelWidth - crop.X;
        }

        if (crop.Y + crop.Height > _capture.Image.PixelHeight)
        {
            crop.Height = _capture.Image.PixelHeight - crop.Y;
        }

        var cropped = new CroppedBitmap(_capture.Image, crop);
        cropped.Freeze();
        return cropped;
    }

    private void ShowToolbars()
    {
        TopToolbar.Visibility = Visibility.Visible;
        BottomToolbar.Visibility = Visibility.Visible;
        BottomToolbarScroller.Width = Math.Max(280, Math.Min(ActualWidth - 24, 1320));
        UpdateLayout();

        var topX = Math.Clamp(
            _selectionBounds.Left + (_selectionBounds.Width - TopToolbar.ActualWidth) / 2,
            12,
            Math.Max(12, ActualWidth - TopToolbar.ActualWidth - 12));
        var topY = _selectionBounds.Top - TopToolbar.ActualHeight - 10;
        if (topY < 12)
        {
            topY = Math.Min(_selectionBounds.Bottom + 10, ActualHeight - TopToolbar.ActualHeight - 12);
        }

        var bottomX = Math.Clamp(
            _selectionBounds.Left + (_selectionBounds.Width - BottomToolbar.ActualWidth) / 2,
            12,
            Math.Max(12, ActualWidth - BottomToolbar.ActualWidth - 12));
        var bottomY = _selectionBounds.Bottom + 10;
        if (bottomY + BottomToolbar.ActualHeight > ActualHeight - 12)
        {
            bottomY = Math.Max(12, _selectionBounds.Top - BottomToolbar.ActualHeight - 10);
        }

        Canvas.SetLeft(TopToolbar, topX);
        Canvas.SetTop(TopToolbar, topY);
        Canvas.SetLeft(BottomToolbar, bottomX);
        Canvas.SetTop(BottomToolbar, bottomY);
    }

    private void HideToolbars()
    {
        TopToolbar.Visibility = Visibility.Collapsed;
        BottomToolbar.Visibility = Visibility.Collapsed;
    }

    private void ResetSelection()
    {
        _selectedImage = null;
        _selectionBounds = Rect.Empty;
        SelectionFrame.Visibility = Visibility.Collapsed;
        HideToolbars();
        DimTop.Visibility = Visibility.Collapsed;
        DimBottom.Visibility = Visibility.Collapsed;
        DimLeft.Visibility = Visibility.Collapsed;
        DimRight.Visibility = Visibility.Collapsed;
        FullDimmer.Visibility = Visibility.Visible;
        InstructionPanel.Visibility = Visibility.Visible;
        PositionInstruction();
    }

    private void PositionInstruction()
    {
        InstructionPanel.UpdateLayout();
        Canvas.SetLeft(InstructionPanel, Math.Max(12, (ActualWidth - InstructionPanel.ActualWidth) / 2));
        Canvas.SetTop(InstructionPanel, 24);
    }

    private void SizeButton_Click(object sender, RoutedEventArgs e)
    {
        SizeButton.ToolTip = $"当前自由尺寸：{SelectionSizeText.Text}";
    }

    private void CornerButton_Click(object sender, RoutedEventArgs e)
    {
        _isRounded = !_isRounded;
        SelectionFrame.CornerRadius = _isRounded ? new CornerRadius(12) : new CornerRadius(0);
        CornerButton.Content = _isRounded ? "圆角" : "直角";
    }

    private void ShadowButton_Click(object sender, RoutedEventArgs e)
    {
        _hasShadow = !_hasShadow;
        SelectionShadow.Opacity = _hasShadow ? 0.75 : 0;
        ShadowButton.Content = _hasShadow ? "阴影：开" : "阴影：关";
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImage is null)
        {
            return;
        }

        PinRequested?.Invoke(this, _selectedImage);
        Close();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImage is null)
        {
            return;
        }

        SelectionCompleted?.Invoke(this, _selectedImage);
        Close();
    }

    private void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImage is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "保存截图",
            Filter = "PNG 图片|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = $"浮光截图-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(_selectedImage));
        using var stream = File.Create(dialog.FileName);
        encoder.Save(stream);
        DiagnosticLog.Write($"截图已保存：{dialog.FileName}");
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CaptureSurface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Close();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
