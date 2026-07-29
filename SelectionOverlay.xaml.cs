using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Fuguang.Spike.Services;
using Microsoft.Win32;

namespace Fuguang.Spike;

public sealed class PinRequestedEventArgs : EventArgs
{
    public required BitmapSource Image { get; init; }

    public required Rect ScreenBounds { get; init; }
}

public partial class SelectionOverlay : Window
{
    private const double MinimumSelectionSize = 4;
    private const double EdgeHitTolerance = 8;
    private const double HandleDiameter = 9;

    private readonly ScreenCaptureResult _capture;
    private readonly List<Ellipse> _selectionHandles = [];
    private System.Windows.Point _pointerAnchor;
    private System.Windows.Point _lastPointerPosition;
    private Rect _boundsAtDragStart;
    private Rect _selectionBounds;
    private BitmapSource? _selectedImage;
    private SelectionInteraction _interaction;
    private System.Windows.Size? _fixedPixelSize;
    private bool _hasConfirmedSelection;
    private bool _isRounded;
    private bool _hasShadow;
    private bool _isProcessing;

    public SelectionOverlay(
        ScreenCaptureResult capture,
        bool initialRounded = false,
        bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }

        _capture = capture;
        _isRounded = initialRounded;
        DesktopImage.Source = capture.Image;
        ApplyRoundedAppearance();

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        InitializeSelectionHandles();
        InitializeSizePresets();
        CustomWidthTextBox.PreviewTextInput += PositiveIntegerTextBox_PreviewTextInput;
        CustomHeightTextBox.PreviewTextInput += PositiveIntegerTextBox_PreviewTextInput;

