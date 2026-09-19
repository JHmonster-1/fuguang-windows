using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Jiyong.Spike.Services;
using Microsoft.Win32;
using ZXing;
using ZXing.Common;
using Forms = System.Windows.Forms;

namespace Jiyong.Spike;

public sealed class PinRequestedEventArgs : EventArgs
{
    public required BitmapSource Image { get; init; }

    public required Rect ScreenBounds { get; init; }
}

public partial class SelectionOverlay : Window
{
    private const double MinimumSelectionSize = 4;
    private const double MinimumRectangleSize = 4;
    private const double EdgeHitTolerance = 8;
    private const double HandleDiameter = 9;
    private const double AnnotationHandleDiameter = 10;
    private const double MinimumRectangleStrokeWidth = 1;
    private const double MaximumRectangleStrokeWidth = 64;
    private const double MinimumTextRegionWidth = 32;
    private const double TextRegionPadding = 10;
    private const double TextMeasurementSafetyPadding = 24;
    private const int MagnifierSampleWidth = 22;
    private const int MagnifierSampleHeight = 16;
    private const double MagnifierPanelWidth = 224;
    private const double MagnifierPanelHeight = 297;
    private const double MagnifierPointerOffset = 18;

    private readonly ScreenCaptureResult _capture;
    private readonly BitmapSource _captureBgra32;
    private readonly bool _enableQrDetection;
    private readonly bool _enableAutoElementDetection;
    private readonly BaiduImageTranslationService _imageTranslationService = new();
    private readonly List<Ellipse> _selectionHandles = [];
    private readonly List<Ellipse> _rectangleAnnotationHandles = [];
    private readonly List<RectangleAnnotationState> _rectangleAnnotations = [];
    private readonly Stack<List<RectangleAnnotationState>> _undoRectangleHistory = [];
    private readonly Stack<List<RectangleAnnotationState>> _redoRectangleHistory = [];
    private System.Windows.Point _pointerAnchor;
    private System.Windows.Point _lastPointerPosition;
    private Rect _boundsAtDragStart;
    private Rect _selectionBounds;
    private Rect _rectangleBoundsAtDragStart;
    private System.Windows.Point _arrowStartAtDragStart;
    private System.Windows.Point _arrowEndAtDragStart;
    private System.Windows.Point[] _arrowPointsAtDragStart = [];
    private BitmapSource? _selectedImage;
    private SelectionInteraction _interaction;
    private RectangleInteraction _rectangleInteraction;
    private AnnotationTool _activeAnnotationTool;
    private Guid? _selectedRectangleId;
    private List<RectangleAnnotationState>? _rectangleHistoryBeforeInteraction;
    private System.Windows.Size? _fixedPixelSize;
    private bool _hasConfirmedSelection;
    private bool _isRounded;
    private bool _hasShadow;
    private bool _isProcessing;
    private bool _isSyncingRectangleStyleControls;
    private bool _isSyncingArrowStyleControls;
    private bool _isSyncingTextStyleControls;
    private bool _isSyncingMosaicStyleControls;
    private bool _isSyncingBrushStyleControls;
    private bool _isArrowPolylineCreating;
    private bool _isTextEditing;
    private bool _isUpdatingTextEditor;
    private bool _arrowCreateDragged;
    private Guid? _textEditCandidateId;
    private System.Windows.Point _textEditCandidatePoint;
    private List<RectangleAnnotationState>? _textHistoryBeforeEditing;
    private double _rectangleStrokeWidth = 2;
    private double _rectangleFillTransparency = 100;
    private Color _rectangleStrokeColor = Color.FromRgb(255, 59, 48);
    private Color _rectangleFillColor = Color.FromRgb(255, 59, 48);
    private double _ellipseStrokeWidth = 2;
    private double _ellipseFillTransparency = 100;
    private Color _ellipseStrokeColor = Color.FromRgb(255, 59, 48);
    private Color _ellipseFillColor = Color.FromRgb(255, 59, 48);
    private double _arrowStrokeWidth = 2;
    private Color _arrowColor = Color.FromRgb(255, 59, 48);
    private ArrowHeadStyle _arrowHeadStyle = ArrowHeadStyle.Single;
    private double _textFontSize = 14;
    private Color _textColor = Color.FromRgb(255, 59, 48);
    private Color _textFillColor = Colors.Transparent;
    private double _textFillTransparency = 100;
    private MosaicKind _mosaicKind = MosaicKind.Pixel;
    private double _mosaicSize = 12;
    private double _brushSize = 4;
    private Color _brushColor = Color.FromRgb(255, 59, 48);
    private bool _isWatermarkPanelOpen;
    private bool _watermarkVisible;
    private string _watermarkText = "即用";
    private double _watermarkTransparency = 85;
    private double _watermarkAngle = 45;
    private Color _watermarkColor = Color.FromRgb(17, 17, 17);
    private bool _isSyncingWatermarkControls = true;
    private Canvas? _liveWatermarkLayer;
    private CancellationTokenSource? _qrDetectionCancellation;
    private CancellationTokenSource? _translationCancellation;
    private string? _qrCodeContent;
    private BitmapSource? _translatedImage;
    private Rect _translatedSelectionBounds = Rect.Empty;
    private Color _magnifierColor = Colors.Black;
    private bool _magnifierUsesRgb;
    private IReadOnlyList<AutoSelectionCandidate> _autoSelectionCandidates = [];
    private int _autoSelectionIndex;
    private bool _isAutoSelectionPreview;
    private bool _isAutoSelectionFullscreen;
    private bool _isAutoSelectionPressPending;
    private bool _isPointerPreviewUpdateQueued;
    private bool _queuedAutomaticSelectionUpdate;
    private System.Windows.Point _queuedPointerPreviewPoint;
    private IntPtr _overlayHandle;

    public SelectionOverlay(
        ScreenCaptureResult capture,
        bool initialRounded = false,
        bool diagnosticsMode = false,
        bool enableQrDetection = true,
        bool enableAutoElementDetection = true)
    {
        InitializeComponent();
        AddHandler(
            Keyboard.PreviewKeyDownEvent,
            new System.Windows.Input.KeyEventHandler(Window_KeyDown),
            handledEventsToo: true);
        _isSyncingWatermarkControls = false;
        SyncWatermarkControls();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }

        _capture = capture;
        _enableQrDetection = enableQrDetection;
        _enableAutoElementDetection = enableAutoElementDetection;
        _captureBgra32 = capture.Image.Format == PixelFormats.Bgra32
            ? capture.Image
            : new FormatConvertedBitmap(capture.Image, PixelFormats.Bgra32, null, 0);
        if (_captureBgra32.CanFreeze)
        {
            _captureBgra32.Freeze();
        }
        _isRounded = initialRounded;
        DesktopImage.Source = capture.Image;
        ApplyRoundedAppearance();

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        InitializeSelectionHandles();
        InitializeRectangleAnnotationHandles();
        InitializeSizePresets();
        CustomWidthTextBox.PreviewTextInput += PositiveIntegerTextBox_PreviewTextInput;
        CustomHeightTextBox.PreviewTextInput += PositiveIntegerTextBox_PreviewTextInput;

