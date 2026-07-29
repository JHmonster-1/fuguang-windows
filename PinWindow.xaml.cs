using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Fuguang.Spike.Services;

namespace Fuguang.Spike;

public partial class PinWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private const int WmSysCommand = 0x0112;
    private const int WmSizing = 0x0214;
    private const int ScMaximize = 0xF030;
    private const int GwlStyle = -16;
    private const long WsMaximizeBox = 0x00010000L;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;
    private const int WmszLeft = 1;
    private const int WmszRight = 2;
    private const int WmszTop = 3;
    private const int WmszTopLeft = 4;
    private const int WmszTopRight = 5;
    private const int WmszBottom = 6;
    private const int WmszBottomLeft = 7;
    private const int WmszBottomRight = 8;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpFrameChanged = 0x0020;
    private const double ResizeGrip = 9;
    private const double PinPadding = 14;
    private const double MaximumWindowExtent = 8192;
    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly BitmapSource? _image;
    private readonly string? _text;
    private readonly DispatcherTimer _opacityBadgeTimer;
    private Image? _imageControl;
    private double _contentAspectRatio;
    private double _initialContentWidth;
    private bool _isReady;
    private IntPtr _windowHandle;
    private int _manualResizeHit;
    private Rect _manualResizeStartBounds;
    private NativePoint _manualResizeStartCursor;
    private bool _isManualMoving;
    private NativePoint _manualMoveStartCursor;
    private NativeRect _manualMoveStartBounds;

    public PinWindow(BitmapSource image, Rect screenBounds, bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }

        _image = image;
        _contentAspectRatio = image.PixelHeight == 0
            ? 1
            : (double)image.PixelWidth / image.PixelHeight;
        ConfigureImageContent(image);

        WindowStartupLocation = WindowStartupLocation.Manual;
        var contentWidth = Math.Max(1, screenBounds.Width);
        var contentHeight = contentWidth / Math.Max(0.01, _contentAspectRatio);
        Width = contentWidth + PinPadding * 2;
        Height = contentHeight + PinPadding * 2;
        Left = screenBounds.Left - PinPadding;
        Top = screenBounds.Top - PinPadding;

        _opacityBadgeTimer = CreateOpacityBadgeTimer();
        SourceInitialized += PinWindow_SourceInitialized;
        Loaded += PinWindow_Loaded;
        SizeChanged += PinWindow_SizeChanged;
        DiagnosticLog.Write(
            $"图片钉图窗口构造完成，位置：{screenBounds.Left:0},{screenBounds.Top:0}，尺寸：{screenBounds.Width:0}×{screenBounds.Height:0}，诊断模式：{diagnosticsMode}。");
    }

    public PinWindow(BitmapSource image, bool diagnosticsMode = false)
        : this(image, CreateDefaultImageBounds(image), diagnosticsMode)
    {
    }

    public PinWindow(string text, bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }

        _text = text;
        PinSurface.Background = new SolidColorBrush(Color.FromArgb(245, 26, 32, 43));
        PinSurface.Padding = new Thickness(10);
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

        _contentAspectRatio = Math.Max(0.01, (Width - PinPadding * 2) / (Height - PinPadding * 2));
        _opacityBadgeTimer = CreateOpacityBadgeTimer();
        SourceInitialized += PinWindow_SourceInitialized;
        Loaded += PinWindow_Loaded;
        SizeChanged += PinWindow_SizeChanged;
        DiagnosticLog.Write($"文字钉图窗口构造完成，诊断模式：{diagnosticsMode}。");
    }

    private void ConfigureImageContent(BitmapSource image)
    {
        PinSurface.Background = Brushes.Transparent;
        PinSurface.BorderThickness = new Thickness(0);
        PinSurface.CacheMode = new BitmapCache
        {
            EnableClearType = false,
            RenderAtScale = 1
        };
        _imageControl = new Image
        {
            Source = image,
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = false,
            UseLayoutRounding = false
        };
        RenderOptions.SetBitmapScalingMode(_imageControl, BitmapScalingMode.Linear);
        PinnedContent.Content = _imageControl;
    }

    private DispatcherTimer CreateOpacityBadgeTimer()
    {
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(900)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            OpacityBadge.Visibility = Visibility.Collapsed;
        };
        return timer;
    }

    private void PinWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _initialContentWidth = Math.Max(1, ActualWidth - PinPadding * 2);
        _isReady = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            EnsureTopmostWithoutActivation);
    }

    private void EnsureTopmostWithoutActivation()
    {
        if (_windowHandle == IntPtr.Zero)
        {
            return;
        }

        Topmost = true;
        SetWindowPos(
            _windowHandle,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void PinWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isReady)
        {
            return;
        }

        ShowSizeFeedback();
    }

    private void PinWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var source = (HwndSource)PresentationSource.FromVisual(this);
        _windowHandle = source.Handle;
        RemoveMaximizeCapability();
        source.AddHook(WindowMessageHook);
    }

    private IntPtr WindowMessageHook(
        IntPtr windowHandle,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmSysCommand
            && ((long)wParam & 0xFFF0) == ScMaximize)
        {
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void RemoveMaximizeCapability()
    {
        if (_windowHandle == IntPtr.Zero)
        {
            return;
        }

        var currentStyle = GetWindowLongPtr(_windowHandle, GwlStyle).ToInt64();
        SetWindowLongPtr(
            _windowHandle,
            GwlStyle,
            new IntPtr(currentStyle & ~WsMaximizeBox));
        SetWindowPos(
            _windowHandle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private int GetResizeHitTest(System.Windows.Point point)
    {
        var left = point.X <= ResizeGrip;
        var right = point.X >= ActualWidth - ResizeGrip;
        var top = point.Y <= ResizeGrip;
        var bottom = point.Y >= ActualHeight - ResizeGrip;

        if (left && top)
        {
            return HtTopLeft;
        }

        if (right && top)
        {
            return HtTopRight;
        }

        if (left && bottom)
        {
            return HtBottomLeft;
        }

        if (right && bottom)
        {
            return HtBottomRight;
        }

        if (left)
        {
            return HtLeft;
        }

        if (right)
        {
            return HtRight;
        }

        if (top)
        {
            return HtTop;
        }

        if (bottom)
        {
            return HtBottom;
        }

        return 0;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            Close();
            e.Handled = true;
            return;
        }

        var resizeHit = GetResizeHitTest(e.GetPosition(this));
        if (resizeHit != 0 && GetCursorPos(out var cursorPosition))
        {
            _manualResizeHit = resizeHit;
            _manualResizeStartCursor = cursorPosition;
            _manualResizeStartBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
            CaptureMouse();
            e.Handled = true;
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed
            && GetCursorPos(out var moveCursor)
            && GetWindowRect(_windowHandle, out var moveBounds))
        {
            _isManualMoving = true;
            _manualMoveStartCursor = moveCursor;
            _manualMoveStartBounds = moveBounds;
            Cursor = Cursors.SizeAll;
            CaptureMouse();
            e.Handled = true;
        }
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_manualResizeHit != 0)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndManualResize();
                return;
            }

            if (GetCursorPos(out var cursorPosition))
            {
                ApplyManualResize(cursorPosition);
            }

            e.Handled = true;
            return;
        }

        if (_isManualMoving)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndManualPointerInteraction();
                return;
            }

            if (GetCursorPos(out var cursorPosition))
            {
                ApplyManualMove(cursorPosition);
            }

            e.Handled = true;
            return;
        }

        Cursor = GetResizeCursor(GetResizeHitTest(e.GetPosition(this)));
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_manualResizeHit == 0 && !_isManualMoving)
        {
            return;
        }

        EndManualPointerInteraction();
        e.Handled = true;
    }

    private void EndManualResize()
    {
        _manualResizeHit = 0;
        EndManualPointerInteraction();
    }

    private void EndManualPointerInteraction()
    {
        _manualResizeHit = 0;
        _isManualMoving = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        Cursor = Cursors.Arrow;
    }

    private void ApplyManualMove(NativePoint cursorPosition)
    {
        var width = _manualMoveStartBounds.Right - _manualMoveStartBounds.Left;
        var height = _manualMoveStartBounds.Bottom - _manualMoveStartBounds.Top;
        SetWindowPos(
            _windowHandle,
            IntPtr.Zero,
            _manualMoveStartBounds.Left + cursorPosition.X - _manualMoveStartCursor.X,
            _manualMoveStartBounds.Top + cursorPosition.Y - _manualMoveStartCursor.Y,
            width,
            height,
            SwpNoZOrder | SwpNoActivate);
    }

    private void ApplyManualResize(NativePoint cursorPosition)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var deltaX = (cursorPosition.X - _manualResizeStartCursor.X) / dpi.DpiScaleX;
        var deltaY = (cursorPosition.Y - _manualResizeStartCursor.Y) / dpi.DpiScaleY;
        var startContentWidth = Math.Max(1, _manualResizeStartBounds.Width - PinPadding * 2);
        var startContentHeight = Math.Max(1, _manualResizeStartBounds.Height - PinPadding * 2);
        double contentWidth;
        double contentHeight;

        if (_manualResizeHit is HtTop or HtBottom)
        {
            var requestedHeight = startContentHeight
                + (_manualResizeHit == HtTop ? -deltaY : deltaY);
            (contentWidth, contentHeight) = GetContentSizeFromHeight(requestedHeight);
        }
        else
        {
            var changesLeft = _manualResizeHit is HtLeft or HtTopLeft or HtBottomLeft;
            var requestedWidth = startContentWidth + (changesLeft ? -deltaX : deltaX);
            (contentWidth, contentHeight) = GetContentSizeFromWidth(requestedWidth);
        }

        var targetWidth = contentWidth + PinPadding * 2;
        var targetHeight = contentHeight + PinPadding * 2;
        var targetLeft = _manualResizeHit is HtLeft or HtTopLeft or HtBottomLeft
            ? _manualResizeStartBounds.Right - targetWidth
            : _manualResizeStartBounds.Left;
        var targetTop = _manualResizeHit is HtTop or HtTopLeft or HtTopRight
            ? _manualResizeStartBounds.Bottom - targetHeight
            : _manualResizeStartBounds.Top;

        ApplyWindowBoundsAtomically(targetLeft, targetTop, targetWidth, targetHeight);
    }

    private (double Width, double Height) GetContentSizeFromWidth(double requestedWidth)
    {
        var minimumWidth = Math.Max(1, MinWidth - PinPadding * 2);
        var maximumWidth = MaximumWindowExtent - PinPadding * 2;
        var minimumHeight = Math.Max(1, MinHeight - PinPadding * 2);
        var maximumHeight = MaximumWindowExtent - PinPadding * 2;
        var width = Math.Clamp(requestedWidth, minimumWidth, maximumWidth);
        var height = width / Math.Max(0.01, _contentAspectRatio);

        if (height < minimumHeight)
        {
            height = minimumHeight;
            width = height * _contentAspectRatio;
        }
        else if (height > maximumHeight)
        {
            height = maximumHeight;
            width = height * _contentAspectRatio;
        }

        return (width, height);
    }

    private (double Width, double Height) GetContentSizeFromHeight(double requestedHeight)
    {
        var minimumHeight = Math.Max(1, MinHeight - PinPadding * 2);
        var maximumHeight = MaximumWindowExtent - PinPadding * 2;
        var minimumWidth = Math.Max(1, MinWidth - PinPadding * 2);
        var maximumWidth = MaximumWindowExtent - PinPadding * 2;
        var height = Math.Clamp(requestedHeight, minimumHeight, maximumHeight);
        var width = height * _contentAspectRatio;

        if (width < minimumWidth)
        {
            width = minimumWidth;
            height = width / _contentAspectRatio;
        }
        else if (width > maximumWidth)
        {
            width = maximumWidth;
            height = width / _contentAspectRatio;
        }

        return (width, height);
    }

    private static Cursor GetResizeCursor(int hitTest)
    {
        return hitTest switch
        {
            HtLeft or HtRight => Cursors.SizeWE,
            HtTop or HtBottom => Cursors.SizeNS,
            HtTopLeft or HtBottomRight => Cursors.SizeNWSE,
            HtTopRight or HtBottomLeft => Cursors.SizeNESW,
            _ => Cursors.Arrow
        };
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            var step = e.Delta > 0 ? 0.05 : -0.05;
            Opacity = Math.Clamp(Opacity + step, 0.25, 1);
            ShowFeedback($"不透明度：{Opacity:P0}");
            e.Handled = true;
            return;
        }

        ResizeByTenPercent(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void ResizeByTenPercent(int direction)
    {
        var currentContentWidth = Math.Max(1, ActualWidth - PinPadding * 2);
        var targetContentWidth = currentContentWidth + direction * _initialContentWidth * 0.10;
        var minimumContentWidth = Math.Max(1, MinWidth - PinPadding * 2);
        var maximumContentWidth = MaximumWindowExtent - PinPadding * 2;
        targetContentWidth = Math.Clamp(targetContentWidth, minimumContentWidth, maximumContentWidth);
        var targetContentHeight = targetContentWidth / Math.Max(0.01, _contentAspectRatio);

        var minimumContentHeight = Math.Max(1, MinHeight - PinPadding * 2);
        var maximumContentHeight = MaximumWindowExtent - PinPadding * 2;
        if (targetContentHeight < minimumContentHeight)
        {
            targetContentHeight = minimumContentHeight;
            targetContentWidth = targetContentHeight * _contentAspectRatio;
        }
        else if (targetContentHeight > maximumContentHeight)
        {
            targetContentHeight = maximumContentHeight;
            targetContentWidth = targetContentHeight * _contentAspectRatio;
        }

        var targetWidth = targetContentWidth + PinPadding * 2;
        var targetHeight = targetContentHeight + PinPadding * 2;
        ApplyWindowBoundsAtomically(Left, Top, targetWidth, targetHeight);
        var feedbackContentWidth = Math.Max(1, targetWidth - PinPadding * 2);
        ShowFeedback($"钉图大小：{feedbackContentWidth / Math.Max(1, _initialContentWidth):P0}");
    }

    private void ShowSizeFeedback()
    {
        var contentWidth = Math.Max(1, ActualWidth - PinPadding * 2);
        var percentage = contentWidth / Math.Max(1, _initialContentWidth);
        ShowFeedback($"钉图大小：{percentage:P0}");
    }

    private void ShowFeedback(string text)
    {
        OpacityBadgeText.Text = text;
        OpacityBadge.Visibility = Visibility.Visible;
        _opacityBadgeTimer.Stop();
        _opacityBadgeTimer.Start();
    }

    private void ApplyWindowBoundsAtomically(
        double left,
        double top,
        double width,
        double height)
    {
        if (_windowHandle == IntPtr.Zero)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        if (!GetWindowRect(_windowHandle, out var currentBounds))
        {
            return;
        }

        SetWindowPos(
            _windowHandle,
            IntPtr.Zero,
            currentBounds.Left + (int)Math.Round((left - Left) * dpi.DpiScaleX),
            currentBounds.Top + (int)Math.Round((top - Top) * dpi.DpiScaleY),
            Math.Max(1, (int)Math.Round(width * dpi.DpiScaleX)),
            Math.Max(1, (int)Math.Round(height * dpi.DpiScaleY)),
            SwpNoZOrder | SwpNoActivate);
    }

    private void CopyMenuItem_Click(object sender, RoutedEventArgs e)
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

    private void CloseMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static Rect CreateDefaultImageBounds(BitmapSource image)
    {
        var aspectRatio = image.PixelHeight == 0
            ? 1
            : (double)image.PixelWidth / image.PixelHeight;
        double width = Math.Clamp(image.PixelWidth, 280, 760);
        var height = width / Math.Max(0.01, aspectRatio);
        if (height > 620)
        {
            height = 620;
            width = height * aspectRatio;
        }
        else if (height < 180)
        {
            height = 180;
            width = height * aspectRatio;
        }

        return new Rect(
            SystemParameters.WorkArea.Left + 120,
            SystemParameters.WorkArea.Top + 120,
            width,
            height);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(
        IntPtr windowHandle,
        out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(
        out NativePoint point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(
        IntPtr windowHandle,
        int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(
        IntPtr windowHandle,
        int index,
        IntPtr newValue);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
}