        Loaded += SelectionOverlay_Loaded;
        SizeChanged += (_, _) =>
        {
            FullDimmer.Width = ActualWidth;
            FullDimmer.Height = ActualHeight;
            if (_hasConfirmedSelection)
            {
                ShowToolbars();
            }
            else if (_fixedPixelSize is not null && !_selectionBounds.IsEmpty)
            {
                PositionFixedSelectionChrome();
            }
            else
            {
                PositionInitialToolbar();
                PositionInstruction();
            }
        };
    }

    public event EventHandler<BitmapSource>? SelectionCompleted;

    public event EventHandler<PinRequestedEventArgs>? PinRequested;

    public event Action<bool>? RoundedChanged;

    private void SelectionOverlay_Loaded(object sender, RoutedEventArgs e)
    {
        FullDimmer.Width = ActualWidth;
        FullDimmer.Height = ActualHeight;
        ScreenMaximumText.Text = $"当前屏幕最大 {_capture.Image.PixelWidth} × {_capture.Image.PixelHeight}";
        PositionInitialToolbar();
        PositionInstruction();
        Activate();
        Focus();
    }

    private void CaptureSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isProcessing || TopToolbar.IsMouseOver || BottomToolbar.IsMouseOver || SizePopup.IsMouseOver)
        {
            return;
        }

        var point = ClampPoint(e.GetPosition(CaptureSurface));
        _lastPointerPosition = point;
        SizePopup.IsOpen = false;

        if (_fixedPixelSize is not null && !_hasConfirmedSelection)
        {
            UpdateFixedSelectionPreview(point);
            ConfirmSelection();
            e.Handled = true;
            return;
        }

        if (_hasConfirmedSelection)
        {
            _interaction = HitTestSelection(point);
            if (_interaction == SelectionInteraction.None)
            {
                _interaction = FindNearestEdge(point);
                _boundsAtDragStart = _selectionBounds;
                _pointerAnchor = point;
                ResizeSelection(point);
            }
            else
            {
                _boundsAtDragStart = _selectionBounds;
                _pointerAnchor = point;
            }

            HideToolbars();
            CaptureSurface.CaptureMouse();
            e.Handled = true;
            return;
        }

        _selectedImage = null;
        _hasConfirmedSelection = false;
        _interaction = SelectionInteraction.Create;
        _pointerAnchor = point;
        _boundsAtDragStart = new Rect(point, point);
        HideToolbars();
        SelectionFrame.Visibility = Visibility.Visible;
        SelectionHandles.Visibility = Visibility.Collapsed;
        SetSelectionBounds(new Rect(point, point));
        CaptureSurface.CaptureMouse();
        e.Handled = true;
    }

    private void CaptureSurface_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var point = ClampPoint(e.GetPosition(CaptureSurface));
        _lastPointerPosition = point;

        if (_interaction == SelectionInteraction.None)
        {
            if (_fixedPixelSize is not null && !_hasConfirmedSelection && !SizePopup.IsOpen)
            {
                UpdateFixedSelectionPreview(point);
                Cursor = Cursors.Cross;
                return;
            }

            UpdatePointerCursor(point);
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndPointerInteraction();
            return;
        }

        switch (_interaction)
        {
            case SelectionInteraction.Create:
                SetSelectionFromPoints(_pointerAnchor, point);
                break;
            case SelectionInteraction.Move:
                MoveSelection(point);
                break;
            default:
                ResizeSelection(point);
                break;
        }

        SelectionSizeText.Text = GetCurrentPixelSizeText();
        e.Handled = true;
    }

    private void CaptureSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_interaction == SelectionInteraction.None)
        {
            return;
        }

        EndPointerInteraction();

        if (_selectionBounds.Width < MinimumSelectionSize || _selectionBounds.Height < MinimumSelectionSize)
        {
            ResetSelection();
            return;
        }

        ConfirmSelection();
        e.Handled = true;
    }

    private void EndPointerInteraction()
    {
        if (CaptureSurface.IsMouseCaptured)
        {
            CaptureSurface.ReleaseMouseCapture();
        }

        _interaction = SelectionInteraction.None;
    }

    private void SetSelectionFromPoints(System.Windows.Point start, System.Windows.Point end)
    {
        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);
        var right = Math.Max(start.X, end.X);
        var bottom = Math.Max(start.Y, end.Y);
        SetSelectionBounds(new Rect(left, top, right - left, bottom - top));
    }

    private void MoveSelection(System.Windows.Point point)
    {
        var offsetX = point.X - _pointerAnchor.X;
        var offsetY = point.Y - _pointerAnchor.Y;
        var left = Math.Clamp(_boundsAtDragStart.Left + offsetX, 0, Math.Max(0, ActualWidth - _boundsAtDragStart.Width));
        var top = Math.Clamp(_boundsAtDragStart.Top + offsetY, 0, Math.Max(0, ActualHeight - _boundsAtDragStart.Height));
        SetSelectionBounds(new Rect(left, top, _boundsAtDragStart.Width, _boundsAtDragStart.Height));
    }

    private void ResizeSelection(System.Windows.Point point)
    {
        var left = _boundsAtDragStart.Left;
        var top = _boundsAtDragStart.Top;
        var right = _boundsAtDragStart.Right;
        var bottom = _boundsAtDragStart.Bottom;

        if (ChangesLeft(_interaction))
        {
            left = Math.Clamp(point.X, 0, right - MinimumSelectionSize);
        }

        if (ChangesRight(_interaction))
        {
            right = Math.Clamp(point.X, left + MinimumSelectionSize, ActualWidth);
        }

        if (ChangesTop(_interaction))
        {
            top = Math.Clamp(point.Y, 0, bottom - MinimumSelectionSize);
        }

        if (ChangesBottom(_interaction))
        {
            bottom = Math.Clamp(point.Y, top + MinimumSelectionSize, ActualHeight);
        }

        SetSelectionBounds(new Rect(left, top, right - left, bottom - top));
    }

    private SelectionInteraction HitTestSelection(System.Windows.Point point)
    {
        var nearLeft = Math.Abs(point.X - _selectionBounds.Left) <= EdgeHitTolerance;
        var nearRight = Math.Abs(point.X - _selectionBounds.Right) <= EdgeHitTolerance;
        var nearTop = Math.Abs(point.Y - _selectionBounds.Top) <= EdgeHitTolerance;
        var nearBottom = Math.Abs(point.Y - _selectionBounds.Bottom) <= EdgeHitTolerance;
        var insideHorizontal = point.X >= _selectionBounds.Left - EdgeHitTolerance
            && point.X <= _selectionBounds.Right + EdgeHitTolerance;
        var insideVertical = point.Y >= _selectionBounds.Top - EdgeHitTolerance
            && point.Y <= _selectionBounds.Bottom + EdgeHitTolerance;

        if (nearLeft && nearTop)
        {
            return SelectionInteraction.TopLeft;
        }

        if (nearRight && nearTop)
        {
            return SelectionInteraction.TopRight;
        }

        if (nearLeft && nearBottom)
        {
            return SelectionInteraction.BottomLeft;
        }

        if (nearRight && nearBottom)
        {
            return SelectionInteraction.BottomRight;
        }

        if (nearLeft && insideVertical)
        {
            return SelectionInteraction.Left;
        }

        if (nearRight && insideVertical)
        {
            return SelectionInteraction.Right;
        }

        if (nearTop && insideHorizontal)
        {
            return SelectionInteraction.Top;
        }

        if (nearBottom && insideHorizontal)
        {
            return SelectionInteraction.Bottom;
        }

        return _selectionBounds.Contains(point)
            ? SelectionInteraction.Move
            : SelectionInteraction.None;
    }

    private SelectionInteraction FindNearestEdge(System.Windows.Point point)
    {
        var candidates = new[]
        {
            (
                Mode: SelectionInteraction.Left,
                Distance: DistanceToSegment(
                    point,
                    new System.Windows.Point(_selectionBounds.Left, _selectionBounds.Top),
                    new System.Windows.Point(_selectionBounds.Left, _selectionBounds.Bottom))),
            (
                Mode: SelectionInteraction.Right,
                Distance: DistanceToSegment(
                    point,
                    new System.Windows.Point(_selectionBounds.Right, _selectionBounds.Top),
                    new System.Windows.Point(_selectionBounds.Right, _selectionBounds.Bottom))),
            (
                Mode: SelectionInteraction.Top,
                Distance: DistanceToSegment(
                    point,
                    new System.Windows.Point(_selectionBounds.Left, _selectionBounds.Top),
                    new System.Windows.Point(_selectionBounds.Right, _selectionBounds.Top))),
            (
                Mode: SelectionInteraction.Bottom,
                Distance: DistanceToSegment(
                    point,
                    new System.Windows.Point(_selectionBounds.Left, _selectionBounds.Bottom),
                    new System.Windows.Point(_selectionBounds.Right, _selectionBounds.Bottom)))
        };

        return candidates.OrderBy(candidate => candidate.Distance).First().Mode;
    }

    private static double DistanceToSegment(
        System.Windows.Point point,
        System.Windows.Point start,
        System.Windows.Point end)
    {
        var segment = end - start;
        var lengthSquared = segment.X * segment.X + segment.Y * segment.Y;
        if (lengthSquared <= double.Epsilon)
        {
            return (point - start).Length;
        }

        var fromStart = point - start;
        var ratio = Math.Clamp(
            (fromStart.X * segment.X + fromStart.Y * segment.Y) / lengthSquared,
            0,
            1);
        var closest = start + segment * ratio;
        return (point - closest).Length;
    }

    private void UpdatePointerCursor(System.Windows.Point point)
    {
        var interaction = SelectionInteraction.None;
        if (_hasConfirmedSelection)
        {
            interaction = HitTestSelection(point);
            if (interaction == SelectionInteraction.None)
            {
                interaction = FindNearestEdge(point);
            }
        }

        Cursor = interaction switch
        {
            SelectionInteraction.Move => Cursors.SizeAll,
            SelectionInteraction.Left or SelectionInteraction.Right => Cursors.SizeWE,
            SelectionInteraction.Top or SelectionInteraction.Bottom => Cursors.SizeNS,
            SelectionInteraction.TopLeft or SelectionInteraction.BottomRight => Cursors.SizeNWSE,
            SelectionInteraction.TopRight or SelectionInteraction.BottomLeft => Cursors.SizeNESW,
            _ => Cursors.Cross
        };
    }

    private void SetSelectionBounds(Rect bounds)
    {
        var left = Math.Clamp(bounds.Left, 0, ActualWidth);
        var top = Math.Clamp(bounds.Top, 0, ActualHeight);
        var right = Math.Clamp(bounds.Right, left, ActualWidth);
        var bottom = Math.Clamp(bounds.Bottom, top, ActualHeight);
        _selectionBounds = new Rect(left, top, right - left, bottom - top);

        Canvas.SetLeft(SelectionFrame, _selectionBounds.Left);
        Canvas.SetTop(SelectionFrame, _selectionBounds.Top);
        SelectionFrame.Width = _selectionBounds.Width;
        SelectionFrame.Height = _selectionBounds.Height;
        SelectionFrame.Visibility = Visibility.Visible;
        UpdateDimmer();
        PositionSelectionHandles();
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

    private void ConfirmSelection()
    {
        if (_selectionBounds.Width < MinimumSelectionSize || _selectionBounds.Height < MinimumSelectionSize)
        {
            ResetSelection();
            return;
        }

        _selectedImage = CreateSelectedImage();
        _hasConfirmedSelection = true;
        SelectionSizeText.Text = $"{_selectedImage.PixelWidth} × {_selectedImage.PixelHeight}";
        InstructionPanel.Visibility = Visibility.Collapsed;
        SelectionHandles.Visibility = Visibility.Visible;
        PositionSelectionHandles();
        ShowToolbars();
        UpdatePointerCursor(_lastPointerPosition);
        DiagnosticLog.Write($"截图选区已确认，尺寸：{_selectedImage.PixelWidth}×{_selectedImage.PixelHeight}，等待用户操作。");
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

    private BitmapSource CreateOutputImage(bool includeConfiguredShadow)
    {
        var selectedImage = CreateSelectedImage();
        var applyShadow = includeConfiguredShadow && _hasShadow;
        if (!_isRounded && !applyShadow)
        {
            return selectedImage;
        }

        var shadowPadding = applyShadow ? 18 : 0;
        var outputWidth = selectedImage.PixelWidth + shadowPadding * 2;
        var outputHeight = selectedImage.PixelHeight + shadowPadding * 2;
        var surface = new Grid
        {
            Width = outputWidth,
            Height = outputHeight,
            Background = Brushes.Transparent
        };

        var imageBorder = new Border
        {
            Width = selectedImage.PixelWidth,
            Height = selectedImage.PixelHeight,
            Margin = new Thickness(shadowPadding),
            CornerRadius = _isRounded ? new CornerRadius(14) : new CornerRadius(0),
            Background = new ImageBrush(selectedImage)
            {
                Stretch = Stretch.Fill
            }
        };

        if (applyShadow)
        {
            imageBorder.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 16,
                ShadowDepth = 3,
                Opacity = 0.55
            };
        }

        surface.Children.Add(imageBorder);
        surface.Measure(new System.Windows.Size(outputWidth, outputHeight));
        surface.Arrange(new Rect(0, 0, outputWidth, outputHeight));
        surface.UpdateLayout();

        var rendered = new RenderTargetBitmap(
            outputWidth,
            outputHeight,
            96,
            96,
            PixelFormats.Pbgra32);
        rendered.Render(surface);
        rendered.Freeze();
        return rendered;
    }

    private void ShowToolbars()
    {
        TopToolbar.Visibility = Visibility.Visible;
        BottomToolbar.Visibility = Visibility.Visible;
        BottomToolbarScroller.Width = Math.Max(280, Math.Min(ActualWidth - 24, 1320));
        UpdateLayout();

        const double gap = 10;
        const double screenPadding = 12;
        var topFitsOutside = _selectionBounds.Top - TopToolbar.ActualHeight - gap >= screenPadding;
        var bottomFitsOutside = _selectionBounds.Bottom + BottomToolbar.ActualHeight + gap <= ActualHeight - screenPadding;

        if (!bottomFitsOutside)
        {
            var maximumInsideWidth = Math.Max(280, ActualWidth - screenPadding * 2);
            BottomToolbarScroller.Width = Math.Clamp(
                _selectionBounds.Width - gap * 2,
                280,
                Math.Min(1000, maximumInsideWidth));
            UpdateLayout();
        }

        var topY = topFitsOutside
            ? _selectionBounds.Top - TopToolbar.ActualHeight - gap
            : Math.Clamp(
                _selectionBounds.Top + gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - TopToolbar.ActualHeight - screenPadding));

        var bottomY = bottomFitsOutside
            ? _selectionBounds.Bottom + gap
            : Math.Clamp(
                _selectionBounds.Bottom - BottomToolbar.ActualHeight - gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - BottomToolbar.ActualHeight - screenPadding));

        if (!topFitsOutside
            && !bottomFitsOutside
            && bottomY < topY + TopToolbar.ActualHeight + gap)
        {
            bottomY = Math.Clamp(
                topY + TopToolbar.ActualHeight + gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - BottomToolbar.ActualHeight - screenPadding));
        }

        var topX = GetToolbarHorizontalPosition(TopToolbar.ActualWidth, screenPadding);
        var bottomX = GetToolbarHorizontalPosition(BottomToolbar.ActualWidth, screenPadding);

        Canvas.SetLeft(TopToolbar, topX);
        Canvas.SetTop(TopToolbar, topY);
        Canvas.SetLeft(BottomToolbar, bottomX);
        Canvas.SetTop(BottomToolbar, bottomY);
    }

    private double GetToolbarHorizontalPosition(double toolbarWidth, double screenPadding)
    {
        var centered = _selectionBounds.Left + (_selectionBounds.Width - toolbarWidth) / 2;
        return Math.Clamp(
            centered,
            screenPadding,
            Math.Max(screenPadding, ActualWidth - toolbarWidth - screenPadding));
    }

    private void PositionInitialToolbar()
    {
        TopToolbar.Visibility = Visibility.Visible;
        BottomToolbar.Visibility = Visibility.Collapsed;
        TopToolbar.UpdateLayout();
        Canvas.SetLeft(TopToolbar, Math.Max(12, (ActualWidth - TopToolbar.ActualWidth) / 2));
        Canvas.SetTop(TopToolbar, 18);
    }

    private void HideToolbars()
    {
        TopToolbar.Visibility = Visibility.Collapsed;
        BottomToolbar.Visibility = Visibility.Collapsed;
    }

    private void ResetSelection()
    {
        EndPointerInteraction();
        _selectedImage = null;
        _selectionBounds = Rect.Empty;
        _hasConfirmedSelection = false;
        SelectionFrame.Visibility = Visibility.Collapsed;
        SelectionHandles.Visibility = Visibility.Collapsed;
        BottomToolbar.Visibility = Visibility.Collapsed;
        DimTop.Visibility = Visibility.Collapsed;
        DimBottom.Visibility = Visibility.Collapsed;
        DimLeft.Visibility = Visibility.Collapsed;
        DimRight.Visibility = Visibility.Collapsed;
        FullDimmer.Visibility = Visibility.Visible;
        InstructionPanel.Visibility = Visibility.Visible;
        SelectionSizeText.Text = _fixedPixelSize is null
            ? "等待框选"
            : $"{(int)_fixedPixelSize.Value.Width} × {(int)_fixedPixelSize.Value.Height}";
        PositionInitialToolbar();
        PositionInstruction();
        Cursor = Cursors.Cross;
    }

    private void PositionInstruction()
    {
        InstructionPanel.UpdateLayout();
        TopToolbar.UpdateLayout();
        Canvas.SetLeft(InstructionPanel, Math.Max(12, (ActualWidth - InstructionPanel.ActualWidth) / 2));
        Canvas.SetTop(InstructionPanel, Math.Max(76, Canvas.GetTop(TopToolbar) + TopToolbar.ActualHeight + 12));
    }

    private void InitializeSelectionHandles()
    {
        for (var index = 0; index < 8; index++)
        {
            var handle = new Ellipse
            {
                Width = HandleDiameter,
                Height = HandleDiameter,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(52, 120, 246)),
                StrokeThickness = 1.5
            };
            _selectionHandles.Add(handle);
            SelectionHandles.Children.Add(handle);
        }
    }

    private void PositionSelectionHandles()
    {
        if (_selectionBounds.IsEmpty || _selectionHandles.Count != 8)
        {
            return;
        }

        var middleX = _selectionBounds.Left + _selectionBounds.Width / 2;
        var middleY = _selectionBounds.Top + _selectionBounds.Height / 2;
        var positions = new[]
        {
            new System.Windows.Point(_selectionBounds.Left, _selectionBounds.Top),
            new System.Windows.Point(middleX, _selectionBounds.Top),
            new System.Windows.Point(_selectionBounds.Right, _selectionBounds.Top),
            new System.Windows.Point(_selectionBounds.Right, middleY),
            new System.Windows.Point(_selectionBounds.Right, _selectionBounds.Bottom),
            new System.Windows.Point(middleX, _selectionBounds.Bottom),
            new System.Windows.Point(_selectionBounds.Left, _selectionBounds.Bottom),
            new System.Windows.Point(_selectionBounds.Left, middleY)
        };

        for (var index = 0; index < positions.Length; index++)
        {
            Canvas.SetLeft(_selectionHandles[index], positions[index].X - HandleDiameter / 2);
            Canvas.SetTop(_selectionHandles[index], positions[index].Y - HandleDiameter / 2);
        }
    }

    private void InitializeSizePresets()
    {
        var presets = new[]
        {
            new SizePreset("社媒", "方形图 500", 500, 500),
            new SizePreset("社媒", "方形图 1024", 1024, 1024),
            new SizePreset("社媒", "公众号封面", 900, 383),
            new SizePreset("社媒", "视频号封面", 720, 960),
            new SizePreset("社媒", "小红书封面", 720, 960),
            new SizePreset("社媒", "抖音封面", 720, 960),
            new SizePreset("社媒", "微博焦点图", 560, 260),
            new SizePreset("社媒", "微博封面图", 960, 300),
            new SizePreset("社媒", "Bilibili 封面图", 960, 720),
            new SizePreset("社媒", "Instagram 帖子", 1080, 1080),
            new SizePreset("社媒", "Instagram 快拍", 1920, 1080),
            new SizePreset("社媒", "YouTube 封面", 1280, 720),
            new SizePreset("手机", "小屏手机", 720, 1280),
            new SizePreset("手机", "标准手机", 1920, 1080),
            new SizePreset("手机", "长屏手机", 2340, 1080),
            new SizePreset("手机", "iPhone SE", 750, 1170),
            new SizePreset("手机", "iPhone 标准", 2532, 1170),
            new SizePreset("手机", "iPhone Pro Max", 2796, 1290),
            new SizePreset("平板", "Android 平板", 1280, 800),
            new SizePreset("平板", "iPad mini", 2266, 1488),
            new SizePreset("平板", "iPad 11", 2388, 1668),
            new SizePreset("平板", "Android 平板高清", 2560, 1600),
            new SizePreset("桌面", "MacBook Air 13", 2940, 1912),
            new SizePreset("桌面", "1080p 显示器", 1920, 1080),
            new SizePreset("桌面", "2K 显示器", 2560, 1440),
            new SizePreset("纸张", "A6", 297, 420),
            new SizePreset("纸张", "A5", 420, 595),
            new SizePreset("纸张", "A4", 595, 842),
            new SizePreset("纸张", "A4 高清", 1240, 1754),
            new SizePreset("纸张", "A3", 842, 1191),
            new SizePreset("视频 / 幻灯片", "方形视频", 1080, 1080),
            new SizePreset("视频 / 幻灯片", "竖屏视频", 1920, 1080),
            new SizePreset("视频 / 幻灯片", "横屏 720p", 1280, 720),
            new SizePreset("视频 / 幻灯片", "横屏 1080p", 1920, 1080),
            new SizePreset("视频 / 幻灯片", "幻灯片 4:3", 1024, 768)
        };

        PresetSizeComboBox.ItemsSource = presets;
        PresetSizeComboBox.SelectedIndex = 0;
    }

    private void SizeButton_Click(object sender, RoutedEventArgs e)
    {
        SizePopup.IsOpen = !SizePopup.IsOpen;
    }

    private void FreeSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _fixedPixelSize = null;
        SizeModeText.Text = "自由尺寸";
        InstructionText.Text = "拖动选择截图区域 · Esc 或右键取消";
        SizePopup.IsOpen = false;
        ResetSelection();
        RefocusOverlay();
    }

    private void ApplyCustomSizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadPositiveInteger(CustomWidthTextBox, out var width)
            || !TryReadPositiveInteger(CustomHeightTextBox, out var height))
        {
            return;
        }

        ApplyFixedSize(width, height, "固定尺寸");
    }

    private void ApplyPresetSizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (PresetSizeComboBox.SelectedItem is not SizePreset preset)
        {
            return;
        }

        ApplyFixedSize(preset.Width, preset.Height, preset.Name);
    }

    private void ApplyFixedSize(int width, int height, string name)
    {
        _fixedPixelSize = new System.Windows.Size(width, height);
        SizeModeText.Text = name;
        CustomWidthTextBox.Text = width.ToString();
        CustomHeightTextBox.Text = height.ToString();
        SizePopup.IsOpen = false;
        _hasConfirmedSelection = false;
        _selectedImage = null;
        InstructionText.Text = "移动鼠标定位固定尺寸 · 单击确认 · Esc 或右键取消";
        InstructionPanel.Visibility = Visibility.Visible;
        BottomToolbar.Visibility = Visibility.Collapsed;
        SelectionHandles.Visibility = Visibility.Collapsed;

        var pointer = Mouse.GetPosition(CaptureSurface);
        if (pointer.X < 0 || pointer.Y < 0 || pointer.X > ActualWidth || pointer.Y > ActualHeight)
        {
            pointer = new System.Windows.Point(ActualWidth / 2, ActualHeight / 2);
        }

        _lastPointerPosition = pointer;
        UpdateFixedSelectionPreview(pointer);
        RefocusOverlay();
    }

    private void UpdateFixedSelectionPreview(System.Windows.Point center)
    {
        if (_fixedPixelSize is null)
        {
            return;
        }

        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        var width = Math.Min(ActualWidth, _fixedPixelSize.Value.Width / Math.Max(0.01, scaleX));
        var height = Math.Min(ActualHeight, _fixedPixelSize.Value.Height / Math.Max(0.01, scaleY));
        var left = Math.Clamp(center.X - width / 2, 0, Math.Max(0, ActualWidth - width));
        var top = Math.Clamp(center.Y - height / 2, 0, Math.Max(0, ActualHeight - height));
        SetSelectionBounds(new Rect(left, top, width, height));
        SelectionSizeText.Text = GetCurrentPixelSizeText();
        SelectionHandles.Visibility = Visibility.Collapsed;
        PositionFixedSelectionChrome();
    }

    private void PositionFixedSelectionChrome()
    {
        TopToolbar.Visibility = Visibility.Visible;
        BottomToolbar.Visibility = Visibility.Collapsed;
        InstructionPanel.Visibility = Visibility.Visible;
        TopToolbar.UpdateLayout();
        InstructionPanel.UpdateLayout();

        const double screenPadding = 12;
        const double selectionGap = 10;
        const double groupGap = 7;
        var groupHeight = InstructionPanel.ActualHeight + groupGap + TopToolbar.ActualHeight;
        var groupTop = _selectionBounds.Top - selectionGap - groupHeight;
        if (groupTop < screenPadding)
        {
            groupTop = _selectionBounds.Bottom + selectionGap;
        }

        groupTop = Math.Clamp(
            groupTop,
            screenPadding,
            Math.Max(screenPadding, ActualHeight - groupHeight - screenPadding));

        var instructionX = Math.Clamp(
            _selectionBounds.Left + (_selectionBounds.Width - InstructionPanel.ActualWidth) / 2,
            screenPadding,
            Math.Max(screenPadding, ActualWidth - InstructionPanel.ActualWidth - screenPadding));
        var toolbarX = Math.Clamp(
            _selectionBounds.Left + (_selectionBounds.Width - TopToolbar.ActualWidth) / 2,
            screenPadding,
            Math.Max(screenPadding, ActualWidth - TopToolbar.ActualWidth - screenPadding));

        Canvas.SetLeft(InstructionPanel, instructionX);
        Canvas.SetTop(InstructionPanel, groupTop);
        Canvas.SetLeft(TopToolbar, toolbarX);
        Canvas.SetTop(TopToolbar, groupTop + InstructionPanel.ActualHeight + groupGap);
    }

    private void RefocusOverlay()
    {
        Dispatcher.BeginInvoke(() =>
        {
            Activate();
            Focus();
            Keyboard.Focus(CaptureSurface);
        });
    }

    private static bool TryReadPositiveInteger(TextBox textBox, out int value)
    {
        var isValid = int.TryParse(textBox.Text.Trim(), out value) && value > 0;
        textBox.BorderBrush = isValid
            ? new SolidColorBrush(Color.FromRgb(171, 180, 193))
            : Brushes.IndianRed;
        textBox.ToolTip = isValid ? null : "仅支持输入正整数";
        if (!isValid)
        {
            textBox.Focus();
            textBox.SelectAll();
        }

        return isValid;
    }

    private static void PositiveIntegerTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = e.Text.Any(character => !char.IsDigit(character));
    }

    private void CornerButton_Click(object sender, RoutedEventArgs e)
    {
        _isRounded = !_isRounded;
        ApplyRoundedAppearance();
        RoundedChanged?.Invoke(_isRounded);
    }

    private void ApplyRoundedAppearance()
    {
        SelectionFrame.CornerRadius = _isRounded ? new CornerRadius(14) : new CornerRadius(0);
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
        if (_selectedImage is null || _isProcessing)
        {
            return;
        }

        try
        {
            SetProcessing(true);
            var outputImage = CreateOutputImage(includeConfiguredShadow: false);
            PinRequested?.Invoke(this, new PinRequestedEventArgs
            {
                Image = outputImage,
                ScreenBounds = new Rect(
                    Left + _selectionBounds.Left,
                    Top + _selectionBounds.Top,
                    _selectionBounds.Width,
                    _selectionBounds.Height)
            });
            Close();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"钉图失败：{error}");
            MessageBox.Show("钉图失败，请重试。", "浮光", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetProcessing(false);
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImage is null || _isProcessing)
        {
            return;
        }

        try
        {
            SetProcessing(true);
            SelectionCompleted?.Invoke(this, CreateOutputImage(includeConfiguredShadow: true));
            Close();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"复制截图失败：{error}");
            MessageBox.Show("复制失败，剪贴板正被占用，请稍后重试。", "浮光", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetProcessing(false);
        }
    }

    private void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedImage is null || _isProcessing)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "保存截图",
            Filter = "PNG 图片|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = $"浮光截图_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            SetProcessing(true);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(CreateOutputImage(includeConfiguredShadow: true)));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
            DiagnosticLog.Write($"截图已保存：{dialog.FileName}");
            Close();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存截图失败：{error}");
            MessageBox.Show($"截图保存失败：{error.Message}", "浮光", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetProcessing(false);
        }
    }

    private void SetProcessing(bool isProcessing)
    {
        _isProcessing = isProcessing;
        PinButton.IsEnabled = !isProcessing;
        CopyButton.IsEnabled = !isProcessing;
        DownloadButton.IsEnabled = !isProcessing;
        CloseButton.IsEnabled = !isProcessing;
        Cursor = isProcessing ? Cursors.Wait : Cursors.Cross;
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
            e.Handled = true;
            SizePopup.IsOpen = false;
            Close();
        }
    }

    private string GetCurrentPixelSizeText()
    {
        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        var width = Math.Max(0, (int)Math.Round(_selectionBounds.Width * scaleX));
        var height = Math.Max(0, (int)Math.Round(_selectionBounds.Height * scaleY));
        return $"{width} × {height}";
    }

    private System.Windows.Point ClampPoint(System.Windows.Point point)
    {
        return new System.Windows.Point(
            Math.Clamp(point.X, 0, ActualWidth),
            Math.Clamp(point.Y, 0, ActualHeight));
    }

    private static bool ChangesLeft(SelectionInteraction interaction)
    {
        return interaction is SelectionInteraction.Left
            or SelectionInteraction.TopLeft
            or SelectionInteraction.BottomLeft;
    }

    private static bool ChangesRight(SelectionInteraction interaction)
    {
        return interaction is SelectionInteraction.Right
            or SelectionInteraction.TopRight
            or SelectionInteraction.BottomRight;
    }

    private static bool ChangesTop(SelectionInteraction interaction)
    {
        return interaction is SelectionInteraction.Top
            or SelectionInteraction.TopLeft
            or SelectionInteraction.TopRight;
    }

    private static bool ChangesBottom(SelectionInteraction interaction)
    {
        return interaction is SelectionInteraction.Bottom
            or SelectionInteraction.BottomLeft
            or SelectionInteraction.BottomRight;
    }

    private enum SelectionInteraction
    {
        None,
        Create,
        Move,
        Left,
        Top,
        Right,
        Bottom,
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    private sealed record SizePreset(string Category, string Name, int Width, int Height)
    {
        public override string ToString()
        {
            return $"{Category} · {Name} · {Width} × {Height}";
        }
    }
}