        Loaded += SelectionOverlay_Loaded;
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= ApplyQueuedPointerPreviewUpdate;
            _isPointerPreviewUpdateQueued = false;
            _queuedAutomaticSelectionUpdate = false;
            _qrDetectionCancellation?.Cancel();
            _qrDetectionCancellation?.Dispose();
            _qrDetectionCancellation = null;
            _translationCancellation?.Cancel();
            _translationCancellation?.Dispose();
            _translationCancellation = null;
        };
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
                UpdateMagnifier(_lastPointerPosition);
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
        _lastPointerPosition = ClampPoint(Mouse.GetPosition(CaptureSurface));
        _overlayHandle = new WindowInteropHelper(this).Handle;
        InstructionText.Text = GetFreeSelectionInstruction();
        if (_enableAutoElementDetection)
        {
            UpdateAutomaticSelection(_lastPointerPosition, forceRefresh: true);
        }
        else
        {
            SelectionSizeText.Text = "等待框选";
            UpdateDimmer();
        }
        UpdateMagnifier(_lastPointerPosition);
        Activate();
        Focus();
    }

    private void CaptureSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isTextEditing)
        {
            if (TextEditor.IsMouseOver)
            {
                return;
            }

            FinishTextEditing();
        }

        if (_isProcessing
            || TopToolbar.IsMouseOver
            || BottomToolbar.IsMouseOver
            || RectangleStylePanel.IsMouseOver
            || ArrowStylePanel.IsMouseOver
            || TextStylePanel.IsMouseOver
            || MosaicStylePanel.IsMouseOver
            || BrushStylePanel.IsMouseOver
            || WatermarkStylePanel.IsMouseOver
            || SizePopup.IsMouseOver)
        {
            return;
        }

        var point = ClampPoint(e.GetPosition(CaptureSurface));
        _lastPointerPosition = point;
        UpdateMagnifier(point);
        SizePopup.IsOpen = false;

        if (_fixedPixelSize is not null && !_hasConfirmedSelection)
        {
            UpdateFixedSelectionPreview(point);
            ConfirmSelection();
            e.Handled = true;
            return;
        }

        if (!_hasConfirmedSelection
            && _fixedPixelSize is null
            && _isAutoSelectionPreview
            && !_selectionBounds.IsEmpty)
        {
            ConfirmSelection();
            _isAutoSelectionPressPending = true;
            _pointerAnchor = point;
            CaptureSurface.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_hasConfirmedSelection)
        {
            if (_isArrowPolylineCreating)
            {
                CommitArrowPolylinePoint(point, finish: e.ClickCount >= 2);
                e.Handled = true;
                return;
            }

            var selectionResizeInteraction = HitTestSelection(point);
            if (selectionResizeInteraction is not (SelectionInteraction.None or SelectionInteraction.Move))
            {
                _interaction = selectionResizeInteraction;
                _boundsAtDragStart = _selectionBounds;
                _pointerAnchor = point;
                HideToolbars();
                CaptureSurface.CaptureMouse();
                e.Handled = true;
                return;
            }

            if (_activeAnnotationTool != AnnotationTool.Move
                && TryBeginRectanglePointerInteraction(point))
            {
                if (!_isTextEditing)
                {
                    CaptureSurface.CaptureMouse();
                }
                e.Handled = true;
                return;
            }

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
        QueuePointerPreviewUpdate(point);

        if (_isAutoSelectionPressPending)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndAutomaticSelectionPress();
                return;
            }

            if (Math.Abs(point.X - _pointerAnchor.X) >= SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(point.Y - _pointerAnchor.Y) >= SystemParameters.MinimumVerticalDragDistance)
            {
                BeginManualSelectionFromAutomaticPreview(point);
            }

            e.Handled = true;
            return;
        }

        if (_isArrowPolylineCreating && _rectangleInteraction == RectangleInteraction.None)
        {
            UpdateArrowPolylinePreview(ClampPointToSelection(point));
            e.Handled = true;
            return;
        }

        if (_rectangleInteraction != RectangleInteraction.None)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndRectanglePointerInteraction(commitChanges: true);
                _textEditCandidateId = null;
                return;
            }

            if (_textEditCandidateId is not null
                && (Math.Abs(point.X - _pointerAnchor.X) >= SystemParameters.MinimumHorizontalDragDistance
                    || Math.Abs(point.Y - _pointerAnchor.Y) >= SystemParameters.MinimumVerticalDragDistance))
            {
                _textEditCandidateId = null;
            }

            if (_rectangleInteraction == RectangleInteraction.Create
                && FindSelectedRectangle()?.Tool == AnnotationTool.Arrow
                && (point - _pointerAnchor).Length >= MinimumRectangleSize)
            {
                _arrowCreateDragged = true;
            }

            UpdateRectanglePointerInteraction(point);
            e.Handled = true;
            return;
        }

        if (_interaction == SelectionInteraction.None)
        {
            if (_fixedPixelSize is not null && !_hasConfirmedSelection && !SizePopup.IsOpen)
            {
                UpdateFixedSelectionPreview(point);
                Cursor = Cursors.Cross;
                return;
            }

            if (!_hasConfirmedSelection && _fixedPixelSize is null)
            {
                if (_enableAutoElementDetection)
                {
                    QueuePointerPreviewUpdate(point, updateAutomaticSelection: true);
                }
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
        if (_isAutoSelectionPressPending)
        {
            EndAutomaticSelectionPress();
            e.Handled = true;
            return;
        }

        if (_rectangleInteraction != RectangleInteraction.None)
        {
            if (_rectangleInteraction == RectangleInteraction.Create
                && FindSelectedRectangle()?.Tool == AnnotationTool.Arrow
                && !_arrowCreateDragged)
            {
                BeginArrowPolylineCreation();
                e.Handled = true;
                return;
            }

            var textEditCandidateId = _textEditCandidateId;
            var textEditCandidatePoint = _textEditCandidatePoint;
            _textEditCandidateId = null;
            EndRectanglePointerInteraction(commitChanges: true);
            if (textEditCandidateId is not null
                && _selectedRectangleId == textEditCandidateId
                && _rectangleAnnotations.FirstOrDefault(item => item.Id == textEditCandidateId.Value)
                    is { Tool: AnnotationTool.Text } textAnnotation)
            {
                BeginExistingTextEditing(textAnnotation, textEditCandidatePoint);
            }
            e.Handled = true;
            return;
        }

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

    private bool TryBeginRectanglePointerInteraction(System.Windows.Point point)
    {
        var handleInteraction = HitTestRectangleHandle(point);
        if (handleInteraction != RectangleInteraction.None && _selectedRectangleId is not null)
        {
            var selected = FindSelectedRectangle();
            if (selected is null)
            {
                return false;
            }

            _rectangleHistoryBeforeInteraction = CaptureRectangleSnapshot();
            _rectangleBoundsAtDragStart = selected.Bounds;
            _arrowStartAtDragStart = selected.Start;
            _arrowEndAtDragStart = selected.End;
            _arrowPointsAtDragStart = [.. selected.Points];
            _pointerAnchor = point;
            _rectangleInteraction = handleInteraction;
            return true;
        }

        var hit = HitTestRectangleAnnotation(point);
        if (hit is not null)
        {
            if (hit.Tool == AnnotationTool.Text && _selectedRectangleId == hit.Id)
            {
                _textEditCandidateId = hit.Id;
                _textEditCandidatePoint = point;
            }
            else
            {
                _textEditCandidateId = null;
            }

            _activeAnnotationTool = hit.Tool;
            _selectedRectangleId = hit.Id;
            UpdateAnnotationToolButtons();
            _rectangleHistoryBeforeInteraction = CaptureRectangleSnapshot();
            _rectangleBoundsAtDragStart = hit.Bounds;
            _arrowStartAtDragStart = hit.Start;
            _arrowEndAtDragStart = hit.End;
            _arrowPointsAtDragStart = [.. hit.Points];
            _pointerAnchor = point;
            _rectangleInteraction = RectangleInteraction.Move;
            RefreshRectangleAnnotationVisuals();
            if (hit.Tool == AnnotationTool.Arrow)
            {
                UpdateArrowStyleFeedback();
            }
            else if (hit.Tool == AnnotationTool.Text)
            {
                SyncTextStyleControlsFromCurrentTarget();
            }
            else if (hit.Tool == AnnotationTool.Mosaic)
            {
                SyncMosaicStyleControlsFromCurrentTarget();
            }
            else if (hit.Tool == AnnotationTool.Brush)
            {
                SyncBrushStyleControlsFromCurrentTarget();
            }
            else
            {
                SyncRectangleStyleControlsFromCurrentTarget();
            }
            ShowToolbars();
            return true;
        }

        if (_activeAnnotationTool is not (AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Arrow or AnnotationTool.Text or AnnotationTool.Mosaic or AnnotationTool.Brush))
        {
            _selectedRectangleId = null;
            RefreshRectangleAnnotationVisuals();
            SyncRectangleStyleControlsFromCurrentTarget();
            return _rectangleAnnotations.Count > 0;
        }

        if (!_selectionBounds.Contains(point))
        {
            return true;
        }

        if (_activeAnnotationTool == AnnotationTool.Text)
        {
            BeginTextAnnotation(point);
            return true;
        }

        _rectangleHistoryBeforeInteraction = CaptureRectangleSnapshot();
        _pointerAnchor = point;
        _arrowCreateDragged = false;
        var style = _activeAnnotationTool switch
        {
            AnnotationTool.Arrow => new RectangleAnnotationStyle(_arrowStrokeWidth, _arrowColor, Colors.Transparent, 100),
            AnnotationTool.Mosaic => new RectangleAnnotationStyle(0, Colors.Transparent, Colors.Transparent, 100),
            AnnotationTool.Brush => new RectangleAnnotationStyle(_brushSize, _brushColor, Colors.Transparent, 100),
            _ => GetDefaultAnnotationStyle(_activeAnnotationTool)
        };
        var annotation = new RectangleAnnotationState(
            Guid.NewGuid(),
            new Rect(point, point),
            style.StrokeWidth,
            style.StrokeColor,
            style.FillColor,
            style.FillTransparency,
            point,
            point,
            _activeAnnotationTool is AnnotationTool.Arrow or AnnotationTool.Brush
                ? [point, point]
                : [],
            _arrowHeadStyle,
            _activeAnnotationTool,
            string.Empty,
            0,
            _mosaicKind,
            _mosaicSize);
        _rectangleAnnotations.Add(annotation);
        _selectedRectangleId = annotation.Id;
        _rectangleInteraction = RectangleInteraction.Create;
        RefreshRectangleAnnotationVisuals();
        return true;
    }

    private void UpdateRectanglePointerInteraction(System.Windows.Point rawPoint)
    {
        var point = ClampPointToSelection(rawPoint);
        switch (_rectangleInteraction)
        {
            case RectangleInteraction.Create:
                UpdateCreatingRectangle(point);
                break;
            case RectangleInteraction.Move:
                MoveRectangleAnnotation(point);
                break;
            default:
                ResizeRectangleAnnotation(point);
                break;
        }
    }

    private void UpdateCreatingRectangle(System.Windows.Point point)
    {
        var selected = FindSelectedRectangle();
        if (selected is null)
        {
            return;
        }

        if (selected.Tool == AnnotationTool.Brush)
        {
            var points = selected.Points.Length == 0
                ? new List<System.Windows.Point> { _pointerAnchor }
                : [.. selected.Points];
            if ((points[^1] - point).Length >= 1)
            {
                points.Add(point);
            }
            else
            {
                points[^1] = point;
            }

            ReplaceRectangle(selected with
            {
                Start = points[0],
                End = points[^1],
                Points = [.. points],
                Bounds = GetEditableBrushBounds(points)
            });
            RefreshRectangleAnnotationVisuals();
            return;
        }

        var bounds = NormalizeRect(_pointerAnchor, point);
        ReplaceRectangle(selected.Tool == AnnotationTool.Arrow
            ? selected with
            {
                Bounds = bounds,
                Start = _pointerAnchor,
                End = point,
                Points = [_pointerAnchor, point]
            }
            : selected with { Bounds = bounds });
        RefreshRectangleAnnotationVisuals();
    }

    private void MoveRectangleAnnotation(System.Windows.Point point)
    {
        var selected = FindSelectedRectangle();
        if (selected is null)
        {
            return;
        }

        var offset = point - _pointerAnchor;
        if (selected.Tool is AnnotationTool.Arrow or AnnotationTool.Brush)
        {
            var pointsAtDragStart = _arrowPointsAtDragStart.Length >= 2
                ? _arrowPointsAtDragStart
                : [_arrowStartAtDragStart, _arrowEndAtDragStart];
            var minimumX = pointsAtDragStart.Min(item => item.X);
            var maximumX = pointsAtDragStart.Max(item => item.X);
            var minimumY = pointsAtDragStart.Min(item => item.Y);
            var maximumY = pointsAtDragStart.Max(item => item.Y);
            var offsetX = Math.Clamp(
                offset.X,
                _selectionBounds.Left - minimumX,
                _selectionBounds.Right - maximumX);
            var offsetY = Math.Clamp(
                offset.Y,
                _selectionBounds.Top - minimumY,
                _selectionBounds.Bottom - maximumY);
            var arrowOffset = new Vector(offsetX, offsetY);
            var movedPoints = pointsAtDragStart
                .Select(item => item + arrowOffset)
                .ToArray();
            ReplaceRectangle(selected with
            {
                Start = movedPoints[0],
                End = movedPoints[^1],
                Points = movedPoints,
                Bounds = selected.Tool == AnnotationTool.Brush
                    ? GetEditableBrushBounds(movedPoints)
                    : GetBoundsForPoints(movedPoints)
            });
            RefreshRectangleAnnotationVisuals();
            return;
        }

        var left = Math.Clamp(
            _rectangleBoundsAtDragStart.Left + offset.X,
            _selectionBounds.Left,
            Math.Max(_selectionBounds.Left, _selectionBounds.Right - _rectangleBoundsAtDragStart.Width));
        var top = Math.Clamp(
            _rectangleBoundsAtDragStart.Top + offset.Y,
            _selectionBounds.Top,
            Math.Max(_selectionBounds.Top, _selectionBounds.Bottom - _rectangleBoundsAtDragStart.Height));
        ReplaceRectangle(selected with
        {
            Bounds = new Rect(left, top, _rectangleBoundsAtDragStart.Width, _rectangleBoundsAtDragStart.Height)
        });
        RefreshRectangleAnnotationVisuals();
    }

    private void ResizeRectangleAnnotation(System.Windows.Point point)
    {
        var selected = FindSelectedRectangle();
        if (selected is null)
        {
            return;
        }

        if (selected.Tool == AnnotationTool.Arrow)
        {
            var points = selected.Points.Length >= 2
                ? [.. selected.Points]
                : new[] { selected.Start, selected.End };
            var targetIndex = _rectangleInteraction == RectangleInteraction.ArrowStart
                ? 0
                : points.Length - 1;
            var neighborIndex = targetIndex == 0 ? 1 : points.Length - 2;
            if ((point - points[neighborIndex]).Length >= MinimumRectangleSize)
            {
                points[targetIndex] = point;
                ReplaceRectangle(selected with
                {
                    Start = points[0],
                    End = points[^1],
                    Points = points,
                    Bounds = GetBoundsForPoints(points)
                });
                RefreshRectangleAnnotationVisuals();
            }

            return;
        }

        var left = _rectangleBoundsAtDragStart.Left;
        var top = _rectangleBoundsAtDragStart.Top;
        var right = _rectangleBoundsAtDragStart.Right;
        var bottom = _rectangleBoundsAtDragStart.Bottom;
        var minimumWidth = selected.Tool == AnnotationTool.Text
            ? Math.Min(
                Math.Max(MinimumTextRegionWidth, GetDisplayFontSize(selected.FontSize) + TextRegionPadding),
                _selectionBounds.Width)
            : MinimumRectangleSize;
        var minimumHeight = selected.Tool == AnnotationTool.Text
            ? Math.Min(
                Math.Max(24, GetDisplayFontSize(selected.FontSize) * 1.6 + TextRegionPadding),
                _selectionBounds.Height)
            : MinimumRectangleSize;

        if (ChangesLeft(_rectangleInteraction))
        {
            left = Math.Clamp(point.X, _selectionBounds.Left, right - minimumWidth);
        }

        if (ChangesRight(_rectangleInteraction))
        {
            right = Math.Clamp(point.X, left + minimumWidth, _selectionBounds.Right);
        }

        if (ChangesTop(_rectangleInteraction))
        {
            top = Math.Clamp(point.Y, _selectionBounds.Top, bottom - minimumHeight);
        }

        if (ChangesBottom(_rectangleInteraction))
        {
            bottom = Math.Clamp(point.Y, top + minimumHeight, _selectionBounds.Bottom);
        }

        var resizedBounds = new Rect(left, top, right - left, bottom - top);
        if (selected.Tool == AnnotationTool.Brush)
        {
            var sourcePoints = _arrowPointsAtDragStart.Length >= 2
                ? _arrowPointsAtDragStart
                : selected.Points;
            var sourceBounds = _rectangleBoundsAtDragStart;
            var transformed = sourcePoints.Select(item =>
            {
                var normalizedX = sourceBounds.Width <= double.Epsilon
                    ? 0.5
                    : (item.X - sourceBounds.Left) / sourceBounds.Width;
                var normalizedY = sourceBounds.Height <= double.Epsilon
                    ? 0.5
                    : (item.Y - sourceBounds.Top) / sourceBounds.Height;
                return new System.Windows.Point(
                    resizedBounds.Left + normalizedX * resizedBounds.Width,
                    resizedBounds.Top + normalizedY * resizedBounds.Height);
            }).ToArray();
            ReplaceRectangle(selected with
            {
                Bounds = GetEditableBrushBounds(transformed),
                Start = transformed[0],
                End = transformed[^1],
                Points = transformed
            });
        }
        else
        {
            ReplaceRectangle(selected with { Bounds = resizedBounds });
        }
        RefreshRectangleAnnotationVisuals();
    }

    private void EndRectanglePointerInteraction(bool commitChanges)
    {
        if (CaptureSurface.IsMouseCaptured)
        {
            CaptureSurface.ReleaseMouseCapture();
        }

        var selected = FindSelectedRectangle();
        if (_rectangleInteraction == RectangleInteraction.Create
            && selected is not null
            && (selected.Tool is AnnotationTool.Arrow or AnnotationTool.Brush
                ? !HasValidArrowPath(selected.Points)
                : selected.Bounds.Width < MinimumRectangleSize || selected.Bounds.Height < MinimumRectangleSize))
        {
            _rectangleAnnotations.RemoveAll(item => item.Id == selected.Id);
            _selectedRectangleId = null;
            commitChanges = false;
        }

        var hasMutation = _rectangleHistoryBeforeInteraction is not null
            && !_rectangleHistoryBeforeInteraction.SequenceEqual(_rectangleAnnotations);
        if (commitChanges
            && hasMutation
            && selected is not null
            && _rectangleInteraction != RectangleInteraction.Create)
        {
            MoveRectangleToTop(selected.Id);
        }

        if (commitChanges && _rectangleHistoryBeforeInteraction is not null)
        {
            CommitRectangleHistory(_rectangleHistoryBeforeInteraction);
        }

        _rectangleInteraction = RectangleInteraction.None;
        _rectangleHistoryBeforeInteraction = null;
        _arrowCreateDragged = false;
        RefreshRectangleAnnotationVisuals();
        UpdateHistoryButtons();
        UpdatePointerCursor(_lastPointerPosition);
    }

    private void BeginTextAnnotation(System.Windows.Point point)
    {
        var maximumRegionWidth = Math.Max(1, Math.Min(320, _selectionBounds.Width));
        var minimumRegionWidth = Math.Min(MinimumTextRegionWidth, maximumRegionWidth);
        var left = Math.Clamp(
            point.X,
            _selectionBounds.Left,
            Math.Max(_selectionBounds.Left, _selectionBounds.Right - minimumRegionWidth));
        var maximumWidthFromPoint = Math.Max(1, _selectionBounds.Right - left);
        var initialWidth = Math.Min(Math.Max(minimumRegionWidth, 80), maximumWidthFromPoint);
        var displayFontSize = GetDisplayFontSize(_textFontSize);
        var initialHeight = Math.Min(
            _selectionBounds.Height,
            Math.Max(displayFontSize * 1.6 + TextRegionPadding, 24));
        var top = Math.Clamp(
            point.Y,
            _selectionBounds.Top,
            Math.Max(_selectionBounds.Top, _selectionBounds.Bottom - initialHeight));

        _textHistoryBeforeEditing = CaptureRectangleSnapshot();
        var annotation = new RectangleAnnotationState(
            Guid.NewGuid(),
            new Rect(left, top, initialWidth, initialHeight),
            0,
            _textColor,
            _textFillColor,
            _textFillTransparency,
            new System.Windows.Point(left, top),
            new System.Windows.Point(left + initialWidth, top + initialHeight),
            [],
            ArrowHeadStyle.Line,
            AnnotationTool.Text,
            string.Empty,
            _textFontSize,
            MosaicKind.Pixel,
            12);
        _rectangleAnnotations.Add(annotation);
        _selectedRectangleId = annotation.Id;
        _isTextEditing = true;
        _isUpdatingTextEditor = true;
        TextEditor.Text = string.Empty;
        _isUpdatingTextEditor = false;
        ApplyTextEditorStyle(annotation);
        PositionTextEditor(annotation.Bounds);
        TextEditor.Visibility = Visibility.Visible;
        RefreshRectangleAnnotationVisuals();
        ShowToolbars();
        TextEditor.Focus();
        Keyboard.Focus(TextEditor);
        TextEditor.CaretIndex = 0;
    }

    private void BeginExistingTextEditing(
        RectangleAnnotationState annotation,
        System.Windows.Point pointerPosition)
    {
        _activeAnnotationTool = AnnotationTool.Text;
        _selectedRectangleId = annotation.Id;
        _textHistoryBeforeEditing = CaptureRectangleSnapshot();
        _isTextEditing = true;
        _rectangleInteraction = RectangleInteraction.None;
        _rectangleHistoryBeforeInteraction = null;
        _isUpdatingTextEditor = true;
        TextEditor.Text = annotation.Text;
        _isUpdatingTextEditor = false;
        ApplyTextEditorStyle(annotation);
        PositionTextEditor(annotation.Bounds);
        TextEditor.Visibility = Visibility.Visible;
        UpdateAnnotationToolButtons();
        RefreshRectangleAnnotationVisuals();
        SyncTextStyleControlsFromCurrentTarget();
        ShowToolbars();
        TextEditor.Focus();
        Keyboard.Focus(TextEditor);
        TextEditor.UpdateLayout();
        var localPoint = new System.Windows.Point(
            Math.Clamp(pointerPosition.X - annotation.Bounds.Left, 0, annotation.Bounds.Width),
            Math.Clamp(pointerPosition.Y - annotation.Bounds.Top, 0, annotation.Bounds.Height));
        var characterIndex = TextEditor.GetCharacterIndexFromPoint(localPoint, true);
        TextEditor.CaretIndex = characterIndex >= 0
            ? characterIndex
            : TextEditor.Text.Length;
    }

    private void TextEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isTextEditing || _isUpdatingTextEditor)
        {
            return;
        }

        var selected = FindSelectedRectangle();
        if (selected is not { Tool: AnnotationTool.Text })
        {
            return;
        }

        var updated = ResizeTextAnnotationToContent(selected, TextEditor.Text);
        ReplaceRectangle(updated);
        ApplyTextEditorStyle(updated);
        PositionTextEditor(updated.Bounds);
        RefreshRectangleAnnotationVisuals();
    }

    private RectangleAnnotationState ResizeTextAnnotationToContent(
        RectangleAnnotationState annotation,
        string text)
    {
        var maximumWidth = Math.Max(1, _selectionBounds.Right - annotation.Bounds.Left);
        var displayFontSize = GetDisplayFontSize(annotation.FontSize);
        var naturalContent = new TextBlock
        {
            Text = string.IsNullOrEmpty(text) ? " " : text,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = displayFontSize,
            TextWrapping = TextWrapping.NoWrap
        };
        naturalContent.Measure(new System.Windows.Size(
            double.PositiveInfinity,
            double.PositiveInfinity));

        var width = Math.Clamp(
            Math.Max(
                annotation.Bounds.Width,
                naturalContent.DesiredSize.Width
                    + TextRegionPadding
                    + TextMeasurementSafetyPadding),
            Math.Min(MinimumTextRegionWidth, maximumWidth),
            maximumWidth);
        var content = new TextBlock
        {
            Text = string.IsNullOrEmpty(text) ? " " : text,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = displayFontSize,
            TextWrapping = TextWrapping.Wrap
        };
        content.Measure(new System.Windows.Size(
            Math.Max(1, width - TextRegionPadding),
            double.PositiveInfinity));
        var desiredHeight = Math.Max(
            displayFontSize * 1.6 + TextRegionPadding,
            content.DesiredSize.Height + TextRegionPadding);
        var height = Math.Min(desiredHeight, _selectionBounds.Height);
        var top = Math.Clamp(
            Math.Min(annotation.Bounds.Top, _selectionBounds.Bottom - height),
            _selectionBounds.Top,
            Math.Max(_selectionBounds.Top, _selectionBounds.Bottom - height));
        var bounds = new Rect(annotation.Bounds.Left, top, width, height);
        return annotation with
        {
            Bounds = bounds,
            Start = bounds.TopLeft,
            End = bounds.BottomRight,
            Text = text
        };
    }

    private void ApplyTextEditorStyle(RectangleAnnotationState annotation)
    {
        TextEditor.FontSize = GetDisplayFontSize(annotation.FontSize);
        TextEditor.Foreground = new SolidColorBrush(annotation.StrokeColor);
        TextEditor.CaretBrush = new SolidColorBrush(annotation.StrokeColor);
        TextEditor.BorderBrush = new SolidColorBrush(annotation.StrokeColor);
        TextEditor.Background = new SolidColorBrush(
            GetFillColorWithTransparency(
                annotation.FillColor,
                annotation.FillTransparency));
    }

    private void PositionTextEditor(Rect bounds)
    {
        TextEditor.Width = Math.Max(1, bounds.Width);
        TextEditor.Height = Math.Max(1, bounds.Height);
        Canvas.SetLeft(TextEditor, bounds.Left);
        Canvas.SetTop(TextEditor, bounds.Top);
    }

    private void FinishTextEditing()
    {
        if (!_isTextEditing)
        {
            return;
        }

        var selected = FindSelectedRectangle();
        var before = _textHistoryBeforeEditing;
        _isTextEditing = false;
        _textHistoryBeforeEditing = null;
        TextEditor.Visibility = Visibility.Collapsed;

        if (selected is not { Tool: AnnotationTool.Text }
            || string.IsNullOrWhiteSpace(selected.Text))
        {
            if (selected is not null)
            {
                _rectangleAnnotations.RemoveAll(item => item.Id == selected.Id);
            }
            _selectedRectangleId = null;
            RefreshRectangleAnnotationVisuals();
            UpdateHistoryButtons();
            return;
        }

        MoveRectangleToTop(selected.Id);
        if (before is not null)
        {
            CommitRectangleHistory(before);
        }
        RefreshRectangleAnnotationVisuals();
        SyncTextStyleControlsFromCurrentTarget();
        UpdateHistoryButtons();
        ShowToolbars();
        CaptureSurface.Focus();
    }

    private void CancelTextEditing()
    {
        if (!_isTextEditing)
        {
            return;
        }

        var selectedId = _selectedRectangleId;
        var before = _textHistoryBeforeEditing;
        _isTextEditing = false;
        _textHistoryBeforeEditing = null;
        TextEditor.Visibility = Visibility.Collapsed;
        if (before is not null)
        {
            _rectangleAnnotations.Clear();
            _rectangleAnnotations.AddRange(before);
        }

        _selectedRectangleId = selectedId is not null
            && _rectangleAnnotations.Any(item => item.Id == selectedId.Value)
                ? selectedId
                : null;
        RefreshRectangleAnnotationVisuals();
        SyncTextStyleControlsFromCurrentTarget();
        UpdateHistoryButtons();
        ShowToolbars();
        CaptureSurface.Focus();
    }

    private void BeginArrowPolylineCreation()
    {
        if (CaptureSurface.IsMouseCaptured)
        {
            CaptureSurface.ReleaseMouseCapture();
        }

        var selected = FindSelectedRectangle();
        if (selected is null || selected.Tool != AnnotationTool.Arrow)
        {
            EndRectanglePointerInteraction(commitChanges: false);
            return;
        }

        var start = selected.Start;
        ReplaceRectangle(selected with
        {
            Start = start,
            End = start,
            Points = [start, start],
            Bounds = new Rect(start, start)
        });
        _rectangleInteraction = RectangleInteraction.None;
        _isArrowPolylineCreating = true;
        _arrowCreateDragged = false;
        InstructionText.Text = "移动鼠标预览 · 单击添加转折 · 双击或 Enter 完成 · 右键撤销上一段并结束";
        InstructionPanel.Visibility = Visibility.Visible;
        RefreshRectangleAnnotationVisuals();
        ShowToolbars();
        UpdatePointerCursor(_lastPointerPosition);
    }

    private void UpdateArrowPolylinePreview(System.Windows.Point point)
    {
        var selected = FindSelectedRectangle();
        if (!_isArrowPolylineCreating
            || selected is null
            || selected.Tool != AnnotationTool.Arrow)
        {
            return;
        }

        var points = selected.Points.Length >= 2
            ? [.. selected.Points]
            : new[] { selected.Start, selected.End };
        points[^1] = point;
        ReplaceRectangle(selected with
        {
            End = point,
            Points = points,
            Bounds = GetBoundsForPoints(points)
        });
        RefreshRectangleAnnotationVisuals();
    }

    private void CommitArrowPolylinePoint(System.Windows.Point point, bool finish)
    {
        var selected = FindSelectedRectangle();
        if (!_isArrowPolylineCreating
            || selected is null
            || selected.Tool != AnnotationTool.Arrow)
        {
            return;
        }

        var points = selected.Points.Length >= 2
            ? [.. selected.Points]
            : new[] { selected.Start, selected.End };
        var previous = points[^2];
        if ((point - previous).Length < MinimumRectangleSize)
        {
            if (finish)
            {
                FinishArrowPolylineCreation(includePreview: false);
            }
            return;
        }

        points[^1] = point;
        if (!finish)
        {
            points = [.. points, point];
        }

        ReplaceRectangle(selected with
        {
            Start = points[0],
            End = points[^1],
            Points = points,
            Bounds = GetBoundsForPoints(points)
        });

        if (finish)
        {
            FinishArrowPolylineCreation(includePreview: true);
            return;
        }

        RefreshRectangleAnnotationVisuals();
    }

    private void CancelLastArrowPolylineSegment()
    {
        var selected = FindSelectedRectangle();
        if (!_isArrowPolylineCreating
            || selected is null
            || selected.Tool != AnnotationTool.Arrow)
        {
            return;
        }

        var points = selected.Points.Length >= 2
            ? [.. selected.Points]
            : new[] { selected.Start, selected.End };
        if (points.Length <= 2)
        {
            CancelArrowPolylineCreation();
            return;
        }

        var remaining = points
            .Where((_, index) => index != points.Length - 2)
            .ToArray();
        remaining[^1] = remaining[^2];
        ReplaceRectangle(selected with
        {
            Start = remaining[0],
            End = remaining[^1],
            Points = remaining,
            Bounds = GetBoundsForPoints(remaining)
        });
        FinishArrowPolylineCreation(includePreview: false);
    }

    private void FinishArrowPolylineCreation(bool includePreview)
    {
        var selected = FindSelectedRectangle();
        if (!_isArrowPolylineCreating
            || selected is null
            || selected.Tool != AnnotationTool.Arrow)
        {
            return;
        }

        var points = selected.Points.Length >= 2
            ? [.. selected.Points]
            : new[] { selected.Start, selected.End };
        if (!includePreview && points.Length > 2)
        {
            points = points[..^1];
        }

        points = RemoveConsecutiveDuplicatePoints(points);
        if (!HasValidArrowPath(points))
        {
            CancelArrowPolylineCreation();
            return;
        }

        ReplaceRectangle(selected with
        {
            Start = points[0],
            End = points[^1],
            Points = points,
            Bounds = GetBoundsForPoints(points)
        });
        if (_rectangleHistoryBeforeInteraction is not null)
        {
            CommitRectangleHistory(_rectangleHistoryBeforeInteraction);
        }

        _isArrowPolylineCreating = false;
        _rectangleHistoryBeforeInteraction = null;
        InstructionPanel.Visibility = Visibility.Collapsed;
        RefreshRectangleAnnotationVisuals();
        UpdateHistoryButtons();
        ShowToolbars();
    }

    private void CancelArrowPolylineCreation()
    {
        if (_selectedRectangleId is not null)
        {
            _rectangleAnnotations.RemoveAll(item => item.Id == _selectedRectangleId.Value);
        }

        _selectedRectangleId = null;
        _isArrowPolylineCreating = false;
        _rectangleInteraction = RectangleInteraction.None;
        _rectangleHistoryBeforeInteraction = null;
        InstructionPanel.Visibility = Visibility.Collapsed;
        RefreshRectangleAnnotationVisuals();
        UpdateHistoryButtons();
        ShowToolbars();
    }

    private RectangleAnnotationState? HitTestRectangleAnnotation(System.Windows.Point point)
    {
        if (_hasConfirmedSelection && !_selectionBounds.Contains(point))
        {
            return null;
        }

        for (var index = _rectangleAnnotations.Count - 1; index >= 0; index--)
        {
            var annotation = _rectangleAnnotations[index];
            var isHit = annotation.Tool switch
            {
                AnnotationTool.Arrow => IsPointNearArrowPath(point, annotation),
                AnnotationTool.Brush => IsPointNearArrowPath(point, annotation),
                AnnotationTool.Ellipse => IsPointInsideEllipse(point, annotation.Bounds),
                _ => annotation.Bounds.Contains(point)
            };
            if (isHit)
            {
                return annotation;
            }
        }

        return null;
    }

    private bool IsPointNearArrowPath(
        System.Windows.Point point,
        RectangleAnnotationState annotation)
    {
        var points = annotation.Points.Length >= 2
            ? annotation.Points
            : [annotation.Start, annotation.End];
        var tolerance = Math.Max(6, GetDisplayStrokeWidth(annotation.StrokeWidth) / 2 + 4);
        for (var index = 1; index < points.Length; index++)
        {
            if (DistanceToSegment(point, points[index - 1], points[index]) <= tolerance)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPointInsideEllipse(System.Windows.Point point, Rect bounds)
    {
        if (!bounds.Contains(point) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        var radiusX = bounds.Width / 2;
        var radiusY = bounds.Height / 2;
        var normalizedX = (point.X - (bounds.Left + radiusX)) / radiusX;
        var normalizedY = (point.Y - (bounds.Top + radiusY)) / radiusY;
        return normalizedX * normalizedX + normalizedY * normalizedY <= 1;
    }

    private RectangleInteraction HitTestRectangleHandle(System.Windows.Point point)
    {
        var selected = FindSelectedRectangle();
        if (selected is null)
        {
            return RectangleInteraction.None;
        }

        if (selected.Tool == AnnotationTool.Brush)
        {
            return RectangleInteraction.None;
        }

        if (selected.Tool == AnnotationTool.Arrow)
        {
            if ((point - selected.Start).Length <= EdgeHitTolerance)
            {
                return RectangleInteraction.ArrowStart;
            }

            return (point - selected.End).Length <= EdgeHitTolerance
                ? RectangleInteraction.ArrowEnd
                : RectangleInteraction.None;
        }

        var bounds = selected.Bounds;
        var middleX = bounds.Left + bounds.Width / 2;
        var middleY = bounds.Top + bounds.Height / 2;
        var handles = new[]
        {
            (new System.Windows.Point(bounds.Left, bounds.Top), RectangleInteraction.TopLeft),
            (new System.Windows.Point(middleX, bounds.Top), RectangleInteraction.Top),
            (new System.Windows.Point(bounds.Right, bounds.Top), RectangleInteraction.TopRight),
            (new System.Windows.Point(bounds.Right, middleY), RectangleInteraction.Right),
            (new System.Windows.Point(bounds.Right, bounds.Bottom), RectangleInteraction.BottomRight),
            (new System.Windows.Point(middleX, bounds.Bottom), RectangleInteraction.Bottom),
            (new System.Windows.Point(bounds.Left, bounds.Bottom), RectangleInteraction.BottomLeft),
            (new System.Windows.Point(bounds.Left, middleY), RectangleInteraction.Left)
        };

        foreach (var (position, interaction) in handles)
        {
            if ((point - position).Length <= EdgeHitTolerance)
            {
                return interaction;
            }
        }

        return RectangleInteraction.None;
    }

    private void InitializeRectangleAnnotationHandles()
    {
        for (var index = 0; index < 8; index++)
        {
            var handle = new Ellipse
            {
                Width = AnnotationHandleDiameter,
                Height = AnnotationHandleDiameter,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(255, 59, 48)),
                StrokeThickness = 1.5
            };
            _rectangleAnnotationHandles.Add(handle);
            RectangleAnnotationHandles.Children.Add(handle);
        }
    }

    private void RefreshRectangleAnnotationVisuals()
    {
        AnnotationCanvas.Children.Clear();
        _liveWatermarkLayer = null;
        foreach (var annotation in _rectangleAnnotations)
        {
            if (annotation.Tool == AnnotationTool.Mosaic)
            {
                var mosaic = CreateMosaicElement(
                    _capture.Image,
                    GetBitmapCrop(
                        annotation.Bounds,
                        ActualWidth,
                        ActualHeight,
                        _capture.Image.PixelWidth,
                        _capture.Image.PixelHeight),
                    annotation.Bounds.Width,
                    annotation.Bounds.Height,
                    annotation.MosaicKind,
                    annotation.MosaicSize);
                Canvas.SetLeft(mosaic, annotation.Bounds.Left);
                Canvas.SetTop(mosaic, annotation.Bounds.Top);
                AnnotationCanvas.Children.Add(mosaic);

                if (annotation.Id == _selectedRectangleId)
                {
                    var outline = new Rectangle
                    {
                        Width = annotation.Bounds.Width,
                        Height = annotation.Bounds.Height,
                        Stroke = new SolidColorBrush(Color.FromRgb(105, 167, 255)),
                        StrokeThickness = 1,
                        StrokeDashArray = [4, 3],
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(outline, annotation.Bounds.Left);
                    Canvas.SetTop(outline, annotation.Bounds.Top);
                    AnnotationCanvas.Children.Add(outline);
                }
                continue;
            }

            if (annotation.Tool == AnnotationTool.Text)
            {
                if (_isTextEditing && annotation.Id == _selectedRectangleId)
                {
                    continue;
                }

                var textElement = CreateTextAnnotationElement(
                    annotation.Text,
                    annotation.Bounds.Width,
                    annotation.Bounds.Height,
                    GetDisplayFontSize(annotation.FontSize),
                    annotation.StrokeColor,
                    annotation.FillColor,
                    annotation.FillTransparency);
                Canvas.SetLeft(textElement, annotation.Bounds.Left);
                Canvas.SetTop(textElement, annotation.Bounds.Top);
                AnnotationCanvas.Children.Add(textElement);
                continue;
            }

            if (annotation.Tool == AnnotationTool.Arrow)
            {
                var arrow = CreateArrowPath(
                    annotation.Points,
                    annotation.StrokeWidth,
                    annotation.StrokeColor,
                    annotation.ArrowHeadStyle,
                    useDisplayStrokeWidth: true);
                AnnotationCanvas.Children.Add(arrow);
                continue;
            }

            if (annotation.Tool == AnnotationTool.Brush)
            {
                AnnotationCanvas.Children.Add(CreateBrushPath(
                    annotation.Points,
                    annotation.StrokeWidth,
                    annotation.StrokeColor,
                    useDisplayStrokeWidth: true));
                continue;
            }

            var fill = annotation.FillColor;
            fill.A = (byte)Math.Clamp(
                Math.Round(255 * (100 - annotation.FillTransparency) / 100),
                0,
                255);
            Shape shape = annotation.Tool == AnnotationTool.Ellipse
                ? new Ellipse()
                : new Rectangle();
            shape.Width = annotation.Bounds.Width;
            shape.Height = annotation.Bounds.Height;
            shape.Stroke = new SolidColorBrush(annotation.StrokeColor);
            shape.StrokeThickness = GetDisplayStrokeWidth(annotation.StrokeWidth);
            shape.Fill = new SolidColorBrush(fill);
            shape.IsHitTestVisible = false;
            Canvas.SetLeft(shape, annotation.Bounds.Left);
            Canvas.SetTop(shape, annotation.Bounds.Top);
            AnnotationCanvas.Children.Add(shape);
        }

        RefreshLiveWatermarkLayer();

        PositionRectangleAnnotationHandles();
        SelectionHandles.Visibility = _hasConfirmedSelection
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static FrameworkElement CreateMosaicElement(
        BitmapSource source,
        Int32Rect crop,
        double displayWidth,
        double displayHeight,
        MosaicKind kind,
        double mosaicSize)
    {
        var cropped = new CroppedBitmap(source, crop);
        cropped.Freeze();
        BitmapSource displayedSource = kind == MosaicKind.Pixel
            ? CreatePixelatedBitmap(cropped, Math.Max(1, (int)Math.Round(mosaicSize)))
            : cropped;
        var image = new Image
        {
            Source = displayedSource,
            Width = Math.Max(1, displayWidth),
            Height = Math.Max(1, displayHeight),
            Stretch = Stretch.Fill,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(
            image,
            kind == MosaicKind.Pixel ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        if (kind == MosaicKind.Blur)
        {
            image.Effect = new BlurEffect
            {
                Radius = 14,
                KernelType = KernelType.Gaussian,
                RenderingBias = RenderingBias.Quality
            };
        }

        return new Border
        {
            Width = Math.Max(1, displayWidth),
            Height = Math.Max(1, displayHeight),
            ClipToBounds = true,
            Child = image,
            IsHitTestVisible = false
        };
    }

    private static Int32Rect GetBitmapCrop(
        Rect bounds,
        double coordinateWidth,
        double coordinateHeight,
        int bitmapWidth,
        int bitmapHeight)
    {
        var scaleX = bitmapWidth / Math.Max(1, coordinateWidth);
        var scaleY = bitmapHeight / Math.Max(1, coordinateHeight);
        var x = Math.Clamp((int)Math.Floor(bounds.Left * scaleX), 0, bitmapWidth - 1);
        var y = Math.Clamp((int)Math.Floor(bounds.Top * scaleY), 0, bitmapHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling(bounds.Right * scaleX), x + 1, bitmapWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom * scaleY), y + 1, bitmapHeight);
        return new Int32Rect(x, y, right - x, bottom - y);
    }

    private static BitmapSource CreatePixelatedBitmap(BitmapSource source, int blockSize)
    {
        BitmapSource converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        for (var top = 0; top < height; top += blockSize)
        {
            var bottom = Math.Min(height, top + blockSize);
            for (var left = 0; left < width; left += blockSize)
            {
                var right = Math.Min(width, left + blockSize);
                long blue = 0;
                long green = 0;
                long red = 0;
                long alpha = 0;
                var count = 0;
                for (var y = top; y < bottom; y++)
                {
                    for (var x = left; x < right; x++)
                    {
                        var offset = y * stride + x * 4;
                        blue += pixels[offset];
                        green += pixels[offset + 1];
                        red += pixels[offset + 2];
                        alpha += pixels[offset + 3];
                        count++;
                    }
                }

                var averageBlue = (byte)(blue / Math.Max(1, count));
                var averageGreen = (byte)(green / Math.Max(1, count));
                var averageRed = (byte)(red / Math.Max(1, count));
                var averageAlpha = (byte)(alpha / Math.Max(1, count));
                for (var y = top; y < bottom; y++)
                {
                    for (var x = left; x < right; x++)
                    {
                        var offset = y * stride + x * 4;
                        pixels[offset] = averageBlue;
                        pixels[offset + 1] = averageGreen;
                        pixels[offset + 2] = averageRed;
                        pixels[offset + 3] = averageAlpha;
                    }
                }
            }
        }

        var result = BitmapSource.Create(
            width,
            height,
            source.DpiX,
            source.DpiY,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        result.Freeze();
        return result;
    }

    private System.Windows.Shapes.Path CreateArrowPath(
        IReadOnlyList<System.Windows.Point> points,
        double strokeWidth,
        Color color,
        ArrowHeadStyle headStyle,
        bool useDisplayStrokeWidth)
    {
        var effectiveStrokeWidth = useDisplayStrokeWidth
            ? GetDisplayStrokeWidth(strokeWidth)
            : strokeWidth;
        var geometry = CreateArrowGeometry(points, effectiveStrokeWidth, headStyle);
        return new System.Windows.Shapes.Path
        {
            Data = geometry,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = effectiveStrokeWidth,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
    }

    private System.Windows.Shapes.Path CreateBrushPath(
        IReadOnlyList<System.Windows.Point> points,
        double strokeWidth,
        Color color,
        bool useDisplayStrokeWidth)
    {
        var effectiveStrokeWidth = useDisplayStrokeWidth
            ? GetDisplayStrokeWidth(strokeWidth)
            : strokeWidth;
        var geometry = new StreamGeometry();
        var smoothedPoints = SmoothBrushPoints(
            points,
            Math.Max(1.5, effectiveStrokeWidth * 0.2));
        if (smoothedPoints.Count > 0)
        {
            using var context = geometry.Open();
            context.BeginFigure(smoothedPoints[0], isFilled: false, isClosed: false);
            if (smoothedPoints.Count == 2)
            {
                context.LineTo(smoothedPoints[1], isStroked: true, isSmoothJoin: true);
            }
            else
            {
                for (var index = 0; index < smoothedPoints.Count - 1; index++)
                {
                    var previous = index == 0 ? smoothedPoints[index] : smoothedPoints[index - 1];
                    var current = smoothedPoints[index];
                    var next = smoothedPoints[index + 1];
                    var following = index + 2 < smoothedPoints.Count
                        ? smoothedPoints[index + 2]
                        : next;
                    var firstControl = current + (next - previous) / 6;
                    var secondControl = next - (following - current) / 6;
                    context.BezierTo(
                        firstControl,
                        secondControl,
                        next,
                        isStroked: true,
                        isSmoothJoin: true);
                }
            }
        }
        geometry.Freeze();
        return new System.Windows.Shapes.Path
        {
            Data = geometry,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = effectiveStrokeWidth,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
    }

    private static IReadOnlyList<System.Windows.Point> SmoothBrushPoints(
        IReadOnlyList<System.Windows.Point> points,
        double minimumDistance)
    {
        if (points.Count <= 2)
        {
            return points;
        }

        var simplified = new List<System.Windows.Point> { points[0] };
        for (var index = 1; index < points.Count - 1; index++)
        {
            if ((points[index] - simplified[^1]).Length >= minimumDistance)
            {
                simplified.Add(points[index]);
            }
        }

        if ((points[^1] - simplified[^1]).Length > double.Epsilon)
        {
            simplified.Add(points[^1]);
        }

        if (simplified.Count <= 3)
        {
            return simplified;
        }

        var averaged = new List<System.Windows.Point>(simplified.Count)
        {
            simplified[0]
        };
        for (var index = 1; index < simplified.Count - 1; index++)
        {
            var previousPrevious = simplified[Math.Max(0, index - 2)];
            var previous = simplified[index - 1];
            var current = simplified[index];
            var next = simplified[index + 1];
            var nextNext = simplified[Math.Min(simplified.Count - 1, index + 2)];
            averaged.Add(new System.Windows.Point(
                (previousPrevious.X + previous.X * 2 + current.X * 4 + next.X * 2 + nextNext.X) / 10,
                (previousPrevious.Y + previous.Y * 2 + current.Y * 4 + next.Y * 2 + nextNext.Y) / 10));
        }
        averaged.Add(simplified[^1]);

        return ApplyChaikinSmoothing(averaged, iterations: 2);
    }

    private static IReadOnlyList<System.Windows.Point> ApplyChaikinSmoothing(
        IReadOnlyList<System.Windows.Point> points,
        int iterations)
    {
        IReadOnlyList<System.Windows.Point> current = points;
        for (var iteration = 0; iteration < iterations && current.Count > 2; iteration++)
        {
            var next = new List<System.Windows.Point>(current.Count * 2)
            {
                current[0]
            };
            for (var index = 0; index < current.Count - 1; index++)
            {
                var start = current[index];
                var end = current[index + 1];
                next.Add(new System.Windows.Point(
                    start.X * 0.75 + end.X * 0.25,
                    start.Y * 0.75 + end.Y * 0.25));
                next.Add(new System.Windows.Point(
                    start.X * 0.25 + end.X * 0.75,
                    start.Y * 0.25 + end.Y * 0.75));
            }
            next.Add(current[^1]);
            current = next;
        }

        return current;
    }

    private static Border CreateTextAnnotationElement(
        string text,
        double width,
        double height,
        double fontSize,
        Color textColor,
        Color fillColor,
        double fillTransparency)
    {
        return new Border
        {
            Width = Math.Max(1, width),
            Height = Math.Max(1, height),
            Background = new SolidColorBrush(
                GetFillColorWithTransparency(fillColor, fillTransparency)),
            ClipToBounds = true,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = fontSize,
                Foreground = new SolidColorBrush(textColor),
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(5, 3, 5, 3)
            }
        };
    }

    private Canvas CreateWatermarkLayer(
        double width,
        double height,
        double fontSize,
        double horizontalSpacing,
        double verticalSpacing)
    {
        var layer = new Canvas
        {
            Width = Math.Max(1, width),
            Height = Math.Max(1, height),
            ClipToBounds = true,
            IsHitTestVisible = false
        };
        var opacity = Math.Clamp((100 - _watermarkTransparency) / 100, 0, 1);
        for (var y = -verticalSpacing; y <= height + verticalSpacing; y += verticalSpacing)
        {
            for (var x = -horizontalSpacing; x <= width + horizontalSpacing; x += horizontalSpacing)
            {
                var text = new TextBlock
                {
                    Text = _watermarkText,
                    FontFamily = new FontFamily("Microsoft YaHei UI"),
                    FontSize = fontSize,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(_watermarkColor),
                    Opacity = opacity,
                    RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(_watermarkAngle),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(text, x);
                Canvas.SetTop(text, y);
                layer.Children.Add(text);
            }
        }

        return layer;
    }

    private void RefreshLiveWatermarkLayer()
    {
        if (_liveWatermarkLayer is not null)
        {
            AnnotationCanvas.Children.Remove(_liveWatermarkLayer);
            _liveWatermarkLayer = null;
        }

        if (!_watermarkVisible
            || string.IsNullOrWhiteSpace(_watermarkText)
            || _selectionBounds.IsEmpty)
        {
            return;
        }

        _liveWatermarkLayer = CreateWatermarkLayer(
            _selectionBounds.Width,
            _selectionBounds.Height,
            GetDisplayFontSize(18),
            GetDisplayLength(170),
            GetDisplayLength(105));
        Canvas.SetLeft(_liveWatermarkLayer, _selectionBounds.Left);
        Canvas.SetTop(_liveWatermarkLayer, _selectionBounds.Top);
        AnnotationCanvas.Children.Add(_liveWatermarkLayer);
    }

    private static Color GetFillColorWithTransparency(
        Color fillColor,
        double fillTransparency)
    {
        fillColor.A = (byte)Math.Clamp(
            Math.Round(fillColor.A * (100 - fillTransparency) / 100),
            0,
            255);
        return fillColor;
    }

    private static StreamGeometry CreateArrowGeometry(
        IReadOnlyList<System.Windows.Point> points,
        double strokeWidth,
        ArrowHeadStyle headStyle)
    {
        var geometry = new StreamGeometry();
        if (points.Count < 2)
        {
            geometry.Freeze();
            return geometry;
        }

        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (var index = 1; index < points.Count; index++)
            {
                context.LineTo(points[index], isStroked: true, isSmoothJoin: false);
            }

            if (headStyle is ArrowHeadStyle.Single or ArrowHeadStyle.Double
                && TryFindDistinctNeighbor(points, fromStart: false, out var endNeighbor))
            {
                AppendArrowHead(context, points[^1], endNeighbor, strokeWidth);
            }

            if (headStyle == ArrowHeadStyle.Double
                && TryFindDistinctNeighbor(points, fromStart: true, out var startNeighbor))
            {
                AppendArrowHead(context, points[0], startNeighbor, strokeWidth);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static bool TryFindDistinctNeighbor(
        IReadOnlyList<System.Windows.Point> points,
        bool fromStart,
        out System.Windows.Point neighbor)
    {
        var tip = fromStart ? points[0] : points[^1];
        if (fromStart)
        {
            for (var index = 1; index < points.Count; index++)
            {
                if ((points[index] - tip).Length > double.Epsilon)
                {
                    neighbor = points[index];
                    return true;
                }
            }
        }
        else
        {
            for (var index = points.Count - 2; index >= 0; index--)
            {
                if ((points[index] - tip).Length > double.Epsilon)
                {
                    neighbor = points[index];
                    return true;
                }
            }
        }

        neighbor = default;
        return false;
    }

    private static void AppendArrowHead(
        StreamGeometryContext context,
        System.Windows.Point tip,
        System.Windows.Point tail,
        double strokeWidth)
    {
        var towardTail = tail - tip;
        if (towardTail.Length <= double.Epsilon)
        {
            return;
        }

        towardTail.Normalize();
        var arrowLength = Math.Max(10, strokeWidth * 4);
        var halfWidth = arrowLength * 0.48;
        var perpendicular = new Vector(-towardTail.Y, towardTail.X);
        var basePoint = tip + towardTail * arrowLength;
        var first = basePoint + perpendicular * halfWidth;
        var second = basePoint - perpendicular * halfWidth;

        context.BeginFigure(first, isFilled: false, isClosed: false);
        context.LineTo(tip, isStroked: true, isSmoothJoin: false);
        context.LineTo(second, isStroked: true, isSmoothJoin: false);
    }

    private void PositionRectangleAnnotationHandles()
    {
        var selected = FindSelectedRectangle();
        if (selected is null
            || (_isTextEditing && selected.Tool == AnnotationTool.Text)
            || _rectangleAnnotationHandles.Count != 8)
        {
            RectangleAnnotationHandles.Visibility = Visibility.Collapsed;
            return;
        }

        if (selected.Tool == AnnotationTool.Brush)
        {
            RectangleAnnotationHandles.Visibility = Visibility.Collapsed;
            return;
        }

        RectangleAnnotationHandles.Visibility = Visibility.Visible;
        if (selected.Tool == AnnotationTool.Arrow)
        {
            for (var index = 0; index < _rectangleAnnotationHandles.Count; index++)
            {
                _rectangleAnnotationHandles[index].Visibility = index < 2
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            Canvas.SetLeft(_rectangleAnnotationHandles[0], selected.Start.X - AnnotationHandleDiameter / 2);
            Canvas.SetTop(_rectangleAnnotationHandles[0], selected.Start.Y - AnnotationHandleDiameter / 2);
            Canvas.SetLeft(_rectangleAnnotationHandles[1], selected.End.X - AnnotationHandleDiameter / 2);
            Canvas.SetTop(_rectangleAnnotationHandles[1], selected.End.Y - AnnotationHandleDiameter / 2);
            return;
        }

        foreach (var handle in _rectangleAnnotationHandles)
        {
            handle.Visibility = Visibility.Visible;
        }

        var bounds = selected.Bounds;
        var middleX = bounds.Left + bounds.Width / 2;
        var middleY = bounds.Top + bounds.Height / 2;
        var positions = new[]
        {
            new System.Windows.Point(bounds.Left, bounds.Top),
            new System.Windows.Point(middleX, bounds.Top),
            new System.Windows.Point(bounds.Right, bounds.Top),
            new System.Windows.Point(bounds.Right, middleY),
            new System.Windows.Point(bounds.Right, bounds.Bottom),
            new System.Windows.Point(middleX, bounds.Bottom),
            new System.Windows.Point(bounds.Left, bounds.Bottom),
            new System.Windows.Point(bounds.Left, middleY)
        };

        for (var index = 0; index < positions.Length; index++)
        {
            Canvas.SetLeft(_rectangleAnnotationHandles[index], positions[index].X - AnnotationHandleDiameter / 2);
            Canvas.SetTop(_rectangleAnnotationHandles[index], positions[index].Y - AnnotationHandleDiameter / 2);
        }
    }

    private double GetDisplayStrokeWidth(double pixelWidth)
    {
        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        return Math.Max(0.5, pixelWidth / Math.Max(0.1, (scaleX + scaleY) / 2));
    }

    private double GetDisplayFontSize(double pixelSize)
    {
        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        return Math.Max(6, pixelSize / Math.Max(0.1, (scaleX + scaleY) / 2));
    }

    private double GetDisplayLength(double pixelLength)
    {
        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        return pixelLength / Math.Max(0.1, (scaleX + scaleY) / 2);
    }

    private RectangleAnnotationState? FindSelectedRectangle()
    {
        return _selectedRectangleId is null
            ? null
            : _rectangleAnnotations.FirstOrDefault(item => item.Id == _selectedRectangleId.Value);
    }

    private void ReplaceRectangle(RectangleAnnotationState replacement)
    {
        var index = _rectangleAnnotations.FindIndex(item => item.Id == replacement.Id);
        if (index >= 0)
        {
            _rectangleAnnotations[index] = replacement;
        }
    }

    private void MoveRectangleToTop(Guid id)
    {
        var index = _rectangleAnnotations.FindIndex(item => item.Id == id);
        if (index < 0 || index == _rectangleAnnotations.Count - 1)
        {
            return;
        }

        var annotation = _rectangleAnnotations[index];
        _rectangleAnnotations.RemoveAt(index);
        _rectangleAnnotations.Add(annotation);
    }

    private List<RectangleAnnotationState> CaptureRectangleSnapshot()
    {
        return [.. _rectangleAnnotations];
    }

    private void CommitRectangleHistory(List<RectangleAnnotationState> before)
    {
        if (before.SequenceEqual(_rectangleAnnotations))
        {
            return;
        }

        _undoRectangleHistory.Push([.. before]);
        _redoRectangleHistory.Clear();
    }

    private void RestoreRectangleSnapshot(List<RectangleAnnotationState> snapshot)
    {
        _rectangleAnnotations.Clear();
        _rectangleAnnotations.AddRange(snapshot);
        if (_selectedRectangleId is not null
            && _rectangleAnnotations.All(item => item.Id != _selectedRectangleId.Value))
        {
            _selectedRectangleId = null;
        }
        else if (FindSelectedRectangle() is { } selected)
        {
            ApplyRectangleStyleToSessionDefaults(selected);
        }

        RefreshRectangleAnnotationVisuals();
        if (FindSelectedRectangle()?.Tool == AnnotationTool.Arrow)
        {
            UpdateArrowStyleFeedback();
        }
        else if (FindSelectedRectangle()?.Tool == AnnotationTool.Text)
        {
            SyncTextStyleControlsFromCurrentTarget();
        }
        else if (FindSelectedRectangle()?.Tool == AnnotationTool.Mosaic)
        {
            SyncMosaicStyleControlsFromCurrentTarget();
        }
        else if (FindSelectedRectangle()?.Tool == AnnotationTool.Brush)
        {
            SyncBrushStyleControlsFromCurrentTarget();
        }
        else
        {
            SyncRectangleStyleControlsFromCurrentTarget();
        }
        UpdateHistoryButtons();
    }

    private void DeleteSelectedRectangle()
    {
        if (_isTextEditing)
        {
            CancelTextEditing();
            return;
        }

        if (_isArrowPolylineCreating)
        {
            CancelArrowPolylineCreation();
            return;
        }

        if (_selectedRectangleId is null)
        {
            return;
        }

        var before = CaptureRectangleSnapshot();
        var removed = _rectangleAnnotations.RemoveAll(item => item.Id == _selectedRectangleId.Value) > 0;
        if (!removed)
        {
            return;
        }

        _selectedRectangleId = null;
        CommitRectangleHistory(before);
        RefreshRectangleAnnotationVisuals();
        SyncCurrentAnnotationStyleControls();
        UpdateHistoryButtons();
    }

    private void UndoRectangleAction()
    {
        if (_undoRectangleHistory.Count == 0)
        {
            return;
        }

        _redoRectangleHistory.Push(CaptureRectangleSnapshot());
        RestoreRectangleSnapshot(_undoRectangleHistory.Pop());
    }

    private void RedoRectangleAction()
    {
        if (_redoRectangleHistory.Count == 0)
        {
            return;
        }

        _undoRectangleHistory.Push(CaptureRectangleSnapshot());
        RestoreRectangleSnapshot(_redoRectangleHistory.Pop());
    }

    private void UpdateHistoryButtons()
    {
        if (UndoButton is null || RedoButton is null)
        {
            return;
        }

        UndoButton.IsEnabled = !_isProcessing && _undoRectangleHistory.Count > 0;
        RedoButton.IsEnabled = !_isProcessing && _redoRectangleHistory.Count > 0;
        UndoButton.ToolTip = UndoButton.IsEnabled ? "撤销最近一次标注操作" : "暂无可撤销操作";
        RedoButton.ToolTip = RedoButton.IsEnabled ? "重做最近一次已撤销操作" : "暂无可重做操作";
    }

    private System.Windows.Point ClampPointToSelection(System.Windows.Point point)
    {
        return new System.Windows.Point(
            Math.Clamp(point.X, _selectionBounds.Left, _selectionBounds.Right),
            Math.Clamp(point.Y, _selectionBounds.Top, _selectionBounds.Bottom));
    }

    private static Rect NormalizeRect(System.Windows.Point start, System.Windows.Point end)
    {
        return new Rect(
            Math.Min(start.X, end.X),
            Math.Min(start.Y, end.Y),
            Math.Abs(end.X - start.X),
            Math.Abs(end.Y - start.Y));
    }

    private static Rect GetBoundsForPoints(IReadOnlyList<System.Windows.Point> points)
    {
        if (points.Count == 0)
        {
            return Rect.Empty;
        }

        var minimumX = points.Min(item => item.X);
        var maximumX = points.Max(item => item.X);
        var minimumY = points.Min(item => item.Y);
        var maximumY = points.Max(item => item.Y);
        return new Rect(minimumX, minimumY, maximumX - minimumX, maximumY - minimumY);
    }

    private static Rect GetEditableBrushBounds(IReadOnlyList<System.Windows.Point> points)
    {
        var bounds = GetBoundsForPoints(points);
        if (bounds.IsEmpty)
        {
            return bounds;
        }

        var width = Math.Max(MinimumRectangleSize, bounds.Width);
        var height = Math.Max(MinimumRectangleSize, bounds.Height);
        return new Rect(
            bounds.Left - (width - bounds.Width) / 2,
            bounds.Top - (height - bounds.Height) / 2,
            width,
            height);
    }

    private static bool HasValidArrowPath(IReadOnlyList<System.Windows.Point> points)
    {
        for (var index = 1; index < points.Count; index++)
        {
            if ((points[index] - points[index - 1]).Length >= MinimumRectangleSize)
            {
                return true;
            }
        }

        return false;
    }

    private static System.Windows.Point[] RemoveConsecutiveDuplicatePoints(
        IReadOnlyList<System.Windows.Point> points)
    {
        var result = new List<System.Windows.Point>();
        foreach (var point in points)
        {
            if (result.Count == 0 || (point - result[^1]).Length >= MinimumRectangleSize)
            {
                result.Add(point);
            }
        }

        return [.. result];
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
        var translatedX = left - _selectionBounds.Left;
        var translatedY = top - _selectionBounds.Top;
        TranslateAnnotations(translatedX, translatedY);
        SetSelectionBounds(new Rect(left, top, _boundsAtDragStart.Width, _boundsAtDragStart.Height));
        RefreshRectangleAnnotationVisuals();
    }

    private void TranslateAnnotations(double offsetX, double offsetY)
    {
        if ((Math.Abs(offsetX) < double.Epsilon && Math.Abs(offsetY) < double.Epsilon)
            || _rectangleAnnotations.Count == 0)
        {
            return;
        }

        for (var index = 0; index < _rectangleAnnotations.Count; index++)
        {
            var annotation = _rectangleAnnotations[index];
            _rectangleAnnotations[index] = annotation with
            {
                Bounds = new Rect(
                    annotation.Bounds.Left + offsetX,
                    annotation.Bounds.Top + offsetY,
                    annotation.Bounds.Width,
                    annotation.Bounds.Height),
                Start = new System.Windows.Point(
                    annotation.Start.X + offsetX,
                    annotation.Start.Y + offsetY),
                End = new System.Windows.Point(
                    annotation.End.X + offsetX,
                    annotation.End.Y + offsetY),
                Points = annotation.Points
                    .Select(item => new System.Windows.Point(item.X + offsetX, item.Y + offsetY))
                    .ToArray()
            };
        }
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
        if (_hasConfirmedSelection)
        {
            var selectionResizeInteraction = HitTestSelection(point);
            if (selectionResizeInteraction is not (SelectionInteraction.None or SelectionInteraction.Move))
            {
                Cursor = selectionResizeInteraction switch
                {
                    SelectionInteraction.Left or SelectionInteraction.Right => Cursors.SizeWE,
                    SelectionInteraction.Top or SelectionInteraction.Bottom => Cursors.SizeNS,
                    SelectionInteraction.TopLeft or SelectionInteraction.BottomRight => Cursors.SizeNWSE,
                    SelectionInteraction.TopRight or SelectionInteraction.BottomLeft => Cursors.SizeNESW,
                    _ => Cursors.Cross
                };
                return;
            }

            if (_activeAnnotationTool == AnnotationTool.Move)
            {
                Cursor = _selectionBounds.Contains(point) ? Cursors.SizeAll : Cursors.Arrow;
                return;
            }

            var rectangleInteraction = HitTestRectangleHandle(point);
            if (rectangleInteraction != RectangleInteraction.None)
            {
                Cursor = rectangleInteraction switch
                {
                    RectangleInteraction.Left or RectangleInteraction.Right => Cursors.SizeWE,
                    RectangleInteraction.Top or RectangleInteraction.Bottom => Cursors.SizeNS,
                    RectangleInteraction.TopLeft or RectangleInteraction.BottomRight => Cursors.SizeNWSE,
                    RectangleInteraction.TopRight or RectangleInteraction.BottomLeft => Cursors.SizeNESW,
                    _ => Cursors.Cross
                };
                return;
            }

            if (HitTestRectangleAnnotation(point) is not null)
            {
                Cursor = Cursors.SizeAll;
                return;
            }

            if (_activeAnnotationTool is AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Arrow or AnnotationTool.Text or AnnotationTool.Mosaic or AnnotationTool.Brush)
            {
                Cursor = _activeAnnotationTool == AnnotationTool.Text && _selectionBounds.Contains(point)
                    ? Cursors.IBeam
                    : _selectionBounds.Contains(point) ? Cursors.Cross : Cursors.Arrow;
                return;
            }
        }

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

    private void UpdateAutomaticSelection(System.Windows.Point point, bool forceRefresh = false)
    {
        if (!_enableAutoElementDetection
            || _hasConfirmedSelection
            || _fixedPixelSize is not null
            || _isProcessing
            || ActualWidth <= 0
            || ActualHeight <= 0
            || _overlayHandle == IntPtr.Zero)
        {
            return;
        }

        var screenPoint = OverlayPointToScreenPixel(point);
        var candidates = AutoSelectionService.GetCandidates(
            screenPoint,
            _overlayHandle,
            _capture.PixelBounds);
        var candidatesChanged = forceRefresh || !HaveSameCandidates(_autoSelectionCandidates, candidates);
        _autoSelectionCandidates = candidates;
        if (candidatesChanged)
        {
            _autoSelectionIndex = 0;
        }
        else if (_autoSelectionCandidates.Count > 0)
        {
            _autoSelectionIndex = Math.Clamp(_autoSelectionIndex, 0, _autoSelectionCandidates.Count - 1);
        }

        ApplyAutomaticSelectionPreview();
    }

    private void BeginManualSelectionFromAutomaticPreview(System.Windows.Point point)
    {
        _isAutoSelectionPressPending = false;
        _isAutoSelectionPreview = false;
        _isAutoSelectionFullscreen = false;
        _qrDetectionCancellation?.Cancel();
        _selectedImage = null;
        _hasConfirmedSelection = false;
        _interaction = SelectionInteraction.Create;
        _boundsAtDragStart = new Rect(_pointerAnchor, _pointerAnchor);
        HideToolbars();
        SelectionHandles.Visibility = Visibility.Collapsed;
        InstructionPanel.Visibility = Visibility.Collapsed;
        SetSelectionFromPoints(_pointerAnchor, point);
        UpdateMagnifier(point);
        DiagnosticLog.Write("自动预选按住拖动，已切换为自由框选。");
    }

    private void EndAutomaticSelectionPress()
    {
        _isAutoSelectionPressPending = false;
        if (CaptureSurface.IsMouseCaptured)
        {
            CaptureSurface.ReleaseMouseCapture();
        }
    }

    private void CycleAutomaticSelection(int direction)
    {
        if (!_enableAutoElementDetection)
        {
            return;
        }

        if (_autoSelectionCandidates.Count == 0)
        {
            UpdateAutomaticSelection(_lastPointerPosition, forceRefresh: true);
        }

        if (_autoSelectionCandidates.Count == 0)
        {
            return;
        }

        _isAutoSelectionFullscreen = false;
        _autoSelectionIndex = Math.Clamp(
            _autoSelectionIndex + Math.Sign(direction),
            0,
            _autoSelectionCandidates.Count - 1);
        ApplyAutomaticSelectionPreview();
        DiagnosticLog.Write(
            $"自动选区层级切换：{_autoSelectionIndex + 1}/{_autoSelectionCandidates.Count}，尺寸 {GetCurrentPixelSizeText()}。");
    }

    private void ApplyAutomaticSelectionPreview()
    {
        if (!_enableAutoElementDetection
            || _hasConfirmedSelection
            || _fixedPixelSize is not null
            || ActualWidth <= 0
            || ActualHeight <= 0)
        {
            return;
        }

        System.Drawing.Rectangle pixelBounds;
        if (_isAutoSelectionFullscreen)
        {
            pixelBounds = AutoSelectionService.GetCurrentScreenBounds(
                OverlayPointToScreenPixel(_lastPointerPosition),
                _capture.PixelBounds);
        }
        else if (_autoSelectionCandidates.Count > 0)
        {
            _autoSelectionIndex = Math.Clamp(_autoSelectionIndex, 0, _autoSelectionCandidates.Count - 1);
            pixelBounds = _autoSelectionCandidates[_autoSelectionIndex].PixelBounds;
        }
        else
        {
            _isAutoSelectionPreview = false;
            _selectionBounds = Rect.Empty;
            SelectionFrame.Visibility = Visibility.Collapsed;
            SelectionSizeText.Text = "等待自动选区";
            UpdateDimmer();
            return;
        }

        var bounds = PixelRectToOverlayBounds(pixelBounds);
        if (bounds.Width < MinimumSelectionSize || bounds.Height < MinimumSelectionSize)
        {
            return;
        }

        _isAutoSelectionPreview = true;
        SetSelectionBounds(bounds);
        UpdateDimmer();
        SelectionHandles.Visibility = Visibility.Collapsed;
        SelectionSizeText.Text = $"{pixelBounds.Width} × {pixelBounds.Height}";
    }

    private System.Drawing.Point OverlayPointToScreenPixel(System.Windows.Point point)
    {
        var scaleX = _capture.Image.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _capture.Image.PixelHeight / Math.Max(1, ActualHeight);
        var x = _capture.PixelBounds.Left + (int)Math.Floor(point.X * scaleX);
        var y = _capture.PixelBounds.Top + (int)Math.Floor(point.Y * scaleY);
        return new System.Drawing.Point(
            Math.Clamp(x, _capture.PixelBounds.Left, _capture.PixelBounds.Right - 1),
            Math.Clamp(y, _capture.PixelBounds.Top, _capture.PixelBounds.Bottom - 1));
    }

    private Rect PixelRectToOverlayBounds(System.Drawing.Rectangle rectangle)
    {
        var scaleX = ActualWidth / Math.Max(1, _capture.Image.PixelWidth);
        var scaleY = ActualHeight / Math.Max(1, _capture.Image.PixelHeight);
        return new Rect(
            (rectangle.Left - _capture.PixelBounds.Left) * scaleX,
            (rectangle.Top - _capture.PixelBounds.Top) * scaleY,
            rectangle.Width * scaleX,
            rectangle.Height * scaleY);
    }

    private static bool HaveSameCandidates(
        IReadOnlyList<AutoSelectionCandidate> left,
        IReadOnlyList<AutoSelectionCandidate> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (left[index].PixelBounds != right[index].PixelBounds)
            {
                return false;
            }
        }

        return true;
    }

    private void SetSelectionBounds(Rect bounds)
    {
        var left = Math.Clamp(bounds.Left, 0, ActualWidth);
        var top = Math.Clamp(bounds.Top, 0, ActualHeight);
        var right = Math.Clamp(bounds.Right, left, ActualWidth);
        var bottom = Math.Clamp(bounds.Bottom, top, ActualHeight);
        var nextBounds = new Rect(left, top, right - left, bottom - top);
        if (_hasConfirmedSelection && nextBounds != _selectionBounds)
        {
            ClearTranslationPreview(cancelPendingRequest: true);
        }

        _selectionBounds = nextBounds;

        Canvas.SetLeft(SelectionFrame, _selectionBounds.Left);
        Canvas.SetTop(SelectionFrame, _selectionBounds.Top);
        SelectionFrame.Width = _selectionBounds.Width;
        SelectionFrame.Height = _selectionBounds.Height;
        SelectionFrame.Visibility = Visibility.Visible;
        AnnotationCanvas.Clip = new RectangleGeometry(_selectionBounds);
        UpdateDimmer();
        PositionSelectionHandles();
        RefreshLiveWatermarkLayer();
    }

    private void UpdateDimmer()
    {
        FullDimmer.Visibility = Visibility.Collapsed;
        if (!_hasConfirmedSelection
            && _interaction != SelectionInteraction.Create
            && !_isAutoSelectionPreview)
        {
            DimTop.Visibility = Visibility.Collapsed;
            DimBottom.Visibility = Visibility.Collapsed;
            DimLeft.Visibility = Visibility.Collapsed;
            DimRight.Visibility = Visibility.Collapsed;
            return;
        }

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

        var isFirstConfirmation = !_hasConfirmedSelection;
        _selectedImage = CreateSelectedImage();
        _hasConfirmedSelection = true;
        TranslateButton.IsEnabled = _imageTranslationService.HasCredentials;
        MagnifierPanel.Visibility = Visibility.Collapsed;
        UpdateDimmer();
        SelectionSizeText.Text = $"{_selectedImage.PixelWidth} × {_selectedImage.PixelHeight}";
        if (_enableQrDetection)
        {
            StartQrCodeDetection(_selectedImage);
        }
        else
        {
            _qrDetectionCancellation?.Cancel();
            _qrCodeContent = null;
            QrResultPanel.Visibility = Visibility.Collapsed;
            QrResultText.Text = string.Empty;
        }
        InstructionPanel.Visibility = Visibility.Collapsed;
        SelectionHandles.Visibility = Visibility.Visible;
        PositionSelectionHandles();
        if (isFirstConfirmation)
        {
            _activeAnnotationTool = AnnotationTool.Move;
            _selectedRectangleId = null;
            UpdateAnnotationToolButtons();
        }
        ShowToolbars();
        UpdatePointerCursor(_lastPointerPosition);
        DiagnosticLog.Write($"截图选区已确认，尺寸：{_selectedImage.PixelWidth}×{_selectedImage.PixelHeight}，等待用户操作。");
    }

    private async void StartQrCodeDetection(BitmapSource image)
    {
        _qrDetectionCancellation?.Cancel();
        _qrDetectionCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _qrDetectionCancellation = cancellation;
        _qrCodeContent = null;
        QrResultPanel.Visibility = Visibility.Collapsed;
        QrResultText.Text = string.Empty;

        try
        {
            var result = await Task.Run(
                () => DecodeQrCode(image, cancellation.Token),
                cancellation.Token);
            if (cancellation.IsCancellationRequested || _qrDetectionCancellation != cancellation)
            {
                return;
            }

            _qrCodeContent = string.IsNullOrWhiteSpace(result) ? null : result;
            if (_qrCodeContent is null)
            {
                QrResultPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                QrResultText.Text = _qrCodeContent;
                QrResultText.ToolTip = _qrCodeContent;
                QrResultPanel.Visibility = Visibility.Visible;
                DiagnosticLog.Write($"截图选区识别到二维码，内容长度：{_qrCodeContent.Length}。");
            }

            if (_hasConfirmedSelection)
            {
                ShowToolbars();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            QrResultPanel.Visibility = Visibility.Collapsed;
            DiagnosticLog.Write($"二维码识别失败：{error}");
        }
    }

    private static string? DecodeQrCode(BitmapSource image, CancellationToken cancellationToken)
    {
        BitmapSource converted = image.Format == PixelFormats.Bgra32
            ? image
            : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);

        var cppResult = DecodeQrCodeWithCpp(
            pixels,
            converted.PixelWidth,
            converted.PixelHeight);
        if (!string.IsNullOrWhiteSpace(cppResult))
        {
            return cppResult;
        }

        var variants = CreateQrImageVariants(
            pixels,
            converted.PixelWidth,
            converted.PixelHeight);
        foreach (var variant in variants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var luminance = new RGBLuminanceSource(
                variant.Pixels,
                variant.Width,
                variant.Height,
                RGBLuminanceSource.BitmapFormat.BGRA32);
            var result = CreateQrReader(pureBarcode: false).Decode(luminance);
            if (!string.IsNullOrWhiteSpace(result?.Text))
            {
                return result.Text;
            }

            if (variant.TryPureBarcode)
            {
                result = CreateQrReader(pureBarcode: true).Decode(luminance);
                if (!string.IsNullOrWhiteSpace(result?.Text))
                {
                    return result.Text;
                }
            }
        }

        return null;
    }

    private static string? DecodeQrCodeWithCpp(byte[] pixels, int width, int height)
    {
        var luminance = ConvertBgraToLuminance(pixels, width, height);
        var image = new ZXingCpp.ImageView(
            luminance,
            width,
            height,
            ZXingCpp.ImageFormat.Lum);
        foreach (var binarizer in new[]
                 {
                     ZXingCpp.Binarizer.GlobalHistogram,
                     ZXingCpp.Binarizer.LocalAverage
                 })
        {
            var reader = new ZXingCpp.BarcodeReader
            {
                Formats = ZXingCpp.BarcodeFormats.Parse("QRCode"),
                TryHarder = true,
                TryRotate = true,
                TryInvert = true,
                TryDownscale = true,
                IsPure = false,
                Binarizer = binarizer,
                MaxNumberOfSymbols = 1
            };
            foreach (var barcode in reader.From(image))
            {
                if (barcode.IsValid && !string.IsNullOrWhiteSpace(barcode.Text))
                {
                    return barcode.Text;
                }
            }
        }

        return null;
    }

    private static byte[] ConvertBgraToLuminance(byte[] pixels, int width, int height)
    {
        var luminance = new byte[width * height];
        for (var sourceOffset = 0; sourceOffset < pixels.Length; sourceOffset += 4)
        {
            var blue = pixels[sourceOffset];
            var green = pixels[sourceOffset + 1];
            var red = pixels[sourceOffset + 2];
            luminance[sourceOffset / 4] = (byte)((red * 77 + green * 150 + blue * 29 + 128) >> 8);
        }

        return luminance;
    }

    private static BarcodeReaderGeneric CreateQrReader(bool pureBarcode)
    {
        return new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PureBarcode = pureBarcode,
                CharacterSet = "UTF-8",
                PossibleFormats = [BarcodeFormat.QR_CODE]
            }
        };
    }

    private static IReadOnlyList<QrImageVariant> CreateQrImageVariants(
        byte[] source,
        int width,
        int height)
    {
        var variants = new List<QrImageVariant>
        {
            new(source, width, height, false)
        };
        var padding = Math.Clamp(Math.Min(width, height) / 12, 8, 32);
        var padded = AddWhiteBorder(source, width, height, padding);
        var paddedWidth = width + padding * 2;
        var paddedHeight = height + padding * 2;
        variants.Add(new QrImageVariant(padded, paddedWidth, paddedHeight, true));

        var minimumDimension = Math.Min(width, height);
        var scale = minimumDimension < 220
            ? 4
            : minimumDimension < 420
                ? 3
                : minimumDimension < 800
                    ? 2
                    : 1;
        while (scale > 1
            && ((long)paddedWidth * scale > 4096
                || (long)paddedHeight * scale > 4096
                || (long)paddedWidth * paddedHeight * scale * scale > 16_000_000))
        {
            scale--;
        }

        if (scale > 1)
        {
            var enlarged = ResizeBgraNearestNeighbor(
                padded,
                paddedWidth,
                paddedHeight,
                scale);
            var enlargedWidth = paddedWidth * scale;
            var enlargedHeight = paddedHeight * scale;
            variants.Add(new QrImageVariant(
                enlarged,
                enlargedWidth,
                enlargedHeight,
                true));
            variants.Add(new QrImageVariant(
                CreateHighContrastBgra(enlarged, enlargedWidth, enlargedHeight),
                enlargedWidth,
                enlargedHeight,
                true));
        }

        variants.Add(new QrImageVariant(
            CreateHighContrastBgra(padded, paddedWidth, paddedHeight),
            paddedWidth,
            paddedHeight,
            true));
        return variants;
    }

    private static byte[] AddWhiteBorder(
        byte[] source,
        int width,
        int height,
        int padding)
    {
        var targetWidth = width + padding * 2;
        var targetHeight = height + padding * 2;
        var result = new byte[targetWidth * targetHeight * 4];
        for (var offset = 0; offset < result.Length; offset += 4)
        {
            result[offset] = 255;
            result[offset + 1] = 255;
            result[offset + 2] = 255;
            result[offset + 3] = 255;
        }

        var sourceStride = width * 4;
        var targetStride = targetWidth * 4;
        for (var y = 0; y < height; y++)
        {
            Buffer.BlockCopy(
                source,
                y * sourceStride,
                result,
                (y + padding) * targetStride + padding * 4,
                sourceStride);
        }

        return result;
    }

    private static byte[] ResizeBgraNearestNeighbor(
        byte[] source,
        int width,
        int height,
        int scale)
    {
        var targetWidth = width * scale;
        var targetHeight = height * scale;
        var result = new byte[targetWidth * targetHeight * 4];
        for (var y = 0; y < targetHeight; y++)
        {
            var sourceY = y / scale;
            for (var x = 0; x < targetWidth; x++)
            {
                var sourceX = x / scale;
                var sourceOffset = (sourceY * width + sourceX) * 4;
                var targetOffset = (y * targetWidth + x) * 4;
                result[targetOffset] = source[sourceOffset];
                result[targetOffset + 1] = source[sourceOffset + 1];
                result[targetOffset + 2] = source[sourceOffset + 2];
                result[targetOffset + 3] = source[sourceOffset + 3];
            }
        }

        return result;
    }

    private static byte[] CreateHighContrastBgra(byte[] source, int width, int height)
    {
        var histogram = new int[256];
        for (var offset = 0; offset < source.Length; offset += 4)
        {
            var gray = (source[offset] * 29 + source[offset + 1] * 150 + source[offset + 2] * 77) >> 8;
            histogram[gray]++;
        }

        var total = width * height;
        long weightedTotal = 0;
        for (var value = 0; value < histogram.Length; value++)
        {
            weightedTotal += (long)value * histogram[value];
        }

        long backgroundWeight = 0;
        var backgroundCount = 0;
        var maximumVariance = double.MinValue;
        var threshold = 128;
        for (var value = 0; value < histogram.Length; value++)
        {
            backgroundCount += histogram[value];
            if (backgroundCount == 0)
            {
                continue;
            }

            var foregroundCount = total - backgroundCount;
            if (foregroundCount == 0)
            {
                break;
            }

            backgroundWeight += (long)value * histogram[value];
            var backgroundMean = (double)backgroundWeight / backgroundCount;
            var foregroundMean = (double)(weightedTotal - backgroundWeight) / foregroundCount;
            var difference = backgroundMean - foregroundMean;
            var variance = (double)backgroundCount * foregroundCount * difference * difference;
            if (variance > maximumVariance)
            {
                maximumVariance = variance;
                threshold = value;
            }
        }

        var result = new byte[source.Length];
        for (var offset = 0; offset < source.Length; offset += 4)
        {
            var gray = (source[offset] * 29 + source[offset + 1] * 150 + source[offset + 2] * 77) >> 8;
            var value = gray <= threshold ? (byte)0 : (byte)255;
            result[offset] = value;
            result[offset + 1] = value;
            result[offset + 2] = value;
            result[offset + 3] = 255;
        }

        return result;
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
        var selectedImage = GetCurrentBaseImage();
        var applyShadow = includeConfiguredShadow && _hasShadow;
        if (!_isRounded && !applyShadow && _rectangleAnnotations.Count == 0)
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
            Background = new ImageBrush(selectedImage),
            ClipToBounds = true,
            Child = CreateOutputAnnotationCanvas(selectedImage)
        };
        ((ImageBrush)imageBorder.Background).Stretch = Stretch.Fill;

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

    private BitmapSource GetCurrentBaseImage()
    {
        if (_translatedImage is not null && _translatedSelectionBounds == _selectionBounds)
        {
            return _translatedImage;
        }

        return CreateSelectedImage();
    }

    private Canvas CreateOutputAnnotationCanvas(BitmapSource selectedImage)
    {
        var outputWidth = selectedImage.PixelWidth;
        var outputHeight = selectedImage.PixelHeight;
        var canvas = new Canvas
        {
            Width = outputWidth,
            Height = outputHeight,
            ClipToBounds = true,
            IsHitTestVisible = false
        };

        if (_rectangleAnnotations.Count == 0 || _selectionBounds.Width <= 0 || _selectionBounds.Height <= 0)
        {
            return canvas;
        }

        var scaleX = outputWidth / _selectionBounds.Width;
        var scaleY = outputHeight / _selectionBounds.Height;
        foreach (var annotation in _rectangleAnnotations)
        {
            if (annotation.Tool == AnnotationTool.Mosaic)
            {
                var relativeBounds = new Rect(
                    annotation.Bounds.Left - _selectionBounds.Left,
                    annotation.Bounds.Top - _selectionBounds.Top,
                    annotation.Bounds.Width,
                    annotation.Bounds.Height);
                var mosaic = CreateMosaicElement(
                    selectedImage,
                    GetBitmapCrop(
                        relativeBounds,
                        _selectionBounds.Width,
                        _selectionBounds.Height,
                        outputWidth,
                        outputHeight),
                    annotation.Bounds.Width * scaleX,
                    annotation.Bounds.Height * scaleY,
                    annotation.MosaicKind,
                    annotation.MosaicSize);
                Canvas.SetLeft(mosaic, relativeBounds.Left * scaleX);
                Canvas.SetTop(mosaic, relativeBounds.Top * scaleY);
                canvas.Children.Add(mosaic);
                continue;
            }

            if (annotation.Tool == AnnotationTool.Text)
            {
                var textElement = CreateTextAnnotationElement(
                    annotation.Text,
                    annotation.Bounds.Width * scaleX,
                    annotation.Bounds.Height * scaleY,
                    annotation.FontSize,
                    annotation.StrokeColor,
                    annotation.FillColor,
                    annotation.FillTransparency);
                Canvas.SetLeft(
                    textElement,
                    (annotation.Bounds.Left - _selectionBounds.Left) * scaleX);
                Canvas.SetTop(
                    textElement,
                    (annotation.Bounds.Top - _selectionBounds.Top) * scaleY);
                canvas.Children.Add(textElement);
                continue;
            }

            if (annotation.Tool == AnnotationTool.Arrow)
            {
                var points = annotation.Points
                    .Select(item => new System.Windows.Point(
                        (item.X - _selectionBounds.Left) * scaleX,
                        (item.Y - _selectionBounds.Top) * scaleY))
                    .ToArray();
                canvas.Children.Add(CreateArrowPath(
                    points,
                    annotation.StrokeWidth,
                    annotation.StrokeColor,
                    annotation.ArrowHeadStyle,
                    useDisplayStrokeWidth: false));
                continue;
            }

            if (annotation.Tool == AnnotationTool.Brush)
            {
                var points = annotation.Points
                    .Select(item => new System.Windows.Point(
                        (item.X - _selectionBounds.Left) * scaleX,
                        (item.Y - _selectionBounds.Top) * scaleY))
                    .ToArray();
                canvas.Children.Add(CreateBrushPath(
                    points,
                    annotation.StrokeWidth,
                    annotation.StrokeColor,
                    useDisplayStrokeWidth: false));
                continue;
            }

            var fill = annotation.FillColor;
            fill.A = (byte)Math.Clamp(
                Math.Round(255 * (100 - annotation.FillTransparency) / 100),
                0,
                255);
            Shape shape = annotation.Tool == AnnotationTool.Ellipse
                ? new Ellipse()
                : new Rectangle();
            shape.Width = annotation.Bounds.Width * scaleX;
            shape.Height = annotation.Bounds.Height * scaleY;
            shape.Stroke = new SolidColorBrush(annotation.StrokeColor);
            shape.StrokeThickness = annotation.StrokeWidth;
            shape.Fill = new SolidColorBrush(fill);
            shape.IsHitTestVisible = false;
            Canvas.SetLeft(shape, (annotation.Bounds.Left - _selectionBounds.Left) * scaleX);
            Canvas.SetTop(shape, (annotation.Bounds.Top - _selectionBounds.Top) * scaleY);
            canvas.Children.Add(shape);
        }

        if (_watermarkVisible && !string.IsNullOrWhiteSpace(_watermarkText))
        {
            canvas.Children.Add(CreateWatermarkLayer(
                outputWidth,
                outputHeight,
                18,
                170,
                105));
        }

        return canvas;
    }

    private void ShowToolbars()
    {
        TopToolbar.Visibility = Visibility.Visible;
        BottomToolbar.Visibility = Visibility.Visible;
        RectangleStylePanel.Visibility = _activeAnnotationTool is AnnotationTool.Rectangle or AnnotationTool.Ellipse
            ? Visibility.Visible
            : Visibility.Collapsed;
        ArrowStylePanel.Visibility = _activeAnnotationTool == AnnotationTool.Arrow
            ? Visibility.Visible
            : Visibility.Collapsed;
        TextStylePanel.Visibility = _activeAnnotationTool == AnnotationTool.Text
            ? Visibility.Visible
            : Visibility.Collapsed;
        MosaicStylePanel.Visibility = _activeAnnotationTool == AnnotationTool.Mosaic
            ? Visibility.Visible
            : Visibility.Collapsed;
        BrushStylePanel.Visibility = _activeAnnotationTool == AnnotationTool.Brush
            ? Visibility.Visible
            : Visibility.Collapsed;
        WatermarkStylePanel.Visibility = _isWatermarkPanelOpen
            ? Visibility.Visible
            : Visibility.Collapsed;
        AnnotationStyleTitle.Text = _activeAnnotationTool == AnnotationTool.Ellipse ? "圆形" : "矩形";
        RectangleStylePanel.MaxWidth = Math.Max(280, ActualWidth - 24);
        ArrowStylePanel.MaxWidth = Math.Max(280, ActualWidth - 24);
        TextStylePanel.MaxWidth = Math.Max(280, ActualWidth - 24);
        MosaicStylePanel.MaxWidth = Math.Max(280, ActualWidth - 24);
        BrushStylePanel.MaxWidth = Math.Max(280, ActualWidth - 24);
        WatermarkStylePanel.MaxWidth = Math.Max(280, ActualWidth - 24);
        const double gap = 10;
        const double screenPadding = 12;
        var bottomToolbarChromeWidth = BottomToolbar.Padding.Left
            + BottomToolbar.Padding.Right
            + BottomToolbar.BorderThickness.Left
            + BottomToolbar.BorderThickness.Right;
        BottomToolbarScroller.Width = Math.Max(
            280,
            Math.Min(ActualWidth - screenPadding * 2 - bottomToolbarChromeWidth, 816));
        UpdateLayout();

        var topHeight = TopToolbar.ActualHeight;
        var bottomHeight = BottomToolbar.ActualHeight;
        var stackedHeight = topHeight + gap + bottomHeight;
        var spaceAbove = Math.Max(0, _selectionBounds.Top - screenPadding);
        var spaceBelow = Math.Max(0, ActualHeight - screenPadding - _selectionBounds.Bottom);
        var topFitsAbove = spaceAbove >= topHeight + gap;
        var bottomFitsAbove = spaceAbove >= bottomHeight + gap;
        var topFitsBelow = spaceBelow >= topHeight + gap;
        var bottomFitsBelow = spaceBelow >= bottomHeight + gap;
        double topY;
        double bottomY;

        if (topFitsAbove && bottomFitsBelow)
        {
            topY = _selectionBounds.Top - topHeight - gap;
            bottomY = _selectionBounds.Bottom + gap;
        }
        else if (spaceAbove >= stackedHeight + gap)
        {
            bottomY = _selectionBounds.Top - bottomHeight - gap;
            topY = bottomY - topHeight - gap;
        }
        else if (spaceBelow >= stackedHeight + gap)
        {
            topY = _selectionBounds.Bottom + gap;
            bottomY = topY + topHeight + gap;
        }
        else if (topFitsAbove)
        {
            // 上方只能容纳一条工具栏时，优先把顶部功能区放到选区外，
            // 避免因为整组放不下就让两条工具栏一起遮挡截图内容。
            topY = _selectionBounds.Top - topHeight - gap;
            bottomY = Math.Clamp(
                _selectionBounds.Top + gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - bottomHeight - screenPadding));
        }
        else if (bottomFitsBelow)
        {
            bottomY = _selectionBounds.Bottom + gap;
            topY = Math.Clamp(
                _selectionBounds.Bottom - topHeight - gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - topHeight - screenPadding));
        }
        else if (bottomFitsAbove)
        {
            bottomY = _selectionBounds.Top - bottomHeight - gap;
            topY = Math.Clamp(
                _selectionBounds.Top + gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - topHeight - screenPadding));
        }
        else if (topFitsBelow)
        {
            topY = _selectionBounds.Bottom + gap;
            bottomY = Math.Clamp(
                _selectionBounds.Bottom - bottomHeight - gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - bottomHeight - screenPadding));
        }
        else
        {
            topY = Math.Clamp(
                _selectionBounds.Top + gap,
                screenPadding,
                Math.Max(screenPadding, ActualHeight - stackedHeight - gap - screenPadding));
            bottomY = topY + topHeight + gap;
            if (bottomY + bottomHeight > ActualHeight - screenPadding)
            {
                bottomY = Math.Max(screenPadding, ActualHeight - bottomHeight - screenPadding);
                topY = Math.Max(screenPadding, bottomY - topHeight - gap);
            }
        }

        var topX = GetToolbarHorizontalPosition(TopToolbar.ActualWidth, screenPadding);
        var bottomX = GetToolbarHorizontalPosition(BottomToolbar.ActualWidth, screenPadding);

        Canvas.SetLeft(TopToolbar, Math.Round(topX));
        Canvas.SetTop(TopToolbar, Math.Round(topY));
        Canvas.SetLeft(BottomToolbar, Math.Round(bottomX));
        Canvas.SetTop(BottomToolbar, Math.Round(bottomY));

        var stylePanel = RectangleStylePanel.Visibility == Visibility.Visible
            ? (FrameworkElement)RectangleStylePanel
            : ArrowStylePanel.Visibility == Visibility.Visible
                ? ArrowStylePanel
                : TextStylePanel.Visibility == Visibility.Visible
                    ? TextStylePanel
                    : MosaicStylePanel.Visibility == Visibility.Visible
                        ? MosaicStylePanel
                        : BrushStylePanel.Visibility == Visibility.Visible
                            ? BrushStylePanel
                            : WatermarkStylePanel.Visibility == Visibility.Visible
                                ? WatermarkStylePanel
                                : null;
        if (stylePanel is not null)
        {
            stylePanel.UpdateLayout();
            var panelWidth = stylePanel.ActualWidth;
            var panelHeight = stylePanel.ActualHeight;
            var panelX = GetToolbarHorizontalPosition(panelWidth, screenPadding);
            var panelY = bottomY + BottomToolbar.ActualHeight + gap;

            var verticalCandidates = new[]
            {
                bottomY + BottomToolbar.ActualHeight + gap,
                bottomY - panelHeight - gap,
                _selectionBounds.Top - panelHeight - gap,
                _selectionBounds.Bottom + gap
            };
            var foundOutsidePlacement = false;
            foreach (var candidateY in verticalCandidates)
            {
                if (!IsToolbarPlacementClear(panelX, candidateY, panelWidth, panelHeight, screenPadding))
                {
                    continue;
                }

                panelY = candidateY;
                foundOutsidePlacement = true;
                break;
            }

            if (!foundOutsidePlacement)
            {
                var leftSpace = _selectionBounds.Left - gap - screenPadding;
                var rightSpace = ActualWidth - screenPadding - _selectionBounds.Right - gap;
                var useLeftSide = leftSpace >= rightSpace;
                var sideSpace = useLeftSide ? leftSpace : rightSpace;

                if (sideSpace >= 180)
                {
                    stylePanel.MaxWidth = sideSpace;
                    stylePanel.UpdateLayout();
                    panelWidth = stylePanel.ActualWidth;
                    panelHeight = stylePanel.ActualHeight;
                    panelX = useLeftSide
                        ? _selectionBounds.Left - gap - panelWidth
                        : _selectionBounds.Right + gap;
                    panelY = Math.Clamp(
                        _selectionBounds.Top,
                        screenPadding,
                        Math.Max(screenPadding, ActualHeight - panelHeight - screenPadding));
                    foundOutsidePlacement = true;
                }
            }

            if (!foundOutsidePlacement)
            {
                var maximumPanelY = Math.Max(
                    screenPadding,
                    ActualHeight - panelHeight - screenPadding);
                panelY = Math.Clamp(
                    bottomY - panelHeight - gap,
                    screenPadding,
                    maximumPanelY);
            }

            Canvas.SetLeft(stylePanel, Math.Round(panelX));
            Canvas.SetTop(stylePanel, Math.Round(panelY));
        }
    }

    private bool IsToolbarPlacementClear(
        double left,
        double top,
        double width,
        double height,
        double screenPadding)
    {
        if (left < screenPadding
            || top < screenPadding
            || left + width > ActualWidth - screenPadding
            || top + height > ActualHeight - screenPadding)
        {
            return false;
        }

        var candidate = new Rect(left, top, width, height);
        if (candidate.IntersectsWith(_selectionBounds))
        {
            return false;
        }

        var topToolbarBounds = new Rect(
            Canvas.GetLeft(TopToolbar),
            Canvas.GetTop(TopToolbar),
            TopToolbar.ActualWidth,
            TopToolbar.ActualHeight);
        var bottomToolbarBounds = new Rect(
            Canvas.GetLeft(BottomToolbar),
            Canvas.GetTop(BottomToolbar),
            BottomToolbar.ActualWidth,
            BottomToolbar.ActualHeight);
        return !candidate.IntersectsWith(topToolbarBounds)
            && !candidate.IntersectsWith(bottomToolbarBounds);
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
        RectangleStylePanel.Visibility = Visibility.Collapsed;
        ArrowStylePanel.Visibility = Visibility.Collapsed;
        TextStylePanel.Visibility = Visibility.Collapsed;
        MosaicStylePanel.Visibility = Visibility.Collapsed;
        BrushStylePanel.Visibility = Visibility.Collapsed;
        WatermarkStylePanel.Visibility = Visibility.Collapsed;
        TopToolbar.UpdateLayout();
        Canvas.SetLeft(TopToolbar, Math.Round(Math.Max(12, (ActualWidth - TopToolbar.ActualWidth) / 2)));
        Canvas.SetTop(TopToolbar, 18);
    }

    private void HideToolbars()
    {
        TopToolbar.Visibility = Visibility.Collapsed;
        BottomToolbar.Visibility = Visibility.Collapsed;
        RectangleStylePanel.Visibility = Visibility.Collapsed;
        ArrowStylePanel.Visibility = Visibility.Collapsed;
        TextStylePanel.Visibility = Visibility.Collapsed;
        MosaicStylePanel.Visibility = Visibility.Collapsed;
        BrushStylePanel.Visibility = Visibility.Collapsed;
        WatermarkStylePanel.Visibility = Visibility.Collapsed;
    }

    private void ResetSelection()
    {
        EndPointerInteraction();
        ClearTranslationPreview(cancelPendingRequest: true);
        TranslateButton.IsEnabled = false;
        _selectedImage = null;
        _selectionBounds = Rect.Empty;
        _hasConfirmedSelection = false;
        _rectangleAnnotations.Clear();
        _undoRectangleHistory.Clear();
        _redoRectangleHistory.Clear();
        _selectedRectangleId = null;
        _isTextEditing = false;
        _textHistoryBeforeEditing = null;
        TextEditor.Visibility = Visibility.Collapsed;
        AnnotationCanvas.Children.Clear();
        RectangleAnnotationHandles.Visibility = Visibility.Collapsed;
        SelectionFrame.Visibility = Visibility.Collapsed;
        SelectionHandles.Visibility = Visibility.Collapsed;
        BottomToolbar.Visibility = Visibility.Collapsed;
        DimTop.Visibility = Visibility.Collapsed;
        DimBottom.Visibility = Visibility.Collapsed;
        DimLeft.Visibility = Visibility.Collapsed;
        DimRight.Visibility = Visibility.Collapsed;
        FullDimmer.Visibility = Visibility.Collapsed;
        InstructionPanel.Visibility = Visibility.Visible;
        _isAutoSelectionPreview = false;
        _isAutoSelectionFullscreen = false;
        _isAutoSelectionPressPending = false;
        _autoSelectionCandidates = [];
        _autoSelectionIndex = 0;
        SelectionSizeText.Text = _fixedPixelSize is null
            ? "等待框选"
            : $"{(int)_fixedPixelSize.Value.Width} × {(int)_fixedPixelSize.Value.Height}";
        PositionInitialToolbar();
        PositionInstruction();
        if (_fixedPixelSize is null)
        {
            InstructionText.Text = GetFreeSelectionInstruction();
            if (_enableAutoElementDetection)
            {
                UpdateAutomaticSelection(_lastPointerPosition, forceRefresh: true);
            }
        }
        UpdateMagnifier(_lastPointerPosition);
        Cursor = Cursors.Cross;
    }

    private void PositionInstruction()
    {
        InstructionPanel.UpdateLayout();
        TopToolbar.UpdateLayout();
        Canvas.SetLeft(InstructionPanel, Math.Round(Math.Max(12, (ActualWidth - InstructionPanel.ActualWidth) / 2)));
        Canvas.SetTop(InstructionPanel, Math.Round(Math.Max(76, Canvas.GetTop(TopToolbar) + TopToolbar.ActualHeight + 12)));
    }

    private string GetFreeSelectionInstruction()
    {
        return _enableAutoElementDetection
            ? "移动鼠标自动选区 · Ctrl+滚轮切换 · Tab 全屏 · 单击确认"
            : "按住鼠标拖动框选区域 · Esc 或右键取消";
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
        InstructionText.Text = GetFreeSelectionInstruction();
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

        Canvas.SetLeft(InstructionPanel, Math.Round(instructionX));
        Canvas.SetTop(InstructionPanel, Math.Round(groupTop));
        Canvas.SetLeft(TopToolbar, Math.Round(toolbarX));
        Canvas.SetTop(TopToolbar, Math.Round(groupTop + InstructionPanel.ActualHeight + groupGap));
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

    private void RectangleButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationTool(AnnotationTool.Rectangle);
    }

    private void MoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

        _isWatermarkPanelOpen = false;
        _activeAnnotationTool = AnnotationTool.Move;
        _selectedRectangleId = null;
        UpdateAnnotationToolButtons();
        RefreshRectangleAnnotationVisuals();
        ShowToolbars();
        UpdatePointerCursor(_lastPointerPosition);
        CaptureSurface.Focus();
    }

    private void EllipseButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationTool(AnnotationTool.Ellipse);
    }

    private void ArrowButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationTool(AnnotationTool.Arrow);
    }

    private void TextButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationTool(AnnotationTool.Text);
    }

    private void MosaicButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationTool(AnnotationTool.Mosaic);
    }

    private void BrushButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleAnnotationTool(AnnotationTool.Brush);
    }

    private void WatermarkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

        _isWatermarkPanelOpen = !_isWatermarkPanelOpen;
        if (_isWatermarkPanelOpen)
        {
            _activeAnnotationTool = AnnotationTool.None;
            _selectedRectangleId = null;
            if (!_watermarkVisible && !string.IsNullOrWhiteSpace(_watermarkText))
            {
                _watermarkVisible = true;
            }
            SyncWatermarkControls();
        }

        UpdateAnnotationToolButtons();
        RefreshRectangleAnnotationVisuals();
        ShowToolbars();
        CaptureSurface.Focus();
    }

    private void ToggleAnnotationTool(AnnotationTool tool)
    {
        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

        _isWatermarkPanelOpen = false;
        _activeAnnotationTool = _activeAnnotationTool == tool ? AnnotationTool.Move : tool;
        _selectedRectangleId = null;
        UpdateAnnotationToolButtons();
        RefreshRectangleAnnotationVisuals();
        if (_activeAnnotationTool == AnnotationTool.Arrow)
        {
            UpdateArrowStyleFeedback();
        }
        else if (_activeAnnotationTool == AnnotationTool.Text)
        {
            SyncTextStyleControlsFromCurrentTarget();
        }
        else if (_activeAnnotationTool == AnnotationTool.Mosaic)
        {
            SyncMosaicStyleControlsFromCurrentTarget();
        }
        else if (_activeAnnotationTool == AnnotationTool.Brush)
        {
            SyncBrushStyleControlsFromCurrentTarget();
        }
        else
        {
            SyncRectangleStyleControlsFromCurrentTarget();
        }
        ShowToolbars();
        UpdatePointerCursor(_lastPointerPosition);
        CaptureSurface.Focus();
    }

    private void UpdateAnnotationToolButtons()
    {
        SetScreenshotToolbarButtonSelection(
            MoveButton,
            MoveDefaultIcon,
            MoveSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Move);
        SetScreenshotToolbarButtonSelection(
            RectangleButton,
            RectangleDefaultIcon,
            RectangleSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Rectangle);
        SetScreenshotToolbarButtonSelection(
            EllipseButton,
            EllipseDefaultIcon,
            EllipseSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Ellipse);
        SetScreenshotToolbarButtonSelection(
            ArrowButton,
            ArrowDefaultIcon,
            ArrowSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Arrow);
        SetScreenshotToolbarButtonSelection(
            TextButton,
            TextDefaultIcon,
            TextSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Text);
        SetScreenshotToolbarButtonSelection(
            MosaicButton,
            MosaicDefaultIcon,
            MosaicSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Mosaic);
        SetScreenshotToolbarButtonSelection(
            BrushButton,
            BrushDefaultIcon,
            BrushSelectedIcon,
            _activeAnnotationTool == AnnotationTool.Brush);
        SetScreenshotToolbarButtonSelection(
            WatermarkButton,
            WatermarkDefaultIcon,
            WatermarkSelectedIcon,
            _isWatermarkPanelOpen || _watermarkVisible);
        AnnotationStyleTitle.Text = _activeAnnotationTool == AnnotationTool.Ellipse ? "圆形" : "矩形";
    }

    private static void SetScreenshotToolbarButtonSelection(
        Button button,
        FrameworkElement defaultIcon,
        FrameworkElement selectedIcon,
        bool isSelected)
    {
        button.Tag = isSelected ? "Selected" : null;
        defaultIcon.Visibility = isSelected ? Visibility.Collapsed : Visibility.Visible;
        selectedIcon.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RectangleStrokePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button
            || button.Tag is not string value
            || !double.TryParse(value, out var width))
        {
            return;
        }

        var nextWidth = Math.Clamp(
            width,
            MinimumRectangleStrokeWidth,
            MaximumRectangleStrokeWidth);
        ApplyRectangleStyleChange(
            annotation => annotation with { StrokeWidth = nextWidth },
            () => SetSessionStrokeWidth(nextWidth));
    }

    private void RectangleStrokeColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingRectangleStyleControls)
        {
            return;
        }

        var nextColor = GetSelectedPaletteColor(
            RectangleStrokeColorComboBox,
            GetCurrentRectangleStyle().StrokeColor);
        ApplyRectangleStyleChange(
            annotation => annotation with { StrokeColor = nextColor },
            () => SetSessionStrokeColor(nextColor));
    }

    private void RectangleFillColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingRectangleStyleControls)
        {
            return;
        }

        var nextColor = GetSelectedPaletteColor(
            RectangleFillColorComboBox,
            GetCurrentRectangleStyle().FillColor);
        ApplyRectangleStyleChange(
            annotation => annotation with { FillColor = nextColor },
            () => SetSessionFillColor(nextColor));
    }

    private void RectangleFillTransparencySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingRectangleStyleControls)
        {
            return;
        }

        var nextTransparency = Math.Clamp(e.NewValue, 0, 100);
        ApplyRectangleStyleChange(
            annotation => annotation with { FillTransparency = nextTransparency },
            () => SetSessionFillTransparency(nextTransparency));
    }

    private void RectangleCustomStrokeColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryChooseCustomColor(GetCurrentRectangleStyle().StrokeColor, out var selected))
        {
            return;
        }

        ApplyRectangleStyleChange(
            annotation => annotation with { StrokeColor = selected },
            () => SetSessionStrokeColor(selected));
        _isSyncingRectangleStyleControls = true;
        RectangleStrokeColorComboBox.SelectedIndex = -1;
        _isSyncingRectangleStyleControls = false;
        RefocusOverlay();
    }

    private void RectangleCustomFillColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryChooseCustomColor(GetCurrentRectangleStyle().FillColor, out var selected))
        {
            return;
        }

        ApplyRectangleStyleChange(
            annotation => annotation with { FillColor = selected },
            () => SetSessionFillColor(selected));
        _isSyncingRectangleStyleControls = true;
        RectangleFillColorComboBox.SelectedIndex = -1;
        _isSyncingRectangleStyleControls = false;
        RefocusOverlay();
    }

    private void ArrowStrokePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button
            || button.Tag is not string value
            || !double.TryParse(value, out var width))
        {
            return;
        }

        var nextWidth = Math.Clamp(
            width,
            MinimumRectangleStrokeWidth,
            MaximumRectangleStrokeWidth);
        ApplyArrowStyleChange(
            annotation => annotation with { StrokeWidth = nextWidth },
            () => _arrowStrokeWidth = nextWidth);
    }

    private void ArrowTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingArrowStyleControls
            || ArrowTypeComboBox?.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var nextStyle = (item.Tag as string) switch
        {
            "Double" => ArrowHeadStyle.Double,
            "Line" => ArrowHeadStyle.Line,
            _ => ArrowHeadStyle.Single
        };
        ApplyArrowStyleChange(
            annotation => annotation with { ArrowHeadStyle = nextStyle },
            () => _arrowHeadStyle = nextStyle);
    }

    private void ArrowColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingArrowStyleControls)
        {
            return;
        }

        var nextColor = GetSelectedPaletteColor(
            ArrowColorComboBox,
            GetCurrentArrowStyle().Color);
        ApplyArrowStyleChange(
            annotation => annotation with { StrokeColor = nextColor },
            () => _arrowColor = nextColor);
    }

    private void ArrowCustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryChooseCustomColor(GetCurrentArrowStyle().Color, out var selected))
        {
            return;
        }

        ApplyArrowStyleChange(
            annotation => annotation with { StrokeColor = selected },
            () => _arrowColor = selected);
        _isSyncingArrowStyleControls = true;
        ArrowColorComboBox.SelectedIndex = -1;
        _isSyncingArrowStyleControls = false;
        RefocusOverlay();
    }

    private void TextFontSizePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button
            || button.Tag is not string value
            || !double.TryParse(value, out var fontSize))
        {
            return;
        }

        ApplyTextStyleChange(
            annotation => annotation with { FontSize = fontSize },
            () => _textFontSize = fontSize);
    }

    private void TextColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingTextStyleControls)
        {
            return;
        }

        var nextColor = GetSelectedPaletteColor(
            TextColorComboBox,
            GetCurrentTextStyle().TextColor);
        ApplyTextStyleChange(
            annotation => annotation with { StrokeColor = nextColor },
            () => _textColor = nextColor);
    }

    private void TextFillColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingTextStyleControls)
        {
            return;
        }

        var nextColor = GetSelectedPaletteColor(
            TextFillColorComboBox,
            GetCurrentTextStyle().FillColor);
        ApplyTextStyleChange(
            annotation => annotation with { FillColor = nextColor },
            () => _textFillColor = nextColor);
    }

    private void TextFillTransparencySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingTextStyleControls)
        {
            return;
        }

        var nextTransparency = Math.Clamp(e.NewValue, 0, 100);
        ApplyTextStyleChange(
            annotation => annotation with { FillTransparency = nextTransparency },
            () => _textFillTransparency = nextTransparency);
    }

    private void TextCustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryChooseCustomColor(GetCurrentTextStyle().TextColor, out var selected))
        {
            return;
        }

        ApplyTextStyleChange(
            annotation => annotation with { StrokeColor = selected },
            () => _textColor = selected);
        _isSyncingTextStyleControls = true;
        TextColorComboBox.SelectedIndex = -1;
        _isSyncingTextStyleControls = false;
        RefocusOverlay();
    }

    private TextAnnotationStyle GetCurrentTextStyle()
    {
        var selected = FindSelectedRectangle();
        return selected is { Tool: AnnotationTool.Text }
            ? new TextAnnotationStyle(
                selected.FontSize,
                selected.StrokeColor,
                selected.FillColor,
                selected.FillTransparency)
            : new TextAnnotationStyle(
                _textFontSize,
                _textColor,
                _textFillColor,
                _textFillTransparency);
    }

    private void ApplyTextStyleChange(
        Func<RectangleAnnotationState, RectangleAnnotationState> updateSelected,
        Action updateDefault)
    {
        var selected = FindSelectedRectangle();
        updateDefault();
        if (selected is not { Tool: AnnotationTool.Text })
        {
            SyncTextStyleControlsFromCurrentTarget();
            return;
        }

        var updated = updateSelected(selected);
        if (updated.FontSize != selected.FontSize)
        {
            updated = ResizeTextAnnotationToContent(updated, updated.Text);
        }

        if (_isTextEditing)
        {
            ReplaceRectangle(updated);
            ApplyTextEditorStyle(updated);
            PositionTextEditor(updated.Bounds);
            RefreshRectangleAnnotationVisuals();
            SyncTextStyleControlsFromCurrentTarget();
            TextEditor.Focus();
            return;
        }

        if (updated == selected)
        {
            SyncTextStyleControlsFromCurrentTarget();
            return;
        }

        var before = CaptureRectangleSnapshot();
        ReplaceRectangle(updated);
        MoveRectangleToTop(updated.Id);
        CommitRectangleHistory(before);
        RefreshRectangleAnnotationVisuals();
        SyncTextStyleControlsFromCurrentTarget();
        UpdateHistoryButtons();
    }

    private void SyncTextStyleControlsFromCurrentTarget()
    {
        if (TextFontSizeText is null
            || TextColorComboBox is null
            || TextFillColorComboBox is null
            || TextColorPreview is null
            || TextFillColorPreview is null
            || TextFillTransparencySlider is null
            || TextFillTransparencyText is null)
        {
            return;
        }

        var style = GetCurrentTextStyle();
        _isSyncingTextStyleControls = true;
        TextFontSizeText.Text = $"{style.FontSize:0.#} 像素";
        TextColorComboBox.SelectedIndex = FindPaletteColorIndex(
            TextColorComboBox,
            style.TextColor);
        TextFillColorComboBox.SelectedIndex = FindPaletteColorIndex(
            TextFillColorComboBox,
            style.FillColor);
        TextFillTransparencySlider.Value = style.FillTransparency;
        _isSyncingTextStyleControls = false;
        TextColorPreview.Background = new SolidColorBrush(style.TextColor);
        TextFillColorPreview.Background = new SolidColorBrush(
            GetFillColorWithTransparency(
                style.FillColor,
                style.FillTransparency));
        TextFillTransparencyText.Text = $"{style.FillTransparency:0}%";
    }

    private void UpdateArrowStyleFeedback()
    {
        if (ArrowStrokeWidthText is null
            || ArrowTypeComboBox is null
            || ArrowColorComboBox is null
            || ArrowColorPreview is null)
        {
            return;
        }

        var style = GetCurrentArrowStyle();
        _isSyncingArrowStyleControls = true;
        ArrowStrokeWidthText.Text = $"{style.StrokeWidth:0.#} 像素";
        ArrowTypeComboBox.SelectedIndex = style.HeadStyle switch
        {
            ArrowHeadStyle.Double => 1,
            ArrowHeadStyle.Line => 2,
            _ => 0
        };
        ArrowColorComboBox.SelectedIndex = FindPaletteColorIndex(ArrowColorComboBox, style.Color);
        _isSyncingArrowStyleControls = false;
        ArrowColorPreview.Background = new SolidColorBrush(style.Color);
    }

    private ArrowAnnotationStyle GetCurrentArrowStyle()
    {
        var selected = FindSelectedRectangle();
        return selected is { Tool: AnnotationTool.Arrow }
            ? new ArrowAnnotationStyle(
                selected.StrokeWidth,
                selected.StrokeColor,
                selected.ArrowHeadStyle)
            : new ArrowAnnotationStyle(_arrowStrokeWidth, _arrowColor, _arrowHeadStyle);
    }

    private void ApplyArrowStyleChange(
        Func<RectangleAnnotationState, RectangleAnnotationState> updateSelected,
        Action updateDefault)
    {
        var selected = FindSelectedRectangle();
        updateDefault();
        if (selected is not { Tool: AnnotationTool.Arrow })
        {
            UpdateArrowStyleFeedback();
            return;
        }

        if (_isArrowPolylineCreating)
        {
            ReplaceRectangle(updateSelected(selected));
            RefreshRectangleAnnotationVisuals();
            UpdateArrowStyleFeedback();
            return;
        }

        var before = CaptureRectangleSnapshot();
        var updated = updateSelected(selected);
        if (updated == selected)
        {
            UpdateArrowStyleFeedback();
            return;
        }

        ReplaceRectangle(updated);
        MoveRectangleToTop(updated.Id);
        CommitRectangleHistory(before);
        RefreshRectangleAnnotationVisuals();
        UpdateArrowStyleFeedback();
        UpdateHistoryButtons();
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        UndoRectangleAction();
        RefocusOverlay();
    }

    private void RedoButton_Click(object sender, RoutedEventArgs e)
    {
        RedoRectangleAction();
        RefocusOverlay();
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_enableAutoElementDetection
            && !_hasConfirmedSelection
            && _fixedPixelSize is null
            && !_isProcessing
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            CycleAutomaticSelection(Math.Sign(e.Delta));
            e.Handled = true;
            return;
        }

        var isShapeTool = _activeAnnotationTool is AnnotationTool.Rectangle or AnnotationTool.Ellipse;
        var isTextTool = _activeAnnotationTool == AnnotationTool.Text;
        if ((!isShapeTool && !isTextTool)
            || !_hasConfirmedSelection
            || _isProcessing
            || TopToolbar.IsMouseOver
            || BottomToolbar.IsMouseOver
            || RectangleStylePanel.IsMouseOver
            || ArrowStylePanel.IsMouseOver
            || TextStylePanel.IsMouseOver
            || MosaicStylePanel.IsMouseOver
            || BrushStylePanel.IsMouseOver
            || WatermarkStylePanel.IsMouseOver
            || !_selectionBounds.Contains(e.GetPosition(CaptureSurface)))
        {
            return;
        }

        var direction = Math.Sign(e.Delta);
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (isTextTool)
            {
                var nextTransparency = Math.Clamp(
                    GetCurrentTextStyle().FillTransparency + direction,
                    0,
                    100);
                ApplyTextStyleChange(
                    annotation => annotation with { FillTransparency = nextTransparency },
                    () => _textFillTransparency = nextTransparency);
                SyncTextStyleControlsFromCurrentTarget();
            }
            else
            {
                var nextTransparency = Math.Clamp(
                    GetCurrentRectangleStyle().FillTransparency + direction,
                    0,
                    100);
                ApplyRectangleStyleChange(
                    annotation => annotation with { FillTransparency = nextTransparency },
                    () => SetSessionFillTransparency(nextTransparency));
                SyncRectangleStyleControlsFromCurrentTarget();
            }
        }
        else if (isShapeTool)
        {
            var nextWidth = Math.Clamp(
                GetCurrentRectangleStyle().StrokeWidth + direction * 0.5,
                MinimumRectangleStrokeWidth,
                MaximumRectangleStrokeWidth);
            ApplyRectangleStyleChange(
                annotation => annotation with { StrokeWidth = nextWidth },
                () => SetSessionStrokeWidth(nextWidth));
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    private void UpdateRectangleStyleFeedback()
    {
        if (RectangleStrokeWidthText is null
            || RectangleFillTransparencyText is null
            || RectangleStrokeColorPreview is null
            || RectangleFillColorPreview is null)
        {
            return;
        }

        var style = GetCurrentRectangleStyle();
        RectangleStrokeWidthText.Text = $"{style.StrokeWidth:0.#} 像素";
        RectangleFillTransparencyText.Text = $"{style.FillTransparency:0}%";
        RectangleStrokeColorPreview.Background = new SolidColorBrush(style.StrokeColor);

        var fillPreviewColor = style.FillColor;
        fillPreviewColor.A = (byte)Math.Clamp(
            Math.Round(255 * (100 - style.FillTransparency) / 100),
            0,
            255);
        RectangleFillColorPreview.Background = new SolidColorBrush(fillPreviewColor);
    }

    private RectangleAnnotationStyle GetCurrentRectangleStyle()
    {
        var selected = FindSelectedRectangle();
        return selected is not null
            ? new RectangleAnnotationStyle(
                selected.StrokeWidth,
                selected.StrokeColor,
                selected.FillColor,
                selected.FillTransparency)
            : GetDefaultAnnotationStyle(_activeAnnotationTool);
    }

    private RectangleAnnotationStyle GetDefaultAnnotationStyle(AnnotationTool tool)
    {
        return tool == AnnotationTool.Ellipse
            ? new RectangleAnnotationStyle(
                _ellipseStrokeWidth,
                _ellipseStrokeColor,
                _ellipseFillColor,
                _ellipseFillTransparency)
            : new RectangleAnnotationStyle(
                _rectangleStrokeWidth,
                _rectangleStrokeColor,
                _rectangleFillColor,
                _rectangleFillTransparency);
    }

    private void ApplyRectangleStyleChange(
        Func<RectangleAnnotationState, RectangleAnnotationState> updateSelected,
        Action updateDefault)
    {
        var selected = FindSelectedRectangle();
        updateDefault();
        if (selected is null)
        {
            UpdateRectangleStyleFeedback();
            return;
        }

        var before = CaptureRectangleSnapshot();
        var updated = updateSelected(selected);
        if (updated == selected)
        {
            UpdateRectangleStyleFeedback();
            return;
        }

        ReplaceRectangle(updated);
        MoveRectangleToTop(updated.Id);
        CommitRectangleHistory(before);
        RefreshRectangleAnnotationVisuals();
        SyncRectangleStyleControlsFromCurrentTarget();
        UpdateHistoryButtons();
    }

    private void ApplyRectangleStyleToSessionDefaults(RectangleAnnotationState annotation)
    {
        if (annotation.Tool == AnnotationTool.Brush)
        {
            _brushSize = annotation.StrokeWidth;
            _brushColor = annotation.StrokeColor;
            return;
        }

        if (annotation.Tool == AnnotationTool.Mosaic)
        {
            _mosaicKind = annotation.MosaicKind;
            _mosaicSize = annotation.MosaicSize;
            return;
        }

        if (annotation.Tool == AnnotationTool.Text)
        {
            _textFontSize = annotation.FontSize;
            _textColor = annotation.StrokeColor;
            _textFillColor = annotation.FillColor;
            _textFillTransparency = annotation.FillTransparency;
            return;
        }

        if (annotation.Tool == AnnotationTool.Arrow)
        {
            _arrowStrokeWidth = annotation.StrokeWidth;
            _arrowColor = annotation.StrokeColor;
            _arrowHeadStyle = annotation.ArrowHeadStyle;
            return;
        }

        if (annotation.Tool == AnnotationTool.Ellipse)
        {
            _ellipseStrokeWidth = annotation.StrokeWidth;
            _ellipseStrokeColor = annotation.StrokeColor;
            _ellipseFillColor = annotation.FillColor;
            _ellipseFillTransparency = annotation.FillTransparency;
            return;
        }

        _rectangleStrokeWidth = annotation.StrokeWidth;
        _rectangleStrokeColor = annotation.StrokeColor;
        _rectangleFillColor = annotation.FillColor;
        _rectangleFillTransparency = annotation.FillTransparency;
    }

    private AnnotationTool GetStyleTargetTool()
    {
        return FindSelectedRectangle()?.Tool ?? _activeAnnotationTool;
    }

    private void SetSessionStrokeWidth(double value)
    {
        if (GetStyleTargetTool() == AnnotationTool.Ellipse)
        {
            _ellipseStrokeWidth = value;
        }
        else
        {
            _rectangleStrokeWidth = value;
        }
    }

    private void SetSessionStrokeColor(Color value)
    {
        if (GetStyleTargetTool() == AnnotationTool.Ellipse)
        {
            _ellipseStrokeColor = value;
        }
        else
        {
            _rectangleStrokeColor = value;
        }
    }

    private void SetSessionFillColor(Color value)
    {
        if (GetStyleTargetTool() == AnnotationTool.Ellipse)
        {
            _ellipseFillColor = value;
        }
        else
        {
            _rectangleFillColor = value;
        }
    }

    private void SetSessionFillTransparency(double value)
    {
        if (GetStyleTargetTool() == AnnotationTool.Ellipse)
        {
            _ellipseFillTransparency = value;
        }
        else
        {
            _rectangleFillTransparency = value;
        }
    }

    private void SyncRectangleStyleControlsFromCurrentTarget()
    {
        if (RectangleFillTransparencySlider is null
            || RectangleStrokeColorComboBox is null
            || RectangleFillColorComboBox is null)
        {
            return;
        }

        var style = GetCurrentRectangleStyle();
        _isSyncingRectangleStyleControls = true;
        RectangleFillTransparencySlider.Value = style.FillTransparency;
        RectangleStrokeColorComboBox.SelectedIndex =
            FindPaletteColorIndex(RectangleStrokeColorComboBox, style.StrokeColor);
        RectangleFillColorComboBox.SelectedIndex =
            FindPaletteColorIndex(RectangleFillColorComboBox, style.FillColor);
        _isSyncingRectangleStyleControls = false;
        UpdateRectangleStyleFeedback();
    }

    private void SyncCurrentAnnotationStyleControls()
    {
        var tool = FindSelectedRectangle()?.Tool ?? _activeAnnotationTool;
        switch (tool)
        {
            case AnnotationTool.Arrow:
                UpdateArrowStyleFeedback();
                break;
            case AnnotationTool.Text:
                SyncTextStyleControlsFromCurrentTarget();
                break;
            case AnnotationTool.Mosaic:
                SyncMosaicStyleControlsFromCurrentTarget();
                break;
            case AnnotationTool.Brush:
                SyncBrushStyleControlsFromCurrentTarget();
                break;
            default:
                SyncRectangleStyleControlsFromCurrentTarget();
                break;
        }
    }

    private void MosaicTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingMosaicStyleControls
            || MosaicTypeComboBox?.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var kind = string.Equals(item.Tag as string, "Blur", StringComparison.Ordinal)
            ? MosaicKind.Blur
            : MosaicKind.Pixel;
        ApplyMosaicStyleChange(
            annotation => annotation with { MosaicKind = kind },
            () => _mosaicKind = kind);
    }

    private void BrushSizePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button
            || button.Tag is not string value
            || !double.TryParse(value, out var size))
        {
            return;
        }

        var nextSize = Math.Clamp(size, 1, 64);
        ApplyBrushStyleChange(
            annotation => annotation with { StrokeWidth = nextSize },
            () => _brushSize = nextSize);
    }

    private void WatermarkTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingWatermarkControls || WatermarkTextBox is null)
        {
            return;
        }

        _watermarkText = WatermarkTextBox.Text;
        _watermarkVisible = WatermarkVisibilityCheckBox?.IsChecked == true
            && !string.IsNullOrWhiteSpace(_watermarkText);
        UpdateWatermarkFeedback();
        RefreshRectangleAnnotationVisuals();
        UpdateAnnotationToolButtons();
    }

    private void WatermarkVisibilityCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingWatermarkControls || WatermarkVisibilityCheckBox is null)
        {
            return;
        }

        _watermarkVisible = WatermarkVisibilityCheckBox.IsChecked == true
            && !string.IsNullOrWhiteSpace(_watermarkText);
        RefreshRectangleAnnotationVisuals();
        UpdateAnnotationToolButtons();
    }

    private void WatermarkTransparencySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingWatermarkControls)
        {
            return;
        }

        _watermarkTransparency = Math.Clamp(Math.Round(e.NewValue), 0, 100);
        UpdateWatermarkFeedback();
        RefreshRectangleAnnotationVisuals();
    }

    private void WatermarkAngleSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingWatermarkControls)
        {
            return;
        }

        _watermarkAngle = Math.Clamp(Math.Round(e.NewValue), -90, 90);
        UpdateWatermarkFeedback();
        RefreshRectangleAnnotationVisuals();
    }

    private void WatermarkColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingWatermarkControls)
        {
            return;
        }

        _watermarkColor = GetSelectedPaletteColor(WatermarkColorComboBox, _watermarkColor);
        UpdateWatermarkFeedback();
        RefreshRectangleAnnotationVisuals();
    }

    private void WatermarkCustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryChooseCustomColor(_watermarkColor, out var selected))
        {
            return;
        }

        _watermarkColor = selected;
        _isSyncingWatermarkControls = true;
        WatermarkColorComboBox.SelectedIndex = -1;
        _isSyncingWatermarkControls = false;
        UpdateWatermarkFeedback();
        RefreshRectangleAnnotationVisuals();
    }

    private void SyncWatermarkControls()
    {
        if (WatermarkTextBox is null
            || WatermarkVisibilityCheckBox is null
            || WatermarkTransparencySlider is null
            || WatermarkAngleSlider is null
            || WatermarkColorComboBox is null)
        {
            return;
        }

        _isSyncingWatermarkControls = true;
        WatermarkTextBox.Text = _watermarkText;
        WatermarkVisibilityCheckBox.IsChecked = _watermarkVisible;
        WatermarkTransparencySlider.Value = _watermarkTransparency;
        WatermarkAngleSlider.Value = _watermarkAngle;
        WatermarkColorComboBox.SelectedIndex =
            FindPaletteColorIndex(WatermarkColorComboBox, _watermarkColor);
        _isSyncingWatermarkControls = false;
        UpdateWatermarkFeedback();
    }

    private void UpdateWatermarkFeedback()
    {
        if (WatermarkLengthText is null
            || WatermarkTransparencyText is null
            || WatermarkAngleText is null
            || WatermarkColorPreview is null)
        {
            return;
        }

        WatermarkLengthText.Text = $"{_watermarkText.Length}/16";
        WatermarkTransparencyText.Text = $"{_watermarkTransparency:0}%";
        WatermarkAngleText.Text = $"{_watermarkAngle:0}°";
        WatermarkColorPreview.Background = new SolidColorBrush(_watermarkColor);
    }

    private void BrushColorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingBrushStyleControls)
        {
            return;
        }

        var nextColor = GetSelectedPaletteColor(BrushColorComboBox, GetCurrentBrushStyle().Color);
        ApplyBrushStyleChange(
            annotation => annotation with { StrokeColor = nextColor },
            () => _brushColor = nextColor);
    }

    private void BrushCustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryChooseCustomColor(GetCurrentBrushStyle().Color, out var selected))
        {
            return;
        }

        ApplyBrushStyleChange(
            annotation => annotation with { StrokeColor = selected },
            () => _brushColor = selected);
        _isSyncingBrushStyleControls = true;
        BrushColorComboBox.SelectedIndex = -1;
        _isSyncingBrushStyleControls = false;
    }

    private BrushAnnotationStyle GetCurrentBrushStyle()
    {
        var selected = FindSelectedRectangle();
        return selected is { Tool: AnnotationTool.Brush }
            ? new BrushAnnotationStyle(selected.StrokeWidth, selected.StrokeColor)
            : new BrushAnnotationStyle(_brushSize, _brushColor);
    }

    private void ApplyBrushStyleChange(
        Func<RectangleAnnotationState, RectangleAnnotationState> updateSelected,
        Action updateDefault)
    {
        updateDefault();
        var selected = FindSelectedRectangle();
        if (selected is not { Tool: AnnotationTool.Brush })
        {
            UpdateBrushStyleFeedback();
            return;
        }

        var before = CaptureRectangleSnapshot();
        var updated = updateSelected(selected);
        if (updated == selected)
        {
            UpdateBrushStyleFeedback();
            return;
        }

        ReplaceRectangle(updated);
        MoveRectangleToTop(updated.Id);
        CommitRectangleHistory(before);
        RefreshRectangleAnnotationVisuals();
        SyncBrushStyleControlsFromCurrentTarget();
        UpdateHistoryButtons();
    }

    private void SyncBrushStyleControlsFromCurrentTarget()
    {
        if (BrushSizeText is null || BrushColorComboBox is null || BrushColorPreview is null)
        {
            return;
        }

        var style = GetCurrentBrushStyle();
        _isSyncingBrushStyleControls = true;
        BrushColorComboBox.SelectedIndex = FindPaletteColorIndex(BrushColorComboBox, style.Color);
        _isSyncingBrushStyleControls = false;
        UpdateBrushStyleFeedback();
    }

    private void UpdateBrushStyleFeedback()
    {
        if (BrushSizeText is null || BrushColorPreview is null)
        {
            return;
        }

        var style = GetCurrentBrushStyle();
        BrushSizeText.Text = $"{style.Size:0.#} 像素";
        BrushColorPreview.Background = new SolidColorBrush(style.Color);
    }

    private void MosaicSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingMosaicStyleControls)
        {
            return;
        }

        var size = Math.Clamp(Math.Round(e.NewValue), 4, 64);
        ApplyMosaicStyleChange(
            annotation => annotation with { MosaicSize = size },
            () => _mosaicSize = size);
    }

    private void ApplyMosaicStyleChange(
        Func<RectangleAnnotationState, RectangleAnnotationState> updateSelected,
        Action updateDefault)
    {
        updateDefault();
        var selected = FindSelectedRectangle();
        if (selected is not { Tool: AnnotationTool.Mosaic })
        {
            UpdateMosaicStyleFeedback();
            return;
        }

        var before = CaptureRectangleSnapshot();
        var updated = updateSelected(selected);
        if (updated == selected)
        {
            UpdateMosaicStyleFeedback();
            return;
        }

        ReplaceRectangle(updated);
        MoveRectangleToTop(updated.Id);
        CommitRectangleHistory(before);
        RefreshRectangleAnnotationVisuals();
        SyncMosaicStyleControlsFromCurrentTarget();
        UpdateHistoryButtons();
    }

    private void SyncMosaicStyleControlsFromCurrentTarget()
    {
        if (MosaicTypeComboBox is null || MosaicSizeSlider is null)
        {
            return;
        }

        var selected = FindSelectedRectangle();
        var kind = selected is { Tool: AnnotationTool.Mosaic }
            ? selected.MosaicKind
            : _mosaicKind;
        var size = selected is { Tool: AnnotationTool.Mosaic }
            ? selected.MosaicSize
            : _mosaicSize;
        _isSyncingMosaicStyleControls = true;
        MosaicTypeComboBox.SelectedIndex = kind == MosaicKind.Blur ? 1 : 0;
        MosaicSizeSlider.Value = size;
        _isSyncingMosaicStyleControls = false;
        UpdateMosaicStyleFeedback();
    }

    private void UpdateMosaicStyleFeedback()
    {
        if (MosaicSizeSettings is null
            || MosaicSizeText is null
            || MosaicSizeSlider is null
            || MosaicSizeHint is null)
        {
            return;
        }

        var selected = FindSelectedRectangle();
        var kind = selected is { Tool: AnnotationTool.Mosaic }
            ? selected.MosaicKind
            : _mosaicKind;
        var size = selected is { Tool: AnnotationTool.Mosaic }
            ? selected.MosaicSize
            : _mosaicSize;
        MosaicSizeText.Text = $"{size:0} 像素";
        MosaicSizeSettings.Visibility = kind == MosaicKind.Pixel
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static int FindPaletteColorIndex(ComboBox comboBox, Color color)
    {
        for (var index = 0; index < comboBox.Items.Count; index++)
        {
            if (comboBox.Items[index] is ComboBoxItem item
                && item.Tag is string colorText
                && ColorConverter.ConvertFromString(colorText) is Color paletteColor
                && paletteColor == color)
            {
                return index;
            }
        }

        return -1;
    }

    private static Color GetSelectedPaletteColor(ComboBox comboBox, Color fallback)
    {
        if (comboBox?.SelectedItem is not ComboBoxItem item
            || item.Tag is not string colorText)
        {
            return fallback;
        }

        return ColorConverter.ConvertFromString(colorText) is Color color
            ? color
            : fallback;
    }

    private static bool TryChooseCustomColor(Color initial, out Color selected)
    {
        using var dialog = new Forms.ColorDialog
        {
            AllowFullOpen = true,
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(initial.A, initial.R, initial.G, initial.B)
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK)
        {
            selected = initial;
            return false;
        }

        selected = Color.FromArgb(
            dialog.Color.A,
            dialog.Color.R,
            dialog.Color.G,
            dialog.Color.B);
        return true;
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
        if (TranslationPreview.Visibility == Visibility.Visible)
        {
            PositionTranslationPreview();
        }
    }

    private void ShadowButton_Click(object sender, RoutedEventArgs e)
    {
        _hasShadow = !_hasShadow;
        SelectionShadow.Opacity = _hasShadow ? 0.75 : 0;
        ShadowButton.Content = _hasShadow ? "阴影：开" : "阴影：关";
    }

    private async void TranslateButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasConfirmedSelection || _selectionBounds.IsEmpty || _isProcessing)
        {
            return;
        }

        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

        _translationCancellation?.Cancel();
        _translationCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _translationCancellation = cancellation;
        var selectionAtRequest = _selectionBounds;
        var image = CreateSelectedImage();
        ClearTranslationPreview(cancelPendingRequest: false);
        TranslateButton.Content = "翻译中…";
        TranslateButton.ToolTip = "正在上传选区并翻译为简体中文";
        SetProcessing(true);

        try
        {
            var result = await _imageTranslationService.TranslateAsync(
                image,
                "zh",
                cancellation.Token);
            if (cancellation.IsCancellationRequested
                || _translationCancellation != cancellation
                || selectionAtRequest != _selectionBounds)
            {
                return;
            }

            if (result.PastedImage is null)
            {
                TranslateButton.Content = "翻译";
                TranslateButton.ToolTip = "将当前选区翻译为简体中文";
                MessageBox.Show(
                    string.IsNullOrWhiteSpace(result.TranslatedText)
                        ? "百度图片翻译未返回可展示的译文。"
                        : result.TranslatedText,
                    "截图翻译结果",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            _translatedImage = result.PastedImage;
            _translatedSelectionBounds = selectionAtRequest;
            TranslationPreview.Source = result.PastedImage;
            PositionTranslationPreview();
            TranslationPreview.Visibility = Visibility.Visible;
            TranslateButton.Content = "已翻译";
            TranslateButton.ToolTip = string.IsNullOrWhiteSpace(result.TranslatedText)
                ? "已生成译文贴合图；再次点击可重新翻译"
                : $"{result.TranslatedText}\n\n再次点击可重新翻译";
            DiagnosticLog.Write(
                $"截图翻译成功，源语言：{result.SourceLanguage}，目标语言：{result.TargetLanguage}，原文长度：{result.SourceText.Length}，译文长度：{result.TranslatedText.Length}。");
        }
        catch (OperationCanceledException)
        {
        }
        catch (BaiduImageTranslationException error)
        {
            TranslateButton.Content = "翻译";
            TranslateButton.ToolTip = "将当前选区翻译为简体中文";
            DiagnosticLog.Write($"截图翻译失败，错误码：{error.ErrorCode}。");
            if (error.ErrorCode is "52003" or "54001")
            {
                _imageTranslationService.ClearCredentials();
            }
            MessageBox.Show(error.Message, "截图翻译", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (HttpRequestException error)
        {
            TranslateButton.Content = "翻译";
            TranslateButton.ToolTip = "将当前选区翻译为简体中文";
            DiagnosticLog.Write($"截图翻译网络请求失败：{error.GetType().Name}。");
            MessageBox.Show(
                "无法连接百度图片翻译服务，请检查网络后重试。",
                "截图翻译",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception error)
        {
            TranslateButton.Content = "翻译";
            TranslateButton.ToolTip = "将当前选区翻译为简体中文";
            DiagnosticLog.Write($"截图翻译异常：{error.GetType().Name}。");
            MessageBox.Show(
                "截图翻译失败，请稍后重试。",
                "截图翻译",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (_translationCancellation == cancellation)
            {
                _translationCancellation = null;
            }

            cancellation.Dispose();
            if (!IsClosedOrClosing())
            {
                SetProcessing(false);
            }
        }
    }

    private void PositionTranslationPreview()
    {
        Canvas.SetLeft(TranslationPreview, _selectionBounds.Left);
        Canvas.SetTop(TranslationPreview, _selectionBounds.Top);
        TranslationPreview.Width = _selectionBounds.Width;
        TranslationPreview.Height = _selectionBounds.Height;
        var radius = _isRounded ? 14 : 0;
        TranslationPreview.Clip = new RectangleGeometry(
            new Rect(0, 0, _selectionBounds.Width, _selectionBounds.Height),
            radius,
            radius);
    }

    private void ClearTranslationPreview(bool cancelPendingRequest)
    {
        if (cancelPendingRequest)
        {
            _translationCancellation?.Cancel();
        }

        _translatedImage = null;
        _translatedSelectionBounds = Rect.Empty;
        TranslationPreview.Source = null;
        TranslationPreview.Visibility = Visibility.Collapsed;
        TranslateButton.Content = "翻译";
        TranslateButton.ToolTip = "将当前选区翻译为简体中文";
    }

    private async void QrCopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_qrCodeContent))
        {
            return;
        }

        Exception? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(_qrCodeContent);
                QrCopyButton.Content = "已复制";
                QrCopyButton.IsEnabled = false;
                await Task.Delay(1200);
                if (!IsClosedOrClosing())
                {
                    QrCopyButton.Content = "复制";
                    QrCopyButton.IsEnabled = true;
                }
                return;
            }
            catch (Exception error)
            {
                lastError = error;
                await Task.Delay(80);
            }
        }

        DiagnosticLog.Write($"复制二维码内容失败：{lastError}");
        MessageBox.Show(
            "复制失败，剪贴板正被占用，请稍后重试。",
            "即用",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private bool IsClosedOrClosing()
    {
        return !IsLoaded || !IsVisible;
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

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
            MessageBox.Show("钉图失败，请重试。", "即用", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetProcessing(false);
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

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
            MessageBox.Show("复制失败，剪贴板正被占用，请稍后重试。", "即用", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetProcessing(false);
        }
    }

    private void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isTextEditing)
        {
            FinishTextEditing();
        }

        if (_isArrowPolylineCreating)
        {
            FinishArrowPolylineCreation(includePreview: true);
        }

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
            FileName = $"即用截图_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png"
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
            MessageBox.Show($"截图保存失败：{error.Message}", "即用", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetProcessing(false);
        }
    }

    private void SetProcessing(bool isProcessing)
    {
        _isProcessing = isProcessing;
        TranslateButton.IsEnabled = !isProcessing
            && _hasConfirmedSelection
            && _imageTranslationService.HasCredentials;
        PinButton.IsEnabled = !isProcessing;
        CopyButton.IsEnabled = !isProcessing;
        DownloadButton.IsEnabled = !isProcessing;
        CloseButton.IsEnabled = !isProcessing;
        MoveButton.IsEnabled = !isProcessing;
        RectangleButton.IsEnabled = !isProcessing;
        EllipseButton.IsEnabled = !isProcessing;
        ArrowButton.IsEnabled = !isProcessing;
        TextButton.IsEnabled = !isProcessing;
        MosaicButton.IsEnabled = !isProcessing;
        BrushButton.IsEnabled = !isProcessing;
        WatermarkButton.IsEnabled = !isProcessing;
        UpdateHistoryButtons();
        Cursor = isProcessing ? Cursors.Wait : Cursors.Cross;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CaptureSurface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isArrowPolylineCreating)
        {
            CancelLastArrowPolylineSegment();
            e.Handled = true;
            return;
        }

        Close();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SizePopup.IsOpen = false;
            Close();
            return;
        }

        if (_enableAutoElementDetection
            && !_hasConfirmedSelection
            && _fixedPixelSize is null
            && e.Key == Key.Tab)
        {
            _isAutoSelectionFullscreen = !_isAutoSelectionFullscreen;
            ApplyAutomaticSelectionPreview();
            DiagnosticLog.Write(_isAutoSelectionFullscreen
                ? "自动选区已切换为当前屏幕全屏。"
                : "自动选区已恢复窗口层级候选。");
            e.Handled = true;
            return;
        }

        if (!_hasConfirmedSelection && MagnifierPanel.Visibility == Visibility.Visible)
        {
            if (e.Key is Key.LeftShift or Key.RightShift)
            {
                if (!e.IsRepeat)
                {
                    _magnifierUsesRgb = !_magnifierUsesRgb;
                    UpdateMagnifierColorText();
                }
                e.Handled = true;
                return;
            }

            if (e.Key == Key.C)
            {
                e.Handled = true;
                CopyMagnifierColorValue();
                return;
            }
        }

        if (_isTextEditing)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
                && e.Key == Key.Enter)
            {
                e.Handled = true;
                FinishTextEditing();
            }
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Z)
        {
            e.Handled = true;
            UndoRectangleAction();
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Y)
        {
            e.Handled = true;
            RedoRectangleAction();
            return;
        }

        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            DeleteSelectedRectangle();
            return;
        }

        if (e.Key == Key.Enter && _isArrowPolylineCreating)
        {
            e.Handled = true;
            FinishArrowPolylineCreation(includePreview: true);
            return;
        }

    }

    private void UpdateMagnifier(System.Windows.Point point)
    {
        if (_hasConfirmedSelection || _isProcessing || ActualWidth <= 0 || ActualHeight <= 0)
        {
            MagnifierPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var scaleX = _captureBgra32.PixelWidth / Math.Max(1, ActualWidth);
        var scaleY = _captureBgra32.PixelHeight / Math.Max(1, ActualHeight);
        var pixelX = Math.Clamp((int)Math.Floor(point.X * scaleX), 0, _captureBgra32.PixelWidth - 1);
        var pixelY = Math.Clamp((int)Math.Floor(point.Y * scaleY), 0, _captureBgra32.PixelHeight - 1);

        var previewPixels = CreateMagnifierPreview(pixelX, pixelY);
        var preview = BitmapSource.Create(
            MagnifierSampleWidth,
            MagnifierSampleHeight,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            previewPixels,
            MagnifierSampleWidth * 4);
        preview.Freeze();
        MagnifierImage.Source = preview;

        var centerOffset = ((MagnifierSampleHeight / 2) * MagnifierSampleWidth
            + MagnifierSampleWidth / 2) * 4;
        _magnifierColor = Color.FromRgb(
            previewPixels[centerOffset + 2],
            previewPixels[centerOffset + 1],
            previewPixels[centerOffset]);
        var sampledBrush = new SolidColorBrush(_magnifierColor);
        sampledBrush.Freeze();
        MagnifierColorSwatch.Background = sampledBrush;
        MagnifierSampleStrip.Background = sampledBrush;
        MagnifierCoordinateText.Text = $"{_capture.PixelBounds.Left + pixelX}, {_capture.PixelBounds.Top + pixelY}";
        UpdateMagnifierColorText();
        PositionMagnifier(point);
        MagnifierPanel.Visibility = Visibility.Visible;
    }

    private void QueuePointerPreviewUpdate(
        System.Windows.Point point,
        bool updateAutomaticSelection = false)
    {
        _queuedPointerPreviewPoint = point;
        _queuedAutomaticSelectionUpdate |= updateAutomaticSelection;
        if (_isPointerPreviewUpdateQueued)
        {
            return;
        }

        // 鼠标事件可能远高于屏幕刷新率。放大镜创建位图、自动选区查询窗口层级均只需
        // 每个渲染帧执行一次，合并同一帧内的事件可消除快速移动时的卡顿与无效分配。
        _isPointerPreviewUpdateQueued = true;
        CompositionTarget.Rendering += ApplyQueuedPointerPreviewUpdate;
    }

    private void ApplyQueuedPointerPreviewUpdate(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= ApplyQueuedPointerPreviewUpdate;
        _isPointerPreviewUpdateQueued = false;

        var point = _queuedPointerPreviewPoint;
        var updateAutomaticSelection = _queuedAutomaticSelectionUpdate;
        _queuedAutomaticSelectionUpdate = false;
        if (!IsLoaded)
        {
            return;
        }

        UpdateMagnifier(point);
        if (updateAutomaticSelection)
        {
            UpdateAutomaticSelection(point);
        }
    }

    private byte[] CreateMagnifierPreview(int pixelX, int pixelY)
    {
        var desiredLeft = pixelX - MagnifierSampleWidth / 2;
        var desiredTop = pixelY - MagnifierSampleHeight / 2;
        var sourceLeft = Math.Max(0, desiredLeft);
        var sourceTop = Math.Max(0, desiredTop);
        var sourceRight = Math.Min(_captureBgra32.PixelWidth, desiredLeft + MagnifierSampleWidth);
        var sourceBottom = Math.Min(_captureBgra32.PixelHeight, desiredTop + MagnifierSampleHeight);
        var sourceWidth = Math.Max(0, sourceRight - sourceLeft);
        var sourceHeight = Math.Max(0, sourceBottom - sourceTop);
        var previewStride = MagnifierSampleWidth * 4;
        var previewPixels = new byte[previewStride * MagnifierSampleHeight];

        if (sourceWidth == 0 || sourceHeight == 0)
        {
            return previewPixels;
        }

        var sourceStride = sourceWidth * 4;
        var sourcePixels = new byte[sourceStride * sourceHeight];
        _captureBgra32.CopyPixels(
            new Int32Rect(sourceLeft, sourceTop, sourceWidth, sourceHeight),
            sourcePixels,
            sourceStride,
            0);
        var destinationX = sourceLeft - desiredLeft;
        var destinationY = sourceTop - desiredTop;
        for (var row = 0; row < sourceHeight; row++)
        {
            Buffer.BlockCopy(
                sourcePixels,
                row * sourceStride,
                previewPixels,
                (destinationY + row) * previewStride + destinationX * 4,
                sourceStride);
        }

        return previewPixels;
    }

    private void PositionMagnifier(System.Windows.Point point)
    {
        var left = point.X + MagnifierPointerOffset;
        var top = point.Y + MagnifierPointerOffset;
        if (left + MagnifierPanelWidth > ActualWidth - 12)
        {
            left = point.X - MagnifierPointerOffset - MagnifierPanelWidth;
        }
        if (top + MagnifierPanelHeight > ActualHeight - 12)
        {
            top = point.Y - MagnifierPointerOffset - MagnifierPanelHeight;
        }

        Canvas.SetLeft(MagnifierPanel, Math.Clamp(left, 12, Math.Max(12, ActualWidth - MagnifierPanelWidth - 12)));
        Canvas.SetTop(MagnifierPanel, Math.Clamp(top, 12, Math.Max(12, ActualHeight - MagnifierPanelHeight - 12)));
    }

    private void UpdateMagnifierColorText()
    {
        MagnifierColorText.Text = GetMagnifierColorValue();
    }

    private string GetMagnifierColorValue()
    {
        return _magnifierUsesRgb
            ? $"RGB({_magnifierColor.R}, {_magnifierColor.G}, {_magnifierColor.B})"
            : $"#{_magnifierColor.R:X2}{_magnifierColor.G:X2}{_magnifierColor.B:X2}";
    }

    private void CopyMagnifierColorValue()
    {
        try
        {
            Clipboard.SetText(GetMagnifierColorValue());
            MagnifierHintText.Text = "色值已复制\n按 Shift 切换 RGB / HEX";
            _ = RestoreMagnifierHintAsync();
        }
        catch (Exception error)
        {
            MagnifierHintText.Text = "复制失败，请稍后重试\n按 Shift 切换 RGB / HEX";
            DiagnosticLog.Write($"复制放大镜色值失败：{error}");
        }
    }

    private async Task RestoreMagnifierHintAsync()
    {
        await Task.Delay(1000);
        if (MagnifierPanel.Visibility == Visibility.Visible)
        {
            MagnifierHintText.Text = "按 C 复制色值\n按 Shift 切换 RGB / HEX";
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

    private static bool ChangesLeft(RectangleInteraction interaction)
    {
        return interaction is RectangleInteraction.Left
            or RectangleInteraction.TopLeft
            or RectangleInteraction.BottomLeft;
    }

    private static bool ChangesRight(RectangleInteraction interaction)
    {
        return interaction is RectangleInteraction.Right
            or RectangleInteraction.TopRight
            or RectangleInteraction.BottomRight;
    }

    private static bool ChangesTop(RectangleInteraction interaction)
    {
        return interaction is RectangleInteraction.Top
            or RectangleInteraction.TopLeft
            or RectangleInteraction.TopRight;
    }

    private static bool ChangesBottom(RectangleInteraction interaction)
    {
        return interaction is RectangleInteraction.Bottom
            or RectangleInteraction.BottomLeft
            or RectangleInteraction.BottomRight;
    }

    private enum AnnotationTool
    {
        None,
        Move,
        Rectangle,
        Ellipse,
        Arrow,
        Text,
        Mosaic,
        Brush
    }

    private enum MosaicKind
    {
        Pixel,
        Blur
    }

    private enum ArrowHeadStyle
    {
        Single,
        Double,
        Line
    }

    private enum RectangleInteraction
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
        BottomRight,
        ArrowStart,
        ArrowEnd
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

    private sealed record RectangleAnnotationState(
        Guid Id,
        Rect Bounds,
        double StrokeWidth,
        Color StrokeColor,
        Color FillColor,
        double FillTransparency,
        System.Windows.Point Start,
        System.Windows.Point End,
        System.Windows.Point[] Points,
        ArrowHeadStyle ArrowHeadStyle,
        AnnotationTool Tool,
        string Text,
        double FontSize,
        MosaicKind MosaicKind,
        double MosaicSize);

    private sealed record RectangleAnnotationStyle(
        double StrokeWidth,
        Color StrokeColor,
        Color FillColor,
        double FillTransparency);

    private sealed record ArrowAnnotationStyle(
        double StrokeWidth,
        Color Color,
        ArrowHeadStyle HeadStyle);

    private sealed record TextAnnotationStyle(
        double FontSize,
        Color TextColor,
        Color FillColor,
        double FillTransparency);

    private sealed record BrushAnnotationStyle(
        double Size,
        Color Color);

    private sealed record QrImageVariant(
        byte[] Pixels,
        int Width,
        int Height,
        bool TryPureBarcode);
}
