using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Jiyong.Spike.Models;
using Jiyong.Spike.Services;
using Forms = System.Windows.Forms;

namespace Jiyong.Spike;

public partial class MainWindow : Window
{
    private const string CtrlModifier = "Ctrl";
    private const string CtrlShiftModifier = "Ctrl+Shift";
    private const string AltModifier = "Alt";
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int EffectiveDpi = 0;

    private static readonly HashSet<string> SupportedBindingKeys =
    [
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=",
        "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P",
        "A", "S", "D", "F", "G", "H", "J", "K", "L",
        "Z", "X", "C", "V", "B", "N", "M"
    ];

    private IpadInputService? _ipadInput;
    private bool _exiting;
    private StickyNoteStore? _stickyNotes;
    private Task<StickyNoteStore>? _stickyNoteLoad;
    private bool _creatingStickyNote;
    private bool _openingStickyNoteHistory;
    private StickyNoteHistoryWindow? _stickyNoteHistory;
    private readonly Dictionary<Guid, StickyNoteWindow> _openStickyNotes = new();
    private readonly VolcengineImageTranslationService _imageTranslationService = new();
    private readonly SettingsService _settingsService = new();
    private readonly EverythingSearchService _everythingSearchService = new();
    private readonly AppSettings _settings;
    private readonly bool _diagnosticsMode;
    private readonly DispatcherTimer _outsideClickMonitor;
    private HotkeyService? _hotkeyService;
    private readonly ClipboardHistoryStore _clipboardHistory = new();
    private ClipboardHistoryMonitor? _clipboardMonitor;
    private ClipboardHistoryWindow? _clipboardWindow;
    private Forms.ToolStripItem? _clipboardMenu;
    private Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _ownedTrayIcon;
    private HwndSource? _traySource;
    private readonly DispatcherTimer _trayRefresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private SettingsWindow? _settingsWindow;
    private bool _allowClose;
    private bool _isSelectingScreenshot;
    private bool _isBindingPopupOpen;
    private bool _isEditingBinding;
    private string? _selectedBindingKey;
    private string _selectedFunctionId = FunctionIds.Screenshot;
    private string _selectedColorTheme = BindingColorThemes.Violet;
    private bool _folderPickerOpenedForCurrentPopup;
    private DateTime _suppressAutoHideUntilUtc;
    private CancellationTokenSource? _searchCancellation;
    private bool _isEverythingMode;
    private int? _lastSearchResultCount;

    public MainWindow(bool diagnosticsMode = false)
    {
        InitializeComponent();
        _diagnosticsMode = diagnosticsMode;
        _outsideClickMonitor = new DispatcherTimer(
            TimeSpan.FromMilliseconds(80),
            DispatcherPriority.Background,
            OutsideClickMonitor_Tick,
            Dispatcher)
        {
            IsEnabled = false
        };
        if (_diagnosticsMode)
        {
            ShowInTaskbar = true;
        }
        DiagnosticLog.Write($"主窗口构造，诊断模式：{_diagnosticsMode}");
        _settings = _settingsService.Load();
        var settingsMigrated = _settings.SchemaVersion < 3;
        _settings.SchemaVersion = 3;
        _settings.General ??= new GeneralSettings();
        _settings.Screenshot ??= new ScreenshotSettings();
        _settings.Everything ??= new EverythingSettings();
        if (settingsMigrated)
        {
            _settingsService.Save(_settings);
            DiagnosticLog.Write("本地配置已迁移至 SchemaVersion 3。");
        }
        if (_settings.General.HideWindowAfterStartup && !_diagnosticsMode)
        {
            Opacity = 0;
        }
        ApplyLauncherBindings();
        ApplySettingsToForm();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Deactivated += MainWindow_Deactivated;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        DiagnosticLog.Write("主窗口 SourceInitialized。");
        CenterPanelOnCursorScreen();
        _hotkeyService = new HotkeyService(this);
        _hotkeyService.HotkeyPressed += HotkeyService_HotkeyPressed;
        RegisterConfiguredHotkeys();
        CreateTrayIcon();
        _clipboardMonitor = new ClipboardHistoryMonitor(this, _clipboardHistory,
            () => !_exiting && !_isSelectingScreenshot && _ipadInput?.Controller?.Router.IsRemote != true,
            ShowClipboardHistory);
        ApplyClipboardHistorySettings();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        DiagnosticLog.Write("主窗口 Loaded。");
        _ = WarmStickyNotesAsync();
        if (_settings.General.HideWindowAfterStartup && !_diagnosticsMode)
        {
            Hide();
            Opacity = 1;
            DiagnosticLog.Write("已根据设置在启动后隐藏主窗口，等待快捷键唤醒。");
            return;
        }

        ShowPanel();
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        DiagnosticLog.Write($"主窗口 Deactivated，诊断模式：{_diagnosticsMode}，截图中：{_isSelectingScreenshot}。");
        if (_isSelectingScreenshot
            || DateTime.UtcNow < _suppressAutoHideUntilUtc)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            () =>
            {
                var hasOpenPopup = UnboundBindingPopup.IsOpen
                    || ToolSettingsPopup.IsOpen
                    || FolderSettingsPopup.IsOpen
                    || BoundBindingPopup.IsOpen;
                if (IsActive || _isSelectingScreenshot || hasOpenPopup)
                {
                    return;
                }

                _hotkeyService?.UnregisterPanelKeys();
                Hide();
                DiagnosticLog.Write("主窗口因失焦隐藏。");
            },
            DispatcherPriority.Background);
    }

    private void OutsideClickMonitor_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible
            || _isSelectingScreenshot
            || DateTime.UtcNow < _suppressAutoHideUntilUtc)
        {
            return;
        }

        var hasOpenPopup = UnboundBindingPopup.IsOpen
            || ToolSettingsPopup.IsOpen
            || FolderSettingsPopup.IsOpen
            || BoundBindingPopup.IsOpen;
        if (hasOpenPopup)
        {
            return;
        }

        var windowHandle = new WindowInteropHelper(this).Handle;
        var foregroundWindow = GetForegroundWindow();
        if (windowHandle == IntPtr.Zero
            || foregroundWindow == IntPtr.Zero
            || foregroundWindow == windowHandle)
        {
            return;
        }

        _hotkeyService?.UnregisterPanelKeys();
        _outsideClickMonitor.Stop();
        Hide();
        DiagnosticLog.Write(
            $"主窗口因外部窗口获得焦点隐藏，前台窗口句柄：{foregroundWindow}。");
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            CloseBindingPopups();
            _hotkeyService?.UnregisterPanelKeys();
            Hide();
            return;
        }

        _clipboardMonitor?.Dispose();
        _clipboardWindow?.Close();
        _hotkeyService?.Dispose();
        Microsoft.Win32.SystemEvents.SessionSwitch -= TraySessionChanged;
        _traySource?.RemoveHook(TrayWindowMessage);
        _trayRefresh.Stop();
        _trayRefresh.Tick -= RefreshTrayIcon;
        _trayIcon?.Dispose();
        _ownedTrayIcon?.Dispose();
        DiagnosticLog.Flush();
    }

    private void HotkeyService_HotkeyPressed(object? sender, int hotkeyId)
    {
        Dispatcher.InvokeAsync(async () =>
        {
            if (_hotkeyService?.TryGetBinding(hotkeyId, out var binding) == true)
            {
                await ExecuteBindingAsync(binding);
                return;
            }

            if (hotkeyId == HotkeyService.OpenPanelId)
            {
                if (IsVisible)
                {
                    CloseBindingPopups();
                    _hotkeyService?.UnregisterPanelKeys();
                    _outsideClickMonitor.Stop();
                    Hide();
                    DiagnosticLog.Write("重复触发面板快捷键，面板已隐藏。");
                }
                else
                {
                    ShowPanel();
                }
            }
        });
    }

    private void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开即用", null, (_, _) => Dispatcher.Invoke(ShowPanel));
        menu.Items.Add("区域截图", null, (_, _) => Dispatcher.InvokeAsync(() => BeginScreenshotAsync()));
        menu.Items.Add("截图翻译", null, (_, _) => Dispatcher.InvokeAsync(() => BeginScreenshotAsync(translate: true)));
        menu.Items.Add("新建便签", null, (_, _) => Dispatcher.InvokeAsync(CreateStickyNoteAsync));
        menu.Items.Add("便签历史", null, (_, _) => Dispatcher.InvokeAsync(ShowStickyNoteHistoryAsync));
        _clipboardMenu = menu.Items.Add("剪贴板历史", null, (_, _) => Dispatcher.Invoke(() => ShowClipboardHistory(GetForegroundWindow())));
        menu.Items.Add("钉住剪贴板", null, (_, _) => Dispatcher.Invoke(PinClipboardContent));
        menu.Items.Add("回到桌面", null, (_, _) => Dispatcher.InvokeAsync(ShowDesktopAsync));
        menu.Items.Add("iPad 键鼠", null, (_, _) => Dispatcher.Invoke(() => OpenSettings(ipad: true)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.InvokeAsync(ExitApplicationAsync));

        _ownedTrayIcon = LoadBrandTrayIcon();
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "即用技术 Spike",
            Icon = _ownedTrayIcon ?? SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowPanel);
        _trayRefresh.Tick += RefreshTrayIcon;
        _traySource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _traySource?.AddHook(TrayWindowMessage);
        Microsoft.Win32.SystemEvents.SessionSwitch += TraySessionChanged;
    }

    private async Task<StickyNoteStore> GetStickyNotesAsync()
    {
        if (_stickyNotes is { } store) return store;
        var load = _stickyNoteLoad ??= Task.Run(() => new StickyNoteStore());
        try
        {
            return _stickyNotes = await load;
        }
        finally
        {
            if (ReferenceEquals(_stickyNoteLoad, load)) _stickyNoteLoad = null;
        }
    }

    private async Task WarmStickyNotesAsync()
    {
        try
        {
            await GetStickyNotesAsync();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"预加载便签失败：{error.GetType().Name}。");
        }
    }

    private async Task CreateStickyNoteAsync()
    {
        if (_exiting || _creatingStickyNote) return;
        if (_openStickyNotes.Count >= StickyNoteStore.DesktopLimit)
        {
            _trayIcon?.ShowBalloonTip(2000, "即用", $"桌面已有 {StickyNoteStore.DesktopLimit} 张便签，请先关闭一张。", Forms.ToolTipIcon.Info);
            return;
        }
        _creatingStickyNote = true;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            CloseBindingPopups();
            _hotkeyService?.UnregisterPanelKeys();
            if (IsVisible) Hide();
            var store = await GetStickyNotesAsync();
            if (_exiting) return;
            var limit = _settings.StickyNoteLimit;
            var note = new StickyNote(Guid.NewGuid(), DateTimeOffset.UtcNow);
            if (!ShowStickyNote(note, 0)) return;
            DiagnosticLog.Write($"新建便签窗口已打开，用时 {timer.ElapsedMilliseconds} ms。");
            var window = _openStickyNotes[note.Id];
            var creation = Task.Run(() => store.Create(limit, note));
            window.TrackCreation(creation);
            Guid[] evicted;
            try { evicted = await creation; }
            catch
            {
                window.CreationFailed(limit);
                throw;
            }
            foreach (var id in evicted) CloseRemovedStickyNote(id);
            window.FinishCreation(evicted.Length);
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"新建便签失败：{error.GetType().Name}。");
            _trayIcon?.ShowBalloonTip(2000, "即用", "无法新建便签，请检查本地存储。", Forms.ToolTipIcon.Warning);
        }
        finally
        {
            _creatingStickyNote = false;
        }
    }

    private async void StickyNoteHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        CloseBindingPopups();
        _hotkeyService?.UnregisterPanelKeys();
        if (IsVisible) Hide();
        await ShowStickyNoteHistoryAsync();
    }

    private async Task ShowStickyNoteHistoryAsync()
    {
        if (_stickyNoteHistory is not null)
        {
            _stickyNoteHistory.Activate();
            return;
        }

        if (_exiting || _openingStickyNoteHistory) return;
        _openingStickyNoteHistory = true;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var store = await GetStickyNotesAsync();
            if (_exiting) return;
            var history = new StickyNoteHistoryWindow(store,
                id => !_openStickyNotes.TryGetValue(id, out var window) || window.FlushChanges(),
                note =>
                {
                    if (_openStickyNotes.TryGetValue(note.Id, out var window)) window.ApplySavedNote(note);
                },
                note => ShowStickyNote(note, 0, activate: true),
                CloseRemovedStickyNote);
            _stickyNoteHistory = history;
            history.Closed += (_, _) => _stickyNoteHistory = null;
            MoveWindowToCursorScreen(history);
            history.Show();
            DiagnosticLog.Write($"便签历史窗口已打开，用时 {timer.ElapsedMilliseconds} ms。");
        }
        catch (Exception error)
        {
            _stickyNoteHistory = null;
            DiagnosticLog.Write($"打开便签历史失败：{error.GetType().Name}。");
            _trayIcon?.ShowBalloonTip(2000, "即用", "无法打开便签历史。", Forms.ToolTipIcon.Warning);
        }
        finally
        {
            _openingStickyNoteHistory = false;
        }
    }

    private void CloseRemovedStickyNote(Guid id)
    {
        if (_openStickyNotes.TryGetValue(id, out var window)) window.CloseEvicted();
    }

    private bool ShowStickyNote(StickyNote note, int evictedCount, bool activate = false)
    {
        if (_openStickyNotes.TryGetValue(note.Id, out var existing))
        {
            existing.Activate();
            return true;
        }
        var capacity = StickyNoteStore.DesktopLimit - (activate && _creatingStickyNote ? 1 : 0);
        if (_openStickyNotes.Count >= capacity) return false;

        var window = new StickyNoteWindow(_stickyNotes!, note, ShowStickyNoteHistoryAsync, evictedCount);
        MoveWindowToCursorScreen(window, (_openStickyNotes.Count % 5) * 22);
        _openStickyNotes.Add(note.Id, window);
        window.Closed += (_, _) => _openStickyNotes.Remove(note.Id);
        try
        {
            window.Show();
            if (activate) window.Activate();
            return true;
        }
        catch
        {
            _openStickyNotes.Remove(note.Id);
            throw;
        }
    }

    private void TraySessionChanged(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
            Dispatcher.InvokeAsync(ScheduleTrayRefresh);
    }

    private IntPtr TrayWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int displayChanged = 0x007E, dpiChanged = 0x02E0, settingsChanged = 0x001A;
        const int powerBroadcast = 0x0218, resumeAutomatic = 18, resumeSuspend = 7;
        if (message is displayChanged or dpiChanged or settingsChanged
            || (_taskbarCreated != 0 && message == _taskbarCreated)
            || (message == powerBroadcast && wParam.ToInt32() is resumeAutomatic or resumeSuspend))
            ScheduleTrayRefresh();
        return IntPtr.Zero;
    }

    private void ScheduleTrayRefresh()
    {
        if (_exiting) return;
        // Explorer can send several notifications while rebuilding the taskbar.
        _trayRefresh.Stop();
        _trayRefresh.Start();
    }

    private void RefreshTrayIcon(object? sender, EventArgs e)
    {
        _trayRefresh.Stop();
        if (_exiting || _trayIcon is null || LoadBrandTrayIcon() is not { } next) return;
        var previous = _ownedTrayIcon;
        _trayIcon.Icon = next;
        _ownedTrayIcon = next;
        previous?.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? title);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    private static System.Drawing.Icon? LoadBrandTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/Brand/jiyong-logo-256.png"));
            if (resource is null)
            {
                return null;
            }

            var taskbar = FindWindow("Shell_TrayWnd", null);
            uint dpi = taskbar == IntPtr.Zero ? 0 : GetDpiForWindow(taskbar);
            if (dpi == 0) dpi = GetDpiForSystem();
            const int smallIconWidth = 49;
            var size = GetSystemMetricsForDpi(smallIconWidth, dpi);
            if (size <= 0) size = 16;
            using var stream = resource.Stream;
            using var source = new Bitmap(stream);
            var visibleBounds = GetVisibleBounds(source);
            using var trayBitmap = new Bitmap(
                size,
                size,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(trayBitmap))
            {
                graphics.Clear(System.Drawing.Color.Transparent);
                graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                graphics.DrawImage(
                    source,
                    new System.Drawing.Rectangle(0, 0, size, size),
                    visibleBounds,
                    GraphicsUnit.Pixel);
            }

            var iconHandle = trayBitmap.GetHicon();
            try
            {
                using var icon = System.Drawing.Icon.FromHandle(iconHandle);
                return (System.Drawing.Icon)icon.Clone();
            }
            finally
            {
                DestroyIcon(iconHandle);
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"加载即用品牌托盘图标失败：{error.Message}");
            return null;
        }
    }

    private static System.Drawing.Rectangle GetVisibleBounds(Bitmap bitmap)
    {
        var minimumX = bitmap.Width;
        var minimumY = bitmap.Height;
        var maximumX = -1;
        var maximumY = -1;

        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).A <= 8)
                {
                    continue;
                }

                minimumX = Math.Min(minimumX, x);
                minimumY = Math.Min(minimumY, y);
                maximumX = Math.Max(maximumX, x);
                maximumY = Math.Max(maximumY, y);
            }
        }

        return maximumX >= minimumX && maximumY >= minimumY
            ? System.Drawing.Rectangle.FromLTRB(minimumX, minimumY, maximumX + 1, maximumY + 1)
            : new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
    }

    private void ShowPanel()
    {
        DiagnosticLog.Write($"ShowPanel，当前可见：{IsVisible}。");
        _suppressAutoHideUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
        CenterPanelOnCursorScreen();
        if (!IsVisible)
        {
            Show();
        }

        WindowState = WindowState.Normal;
        Topmost = true;
        Activate();
        Topmost = false;
        Topmost = true;
        Focus();
        _outsideClickMonitor.Start();
        var bindings = GetFunctionBindings();
        var panelKeyErrors = _isEverythingMode
            ? []
            : _hotkeyService?.RegisterPanelKeys(bindings) ?? [];
        if (panelKeyErrors.Count > 0)
        {
            StatusText.Text = "面板单键注册失败：" + string.Join("；", panelKeyErrors);
            DiagnosticLog.Write(StatusText.Text);
        }
        else
        {
            DiagnosticLog.Write(
                $"面板单键 {string.Join(" / ", bindings.Select(binding => binding.Key))} 注册成功。");
        }
        Dispatcher.BeginInvoke(
            () =>
            {
                if (_isEverythingMode)
                {
                    EverythingSearchTextBox.Focus();
                }
                else
                {
                    Keyboard.Focus(RootGrid);
                }
            },
            DispatcherPriority.Input);
    }

    private void CenterPanelOnCursorScreen() => MoveWindowToCursorScreen(this);

    private static void MoveWindowToCursorScreen(Window window, int offset = 0)
    {
        try
        {
            var cursor = Forms.Cursor.Position;
            var monitor = MonitorFromPoint(
                new NativePoint(cursor.X, cursor.Y),
                MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero)
            {
                DiagnosticLog.Write("无法取得鼠标所在显示器，保留当前面板位置。");
                return;
            }

            var monitorInfo = new MonitorInfo
            {
                Size = (uint)Marshal.SizeOf<MonitorInfo>()
            };
            if (!GetMonitorInfo(monitor, ref monitorInfo))
            {
                DiagnosticLog.Write("无法取得鼠标所在显示器工作区，保留当前面板位置。");
                return;
            }

            var dpiX = 96u;
            var dpiY = 96u;
            try
            {
                if (GetDpiForMonitor(monitor, EffectiveDpi, out var monitorDpiX, out var monitorDpiY) == 0)
                {
                    dpiX = monitorDpiX;
                    dpiY = monitorDpiY;
                }
            }
            catch (DllNotFoundException)
            {
                DiagnosticLog.Write("当前系统不支持按显示器读取 DPI，使用 96 DPI 定位面板。");
            }
            catch (EntryPointNotFoundException)
            {
                DiagnosticLog.Write("当前系统缺少显示器 DPI 接口，使用 96 DPI 定位面板。");
            }

            var panelWidth = Math.Max(1, (int)Math.Round(window.Width * dpiX / 96d));
            var panelHeight = Math.Max(1, (int)Math.Round(window.Height * dpiY / 96d));
            var workArea = monitorInfo.WorkArea;
            var left = workArea.Left + Math.Max(0, (workArea.Right - workArea.Left - panelWidth) / 2);
            var top = workArea.Top + Math.Max(0, (workArea.Bottom - workArea.Top - panelHeight) / 2);
            left = Math.Min(left + offset, Math.Max(workArea.Left, workArea.Right - panelWidth));
            top = Math.Min(top + offset, Math.Max(workArea.Top, workArea.Bottom - panelHeight));
            var handle = new WindowInteropHelper(window).EnsureHandle();

            if (!SetWindowPos(
                    handle,
                    IntPtr.Zero,
                    left,
                    top,
                    panelWidth,
                    panelHeight,
                    SwpNoZOrder | SwpNoActivate))
            {
                DiagnosticLog.Write("将面板移动到鼠标所在显示器中心失败，保留当前面板位置。");
                return;
            }

            DiagnosticLog.Write(
                $"面板已定位到鼠标所在显示器中心：鼠标 {cursor.X},{cursor.Y}，"
                + $"工作区 {workArea.Left},{workArea.Top},{workArea.Right - workArea.Left}×{workArea.Bottom - workArea.Top}，"
                + $"面板 {left},{top},{panelWidth}×{panelHeight}，DPI {dpiX}×{dpiY}。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"按鼠标所在显示器居中面板失败，保留当前面板位置：{error.Message}");
        }
    }

    private async Task BeginScreenshotAsync(bool translate = false)
    {
        if (_isSelectingScreenshot)
        {
            return;
        }

        if (translate && !_imageTranslationService.HasCredentials)
        {
            OpenSettings(screenshot: true);
            return;
        }

        _isSelectingScreenshot = true;
        _hotkeyService?.UnregisterPanelKeys();
        Hide();
        var translationStage = "capture";

        try
        {
            // 等待面板从桌面合成结果中移除，避免被 SnipLite 截入背景。
            await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Render);
            FlushDesktopComposition();
            var image = await SnipLiteCaptureService.CaptureImageAsync(translateOnConfirm: translate);
            if (image is null)
            {
                return;
            }

            translate = true;
            if (!_imageTranslationService.HasCredentials)
            {
                OpenSettings(screenshot: true);
                return;
            }

            _trayIcon?.ShowBalloonTip(1200, "即用", "正在翻译截图…", Forms.ToolTipIcon.Info);
            var targetLanguage = VolcengineImageTranslationClient.NormalizeTarget(_settings.Screenshot.TranslationTargetLanguage);
            translationStage = "translate";
            // Keep access to the captured WPF frame on its original dispatcher.
            // The asynchronous HTTP request yields the UI thread while waiting for the service.
            var result = await _imageTranslationService.TranslateAsync(image, targetLanguage, CancellationToken.None);
            translationStage = "display";
            var window = new ScreenshotTranslationWindow(result, _diagnosticsMode);
            window.Show();
            window.Activate();
        }
        catch (VolcengineImageTranslationException error)
        {
            DiagnosticLog.Write($"截图翻译失败，阶段：{translationStage}，错误码：{error.ErrorCode}。");
            ShowError(error.Message);
        }
        catch (Exception error) when (translate)
        {
            VolcengineImageTranslationService.LogStageFailure(translationStage, error);
            ShowError($"截图翻译失败（{translationStage} / {error.GetType().Name}）。请重试或查看诊断日志。");
        }
        catch (Exception error)
        {
            ShowError($"无法开始或完成截图：{error.Message}");
        }
        finally
        {
            _isSelectingScreenshot = false;
        }
    }

    private static void FlushDesktopComposition()
    {
        try
        {
            _ = DwmFlush();
        }
        catch (DllNotFoundException)
        {
            // 非 DWM 环境下继续截图，WPF 的 Render 调度已完成基础隐藏刷新。
        }
        catch (EntryPointNotFoundException)
        {
            // 兼容缺少 DwmFlush 的旧系统环境。
        }
    }

    private void ApplyClipboardHistorySettings(bool takeCapacity = false)
    {
        if (_clipboardMenu is not null) _clipboardMenu.Enabled = _settings.ClipboardHistoryEnabled;
        if (_clipboardMonitor?.Configure(_settings.ClipboardHistoryEnabled,
                Math.Clamp(_settings.ClipboardHistoryCapacityMb, 1, ClipboardHistoryStore.MaximumCapacityMb)) == false)
        {
            DiagnosticLog.Write("无法注册剪贴板监听或 Win+V，系统快捷键或剪贴板捕获可能不可用。");
            _trayIcon?.ShowBalloonTip(2000, "即用", "剪贴板监听或 Win+V 注册失败，请查看诊断日志。", Forms.ToolTipIcon.Warning);
        }
        if (!_settings.ClipboardHistoryEnabled) _clipboardWindow?.Hide();
        if (_settings.ClipboardHistoryEnabled || takeCapacity) _ = TrimClipboardHistoryAsync();
    }

    private async Task TrimClipboardHistoryAsync()
    {
        try { await _clipboardHistory.ApplyCapacityAsync(_settings.ClipboardHistoryCapacityMb); }
        catch (Exception error) { DiagnosticLog.Write($"整理剪贴板历史失败：{error.GetType().Name}。"); }
    }

    private void ShowClipboardHistory(IntPtr target)
    {
        if (!_settings.ClipboardHistoryEnabled || _exiting) return;
        var timer = Stopwatch.StartNew();
        _clipboardWindow ??= new ClipboardHistoryWindow(_clipboardHistory, PasteClipboardEntryAsync);
        if (!_clipboardWindow.IsVisible) MoveWindowToCursorScreen(_clipboardWindow);
        _clipboardWindow.Open(target);
        if (_clipboardWindow.IsVisible) DiagnosticLog.Write($"剪贴板窗口打开 {timer.ElapsedMilliseconds} ms。");
    }

    private async Task PasteClipboardEntryAsync(ClipboardHistoryStore.Entry entry, IntPtr target)
    {
        var data = new System.Windows.DataObject();
        MemoryStream? payload = null;
        if (!entry.IsImage)
        {
            data.SetText(await Task.Run(entry.ReadText));
        }
        else
        {
            var image = await _clipboardHistory.ReadImageAsync(entry);
            payload = await Task.Run(() =>
            {
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                var stream = new MemoryStream();
                encoder.Save(stream);
                stream.Position = 0;
                return stream;
            });
            data.SetImage(image);
        }

        using (payload)
        {
            if (payload is not null) data.SetData("PNG", payload, false);
            for (int attempt = 0; ; attempt++)
            {
                if (_clipboardWindow?.IsVisible != true || !_settings.ClipboardHistoryEnabled) return;
                try
                {
                    if (payload is not null) payload.Position = 0;
                    Clipboard.SetDataObject(data, true);
                    break;
                }
                catch (ExternalException error) when (error.HResult == unchecked((int)0x800401D0) && attempt < 2)
                {
                    DiagnosticLog.Write($"剪贴板占用，重试写入 {attempt + 1}。");
                    await Task.Delay(50 * (attempt + 1));
                }
            }
        }

        var sequence = ClipboardHistoryMonitor.GetClipboardSequenceNumber();
        _clipboardMonitor?.IgnoreCurrentClipboard();
        var active = _clipboardWindow?.IsActive == true;
        _clipboardWindow?.Hide();
        if (active && target != IntPtr.Zero && GetForegroundWindow() != target)
            SetForegroundWindow(target);

        // Wait for focus restoration. Only clipboard writes may be retried.
        for (int i = 0; active && target != IntPtr.Zero && i < 20 && GetForegroundWindow() != target; i++)
            await Task.Delay(15);

        bool CanPaste() => active && target != IntPtr.Zero && GetForegroundWindow() == target
            && ClipboardHistoryMonitor.GetClipboardSequenceNumber() == sequence;
        if (CanPaste() && await DesktopService.PasteAsync(CanPaste, target)) return;

        var replaced = ClipboardHistoryMonitor.GetClipboardSequenceNumber() != sequence;
        DiagnosticLog.Write($"自动粘贴未完成，目标前台={GetForegroundWindow() == target}，剪贴板变化={replaced}。");
        _trayIcon?.ShowBalloonTip(1800, "即用", replaced
            ? "剪贴板已被其他内容替换，请重新选择。"
            : "已复制，请回到目标窗口按 Ctrl+V。", Forms.ToolTipIcon.Info);
    }

    private void PinClipboardContent()
    {
        DiagnosticLog.Write("开始读取剪贴板并创建钉图窗口。");
        try
        {
            if (Clipboard.ContainsImage())
            {
                DiagnosticLog.Write("检测到剪贴板图片。");
                var image = Clipboard.GetImage();
                if (image is null)
                {
                    throw new InvalidOperationException("剪贴板图片读取失败。");
                }

                image.Freeze();
                var pinWindow = new PinWindow(image, _diagnosticsMode);
                pinWindow.Show();
                DiagnosticLog.Write($"图片钉图窗口已显示，尺寸：{image.PixelWidth}×{image.PixelHeight}。");
                return;
            }

            if (Clipboard.ContainsText())
            {
                DiagnosticLog.Write("检测到剪贴板文字。");
                var text = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new InvalidOperationException("剪贴板文字为空。");
                }

                var pinWindow = new PinWindow(text, _diagnosticsMode);
                pinWindow.Show();
                DiagnosticLog.Write($"文字钉图窗口已显示，字符数：{text.Length}。");
                return;
            }

            DiagnosticLog.Write("剪贴板中没有可钉住的图片或文字。");
            ShowError("剪贴板中没有可钉住的图片或文字。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"钉住剪贴板失败：{error}");
            ShowError($"钉住剪贴板失败：{error.Message}");
        }
    }

    private async Task ShowDesktopAsync()
    {
        DiagnosticLog.Write("开始执行回到桌面。");
        try
        {
            _hotkeyService?.UnregisterPanelKeys();
            Hide();
            await DesktopService.ShowDesktopAsync();
            DiagnosticLog.Write("回到桌面的键盘事件已发送。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"回到桌面失败：{error}");
            ShowError($"无法回到桌面：{error.Message}");
        }
    }

    private async Task ExecuteFunctionAsync(string functionId)
    {
        switch (functionId)
        {
            case FunctionIds.StickyNote:
                await CreateStickyNoteAsync();
                break;
            case FunctionIds.PinClipboard:
                _hotkeyService?.UnregisterPanelKeys();
                Hide();
                PinClipboardContent();
                break;
            case FunctionIds.ScreenshotTranslation:
                await BeginScreenshotAsync(translate: true);
                break;
            case FunctionIds.ShowDesktop:
                await ShowDesktopAsync();
                break;
            default:
                await BeginScreenshotAsync();
                break;
        }
    }

    private async Task ExecuteBindingAsync(FunctionKeyBinding binding)
    {
        if (binding.FunctionId == FunctionIds.OpenApplication)
        {
            OpenApplication(binding);
            return;
        }

        if (binding.FunctionId == FunctionIds.OpenFolder)
        {
            OpenFolder(binding);
            return;
        }

        await ExecuteFunctionAsync(binding.FunctionId);
    }

    private void OpenApplication(FunctionKeyBinding binding)
    {
        var path = binding.TargetPath?.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            ShowError($"无法启动应用：路径不存在或已失效。\n{path}");
            return;
        }

        try
        {
            _hotkeyService?.UnregisterPanelKeys();
            Hide();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            DiagnosticLog.Write($"已启动应用：{path}");
        }
        catch (Exception error)
        {
            ShowError($"无法启动应用：{error.Message}");
        }
    }

    private void OpenFolder(FunctionKeyBinding binding)
    {
        var path = binding.TargetPath?.Trim();
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            ShowError($"无法打开文件夹：路径不存在或已失效。\n{path}");
            return;
        }

        try
        {
            _hotkeyService?.UnregisterPanelKeys();
            Hide();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            DiagnosticLog.Write($"已打开文件夹：{path}");
        }
        catch (Exception error)
        {
            ShowError($"无法打开文件夹：{error.Message}");
        }
    }

    private void ApplyLauncherBindings()
    {
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        var changed = NormalizeFunctionBindings();
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.LauncherModifier,
            modifier,
            value => _settings.Shortcuts.LauncherModifier = value);

        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.OpenPanel,
            BuildLauncherShortcut(modifier, "Space"),
            value => _settings.Shortcuts.OpenPanel = value);

        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.Screenshot,
            GetPrimaryFunctionShortcut(FunctionIds.Screenshot, modifier),
            value => _settings.Shortcuts.Screenshot = value);
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.ShowDesktop,
            GetPrimaryFunctionShortcut(FunctionIds.ShowDesktop, modifier),
            value => _settings.Shortcuts.ShowDesktop = value);
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.PinClipboard,
            GetPrimaryFunctionShortcut(FunctionIds.PinClipboard, modifier),
            value => _settings.Shortcuts.PinClipboard = value);

        if (changed)
        {
            _settingsService.Save(_settings);
            DiagnosticLog.Write(
                $"即用面板快捷键已同步，共 {_settings.FunctionBindings.Items.Count} 个绑定。");
        }
    }

    private string GetPrimaryFunctionShortcut(string functionId, string modifier)
    {
        var key = _settings.FunctionBindings.Items.FirstOrDefault(
            binding => string.Equals(
                binding.FunctionId,
                functionId,
                StringComparison.OrdinalIgnoreCase))?.Key;
        return string.IsNullOrEmpty(key)
            ? string.Empty
            : BuildLauncherShortcut(modifier, key);
    }

    private bool NormalizeFunctionBindings()
    {
        var changed = false;
        var bindings = _settings.FunctionBindings;
        if (!string.IsNullOrWhiteSpace(bindings.ScreenshotKey))
        {
            var legacyKey = NormalizeBindingKey(bindings.ScreenshotKey, "S");
            bindings.Items ??= [];
            if (!bindings.Items.Any(item => string.Equals(
                    item.Key,
                    legacyKey,
                    StringComparison.OrdinalIgnoreCase)))
            {
                bindings.Items.Add(new()
                {
                    Key = legacyKey,
                    FunctionId = FunctionIds.Screenshot,
                    ColorTheme = BindingColorThemes.Violet
                });
            }
            bindings.ScreenshotKey = null;
            changed = true;
        }

        if (bindings.PinClipboardKey is not null || bindings.ShowDesktopKey is not null)
        {
            bindings.PinClipboardKey = null;
            bindings.ShowDesktopKey = null;
            changed = true;
        }

        bindings.Items ??= [];
        var normalizedItems = new List<FunctionKeyBinding>();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in bindings.Items)
        {
            var functionId = NormalizeFunctionId(binding.FunctionId);
            if (functionId is null)
            {
                changed = true;
                continue;
            }

            var key = NormalizeBindingKey(binding.Key, string.Empty);
            if (string.IsNullOrEmpty(key)
                || !usedKeys.Add(key))
            {
                changed = true;
                continue;
            }

            var colorTheme = NormalizeColorTheme(binding.ColorTheme);
            if (!string.Equals(binding.Key, key, StringComparison.Ordinal)
                || !string.Equals(binding.FunctionId, functionId, StringComparison.Ordinal)
                || !string.Equals(binding.ColorTheme, colorTheme, StringComparison.Ordinal))
            {
                changed = true;
            }

            normalizedItems.Add(
                new FunctionKeyBinding
                {
                    Key = key,
                    FunctionId = functionId,
                    ColorTheme = colorTheme,
                    DisplayName = binding.DisplayName?.Trim(),
                    TargetPath = binding.TargetPath?.Trim()
                });
        }

        if (changed || normalizedItems.Count != bindings.Items.Count)
        {
            bindings.Items = normalizedItems;
        }

        return changed;
    }

    private static string? NormalizeFunctionId(string? functionId)
    {
        return functionId switch
        {
            FunctionIds.Screenshot => FunctionIds.Screenshot,
            FunctionIds.ScreenshotTranslation => FunctionIds.ScreenshotTranslation,
            FunctionIds.StickyNote => FunctionIds.StickyNote,
            FunctionIds.PinClipboard => FunctionIds.PinClipboard,
            FunctionIds.ShowDesktop => FunctionIds.ShowDesktop,
            FunctionIds.OpenFolder => FunctionIds.OpenFolder,
            FunctionIds.OpenApplication => FunctionIds.OpenApplication,
            _ => null
        };
    }

    private static string NormalizeBindingKey(string? key, string fallback)
    {
        var candidate = key?.Trim().ToUpperInvariant();
        return candidate is not null && SupportedBindingKeys.Contains(candidate)
            ? candidate
            : fallback;
    }

    private static string NormalizeColorTheme(string? colorTheme)
    {
        return colorTheme switch
        {
            BindingColorThemes.Cobalt => BindingColorThemes.Cobalt,
            BindingColorThemes.Indigo => BindingColorThemes.Indigo,
            BindingColorThemes.Grape => BindingColorThemes.Grape,
            BindingColorThemes.Ocean => BindingColorThemes.Ocean,
            BindingColorThemes.Teal => BindingColorThemes.Teal,
            _ => BindingColorThemes.Violet
        };
    }

    private static string NormalizeLauncherModifier(string? modifier)
    {
        if (string.Equals(modifier, CtrlShiftModifier, StringComparison.OrdinalIgnoreCase))
        {
            return CtrlShiftModifier;
        }

        return string.Equals(modifier, AltModifier, StringComparison.OrdinalIgnoreCase)
            ? AltModifier
            : CtrlModifier;
    }

    private static string BuildLauncherShortcut(string modifier, string key)
    {
        var shortcutKey = key switch
        {
            "-" => "OemMinus",
            "=" => "OemPlus",
            { Length: 1 } when char.IsDigit(key[0]) => $"D{key}",
            _ => key
        };
        return $"{modifier}+{shortcutKey}";
    }

    private static string FormatLauncherShortcut(string modifier, string key)
    {
        return $"{modifier}+{key}";
    }

    private static bool SetShortcutIfDifferent(
        string current,
        string target,
        Action<string> apply)
    {
        if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        apply(target);
        return true;
    }

    private IReadOnlyList<string> RegisterConfiguredHotkeys()
    {
        if (_hotkeyService is null)
        {
            return ["快捷键服务尚未初始化。"];
        }

        var errors = _hotkeyService.RegisterAll(
            _settings.Shortcuts,
            GetFunctionBindings());
        StatusText.Text = errors.Count == 0
            ? "全局快捷键注册成功。"
            : "部分快捷键注册失败：" + string.Join("；", errors);
        return errors;
    }

    private void ApplySettingsToForm()
    {
        var bindings = GetFunctionBindings();
        BindingCountText.Text = $"· {bindings.Count} 个绑定";
        ApplyKeyBindingsToForm();
        StatusText.Text =
            bindings.Count == 0
                ? "当前没有快捷键；点击未绑定键位添加"
                : $"已配置 {bindings.Count} 个功能快捷键";
    }

    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat
            || _isSelectingScreenshot)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseBindingPopups();
            _hotkeyService?.UnregisterPanelKeys();
            _outsideClickMonitor.Stop();
            Hide();
            DiagnosticLog.Write("用户按 Esc，面板已隐藏。");
            return;
        }

        if (_isBindingPopupOpen)
        {
            return;
        }

        if (_isEverythingMode
            && EverythingSearchTextBox.IsKeyboardFocusWithin)
        {
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None
            && e.Key == Key.Space)
        {
            e.Handled = true;
            SetEverythingMode(!_isEverythingMode);
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None
            || TryGetDisplayKey(e.Key) is not { } key)
        {
            return;
        }

        if (FindBinding(key) is { } binding)
        {
            e.Handled = true;
            DiagnosticLog.Write($"面板内按下 {key}，执行 {GetBindingName(binding)}。");
            await ExecuteBindingAsync(binding);
        }
    }

    private async void KeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button
            || button.Tag is not string key)
        {
            return;
        }

        if (FindBinding(key) is { } binding)
        {
            ShowBoundBindingPopup(button, binding);
            return;
        }

        ShowUnboundBindingPopup(button, key);
    }

    private void ShowUnboundBindingPopup(Button placementTarget, string key)
    {
        CloseBindingPopups();
        _selectedBindingKey = key;
        _isEditingBinding = false;
        UnboundBindingPopup.PlacementTarget = placementTarget;
        UnboundBindingPopup.IsOpen = true;
        _isBindingPopupOpen = true;
        _hotkeyService?.UnregisterPanelKeys();
        StatusText.Text = $"{key} 键未绑定；请选择绑定类型";
        Dispatcher.BeginInvoke(
            () => UnboundApplicationButton.Focus(),
            DispatcherPriority.Input);
    }

    private void ShowBoundBindingPopup(
        Button placementTarget,
        FunctionKeyBinding binding)
    {
        CloseBindingPopups();
        _selectedBindingKey = binding.Key;
        _selectedFunctionId = binding.FunctionId;
        _isEditingBinding = true;
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        BoundPopupShortcutText.Text =
            FormatLauncherShortcut(modifier, binding.Key);
        BoundPopupKeyContent.Content = GetBindingContent(binding);
        BoundPopupKeyContent.ContentTemplate = binding.FunctionId switch
        {
            FunctionIds.OpenFolder => (DataTemplate)FindResource("FolderPopupKeyContentTemplate"),
            FunctionIds.OpenApplication => (DataTemplate)FindResource("ApplicationPopupKeyContentTemplate"),
            _ => GetFunctionTemplate(binding.FunctionId)
        };
        BoundPopupFunctionNameText.Text = GetBindingName(binding);
        BoundPopupBindingTypeText.Text = binding.FunctionId switch
        {
            FunctionIds.OpenFolder => "文件夹",
            FunctionIds.OpenApplication => "应用",
            _ => "工具"
        };
        BoundPopupFunctionDescriptionText.Text = GetBindingDescription(binding);
        var bindingBrush = binding.FunctionId == FunctionIds.OpenApplication
            ? (System.Windows.Media.Brush)FindResource("KeyBackgroundBrush")
            : GetBindingBrush(binding.ColorTheme);
        if (BoundPopupKeyContent.Parent is Border keyBorder)
        {
            keyBorder.Background = bindingBrush;
        }

        BoundBindingPopup.PlacementTarget = placementTarget;
        BoundBindingPopup.IsOpen = true;
        _isBindingPopupOpen = true;
        _hotkeyService?.UnregisterPanelKeys();
        StatusText.Text = $"{binding.Key} 键已绑定{GetBindingName(binding)}";
    }

    private void UnboundFolderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderSettingsPopup(isEditing: false);
    }

    private void UnboundApplicationButton_Click(object sender, RoutedEventArgs e)
    {
        OpenApplicationPicker(isEditing: false);
    }

    private void UnboundToolButton_Click(object sender, RoutedEventArgs e)
    {
        OpenToolSettingsPopup(isEditing: false);
    }

    private void OpenApplicationPicker(bool isEditing)
    {
        if (_selectedBindingKey is null)
        {
            return;
        }

        var sourcePopup = isEditing ? BoundBindingPopup : UnboundBindingPopup;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要绑定的应用",
            Filter = "应用程序和快捷方式|*.exe;*.lnk;*.appref-ms|应用程序|*.exe|快捷方式|*.lnk;*.appref-ms|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
            DereferenceLinks = false,
            RestoreDirectory = true
        };

        sourcePopup.StaysOpen = true;
        bool? result;
        try
        {
            result = dialog.ShowDialog(this);
        }
        finally
        {
            sourcePopup.StaysOpen = false;
        }

        if (result != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            sourcePopup.IsOpen = true;
            _isBindingPopupOpen = true;
            return;
        }

        SaveApplicationBinding(dialog.FileName);
    }

    private void SaveApplicationBinding(string applicationPath)
    {
        if (_selectedBindingKey is null || !File.Exists(applicationPath))
        {
            StatusText.Text = "请选择有效的应用程序或快捷方式";
            return;
        }

        var existingBinding = FindBinding(_selectedBindingKey);
        var previousBinding = existingBinding is null
            ? null
            : new FunctionKeyBinding
            {
                Key = existingBinding.Key,
                FunctionId = existingBinding.FunctionId,
                ColorTheme = existingBinding.ColorTheme,
                DisplayName = existingBinding.DisplayName,
                TargetPath = existingBinding.TargetPath
            };

        if (existingBinding is null)
        {
            existingBinding = new FunctionKeyBinding { Key = _selectedBindingKey };
            _settings.FunctionBindings.Items.Add(existingBinding);
        }

        existingBinding.FunctionId = FunctionIds.OpenApplication;
        existingBinding.ColorTheme = BindingColorThemes.Cobalt;
        existingBinding.DisplayName = GetApplicationDisplayName(applicationPath);
        existingBinding.TargetPath = applicationPath;

        ApplyLauncherBindings();
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        var globalErrors = RegisterConfiguredHotkeys();
        if (globalErrors.Count > 0)
        {
            if (previousBinding is null)
            {
                _settings.FunctionBindings.Items.Remove(existingBinding);
            }
            else
            {
                existingBinding.FunctionId = previousBinding.FunctionId;
                existingBinding.ColorTheme = previousBinding.ColorTheme;
                existingBinding.DisplayName = previousBinding.DisplayName;
                existingBinding.TargetPath = previousBinding.TargetPath;
            }

            ApplyLauncherBindings();
            _settingsService.Save(_settings);
            ApplySettingsToForm();
            RegisterConfiguredHotkeys();
            _hotkeyService?.RegisterPanelKeys(GetFunctionBindings());
            StatusText.Text = $"{FormatLauncherShortcut(NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier), _selectedBindingKey)} 注册失败或已被占用";
            return;
        }

        var panelErrors = _hotkeyService?.RegisterPanelKeys(GetFunctionBindings()) ?? [];
        var shortcut = FormatLauncherShortcut(
            NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier),
            _selectedBindingKey);
        var applicationName = existingBinding.DisplayName;
        CloseBindingPopups();
        StatusText.Text = panelErrors.Count == 0
            ? $"已绑定应用 {applicationName}（{shortcut}）"
            : $"应用已绑定；面板单键注册失败：{string.Join("；", panelErrors)}";
        DiagnosticLog.Write($"已保存应用绑定：{applicationName}，路径：{applicationPath}。");
    }

    private static string GetApplicationDisplayName(string applicationPath)
    {
        if (string.Equals(Path.GetExtension(applicationPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var description = FileVersionInfo.GetVersionInfo(applicationPath).FileDescription?.Trim();
                if (!string.IsNullOrWhiteSpace(description))
                {
                    return description;
                }
            }
            catch
            {
                // 文件版本信息缺失时使用文件名，不阻止创建绑定。
            }
        }

        return Path.GetFileNameWithoutExtension(applicationPath);
    }

    private void OpenFolderSettingsPopup(bool isEditing)
    {
        if (_selectedBindingKey is null)
        {
            return;
        }

        var placementTarget = isEditing
            ? BoundBindingPopup.PlacementTarget
            : UnboundBindingPopup.PlacementTarget;
        var binding = FindBinding(_selectedBindingKey);
        _isEditingBinding = isEditing && binding is not null;
        _selectedFunctionId = FunctionIds.OpenFolder;
        _selectedColorTheme = binding?.FunctionId == FunctionIds.OpenFolder
            ? NormalizeColorTheme(binding.ColorTheme)
            : BindingColorThemes.Cobalt;
        _folderPickerOpenedForCurrentPopup = false;

        FolderSettingsTitleText.Text = _isEditingBinding ? "编辑绑定" : "添加绑定";
        FolderSettingsShortcutText.Text = FormatLauncherShortcut(
            NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier),
            _selectedBindingKey);
        FolderPreviewKeyText.Text = _selectedBindingKey;
        FolderNameTextBox.Text = binding?.FunctionId == FunctionIds.OpenFolder
            ? binding.DisplayName ?? string.Empty
            : string.Empty;
        FolderPathTextBox.Text = binding?.FunctionId == FunctionIds.OpenFolder
            ? binding.TargetPath ?? string.Empty
            : string.Empty;
        FolderPreviewBorder.Background = GetBindingBrush(_selectedColorTheme);
        ValidateFolderBindingForm();

        UnboundBindingPopup.IsOpen = false;
        BoundBindingPopup.IsOpen = false;
        FolderSettingsPopup.PlacementTarget = placementTarget;
        FolderSettingsPopup.IsOpen = true;
        _isBindingPopupOpen = true;
        _hotkeyService?.UnregisterPanelKeys();
        Dispatcher.BeginInvoke(
            () => FolderNameTextBox.Focus(),
            DispatcherPriority.Input);
    }

    private void FolderBindingInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        ValidateFolderBindingForm();
    }

    private void ValidateFolderBindingForm()
    {
        if (FolderNameTextBox is null
            || FolderPathTextBox is null
            || FolderSaveButton is null
            || FolderPreviewNameText is null)
        {
            return;
        }

        var name = FolderNameTextBox.Text.Trim();
        var path = FolderPathTextBox.Text.Trim();
        var isValid = !string.IsNullOrWhiteSpace(name)
            && !string.IsNullOrWhiteSpace(path)
            && Directory.Exists(path);

        FolderPreviewNameText.Text = name;
        FolderSaveButton.IsEnabled = isValid;
        FolderSaveButton.Foreground = isValid
            ? System.Windows.Media.Brushes.White
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(77, 255, 255, 255));
        FolderSaveButton.Background = isValid
            ? GetBindingBrush(_selectedColorTheme)
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(18, 255, 255, 255));
        FolderSaveButton.BorderThickness = isValid ? new Thickness(0) : new Thickness(1);
    }

    private void FolderPathTextBox_GotKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        if (_folderPickerOpenedForCurrentPopup || !FolderSettingsPopup.IsOpen)
        {
            return;
        }

        _folderPickerOpenedForCurrentPopup = true;
        var currentPath = FolderPathTextBox.Text.Trim();
        var initialPath = _isEditingBinding && Directory.Exists(currentPath)
            ? currentPath
            : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择要绑定的文件夹",
            ShowNewFolderButton = false,
            RootFolder = Environment.SpecialFolder.Desktop,
            SelectedPath = initialPath
        };

        var owner = new FormsWindowHandle(new WindowInteropHelper(this).Handle);
        Forms.DialogResult result;
        FolderSettingsPopup.StaysOpen = true;
        try
        {
            result = dialog.ShowDialog(owner);
        }
        finally
        {
            FolderSettingsPopup.StaysOpen = false;
        }

        if (result != Forms.DialogResult.OK
            || string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            return;
        }

        FolderPathTextBox.Text = dialog.SelectedPath;
        FolderPathTextBox.CaretIndex = FolderPathTextBox.Text.Length;
        FolderPathTextBox.SelectAll();
    }

    private void FolderBindingColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string colorTheme })
        {
            return;
        }

        _selectedColorTheme = NormalizeColorTheme(colorTheme);
        FolderPreviewBorder.Background = GetBindingBrush(_selectedColorTheme);
        ValidateFolderBindingForm();
    }

    private void SaveFolderBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBindingKey is null)
        {
            return;
        }

        var name = FolderNameTextBox.Text.Trim();
        var path = FolderPathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || !Directory.Exists(path))
        {
            StatusText.Text = "请填写名称，并输入有效的文件夹路径";
            ValidateFolderBindingForm();
            return;
        }

        var existingBinding = FindBinding(_selectedBindingKey);
        var previousBinding = existingBinding is null
            ? null
            : new FunctionKeyBinding
            {
                Key = existingBinding.Key,
                FunctionId = existingBinding.FunctionId,
                ColorTheme = existingBinding.ColorTheme,
                DisplayName = existingBinding.DisplayName,
                TargetPath = existingBinding.TargetPath
            };

        if (existingBinding is null)
        {
            existingBinding = new FunctionKeyBinding { Key = _selectedBindingKey };
            _settings.FunctionBindings.Items.Add(existingBinding);
        }

        existingBinding.FunctionId = FunctionIds.OpenFolder;
        existingBinding.ColorTheme = _selectedColorTheme;
        existingBinding.DisplayName = name;
        existingBinding.TargetPath = path;

        ApplyLauncherBindings();
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        var globalErrors = RegisterConfiguredHotkeys();
        if (globalErrors.Count > 0)
        {
            if (previousBinding is null)
            {
                _settings.FunctionBindings.Items.Remove(existingBinding);
            }
            else
            {
                existingBinding.FunctionId = previousBinding.FunctionId;
                existingBinding.ColorTheme = previousBinding.ColorTheme;
                existingBinding.DisplayName = previousBinding.DisplayName;
                existingBinding.TargetPath = previousBinding.TargetPath;
            }

            ApplyLauncherBindings();
            _settingsService.Save(_settings);
            ApplySettingsToForm();
            RegisterConfiguredHotkeys();
            _hotkeyService?.RegisterPanelKeys(GetFunctionBindings());
            FolderSettingsPopup.IsOpen = true;
            _isBindingPopupOpen = true;
            StatusText.Text = $"{FolderSettingsShortcutText.Text} 注册失败或已被占用，请更换键位";
            return;
        }

        var panelErrors = _hotkeyService?.RegisterPanelKeys(GetFunctionBindings()) ?? [];
        var shortcut = FolderSettingsShortcutText.Text;
        CloseBindingPopups();
        StatusText.Text = panelErrors.Count == 0
            ? $"已保存文件夹绑定 {shortcut}"
            : $"绑定已保存；面板单键注册失败：{string.Join("；", panelErrors)}";
    }

    private void EditBoundFunction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBindingKey is not null
            && FindBinding(_selectedBindingKey) is { } binding)
        {
            if (binding.FunctionId == FunctionIds.OpenFolder)
            {
                OpenFolderSettingsPopup(isEditing: true);
                return;
            }

            if (binding.FunctionId == FunctionIds.OpenApplication)
            {
                OpenApplicationPicker(isEditing: true);
                return;
            }
        }

        OpenToolSettingsPopup(isEditing: true);
    }

    private void OpenToolSettingsPopup(bool isEditing)
    {
        if (_selectedBindingKey is null)
        {
            return;
        }

        var placementTarget = isEditing
            ? BoundBindingPopup.PlacementTarget
            : UnboundBindingPopup.PlacementTarget;
        var binding = FindBinding(_selectedBindingKey);
        _isEditingBinding = isEditing && binding is not null;
        _selectedFunctionId = binding?.FunctionId ?? FunctionIds.Screenshot;
        _selectedColorTheme = binding?.ColorTheme ?? BindingColorThemes.Violet;
        BindingSettingsTitleText.Text = _isEditingBinding ? "编辑绑定" : "添加绑定";
        BindingSettingsKeyText.Text = _selectedBindingKey;
        BindingSettingsShortcutText.Text =
            FormatLauncherShortcut(
                NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier),
                _selectedBindingKey);
        if (BindingSettingsKeyText.Parent is Border previewBorder)
        {
            previewBorder.Background = GetBindingBrush(_selectedColorTheme);
        }
        UpdateSelectedToolVisuals();

        UnboundBindingPopup.IsOpen = false;
        BoundBindingPopup.IsOpen = false;
        ToolSettingsPopup.PlacementTarget = placementTarget;
        ToolSettingsPopup.IsOpen = true;
        _isBindingPopupOpen = true;
        _hotkeyService?.UnregisterPanelKeys();
    }

    private void SelectToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string functionId }
            || NormalizeFunctionId(functionId) is not { } normalizedFunctionId)
        {
            return;
        }

        _selectedFunctionId = normalizedFunctionId;
        UpdateSelectedToolVisuals();
    }

    private void UpdateSelectedToolVisuals()
    {
        foreach (var button in new[]
                 {
                     ScreenshotToolButton,
                     ScreenshotTranslationToolButton,
                     StickyNoteToolButton,
                     PinClipboardToolButton,
                     ShowDesktopToolButton
                 })
        {
            button.Background = string.Equals(
                button.Tag as string,
                _selectedFunctionId,
                StringComparison.Ordinal)
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(20, 255, 255, 255))
                : System.Windows.Media.Brushes.Transparent;
        }
    }

    private void BindingColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string colorTheme })
        {
            return;
        }

        _selectedColorTheme = NormalizeColorTheme(colorTheme);
        if (BindingSettingsKeyText.Parent is Border previewBorder)
        {
            previewBorder.Background = GetBindingBrush(_selectedColorTheme);
        }
    }

    private void SaveToolBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBindingKey is null)
        {
            return;
        }

        var existingBinding = FindBinding(_selectedBindingKey);
        var oldColorTheme = existingBinding?.ColorTheme;
        var oldFunctionId = existingBinding?.FunctionId;
        if (existingBinding is null)
        {
            existingBinding = new FunctionKeyBinding
            {
                Key = _selectedBindingKey,
                FunctionId = _selectedFunctionId,
                ColorTheme = _selectedColorTheme
            };
            _settings.FunctionBindings.Items.Add(existingBinding);
        }
        else
        {
            existingBinding.FunctionId = _selectedFunctionId;
            existingBinding.ColorTheme = _selectedColorTheme;
            existingBinding.DisplayName = null;
            existingBinding.TargetPath = null;
        }

        ApplyLauncherBindings();
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        var globalErrors = RegisterConfiguredHotkeys();
        if (globalErrors.Count > 0)
        {
            if (oldColorTheme is null)
            {
                _settings.FunctionBindings.Items.Remove(existingBinding);
            }
            else
            {
                existingBinding.FunctionId = oldFunctionId!;
                existingBinding.ColorTheme = oldColorTheme;
            }

            ApplyLauncherBindings();
            _settingsService.Save(_settings);
            ApplySettingsToForm();
            RegisterConfiguredHotkeys();
            _hotkeyService?.RegisterPanelKeys(GetFunctionBindings());
            ToolSettingsPopup.IsOpen = true;
            _isBindingPopupOpen = true;
            StatusText.Text =
                $"{BindingSettingsShortcutText.Text} 注册失败或已被占用，请更换键位";
            return;
        }

        var panelErrors = _hotkeyService?.RegisterPanelKeys(GetFunctionBindings()) ?? [];
        CloseBindingPopups();
        StatusText.Text = panelErrors.Count == 0
            ? $"已保存{GetFunctionName(_selectedFunctionId)}绑定 {BindingSettingsShortcutText.Text}"
            : $"绑定已保存；面板单键注册失败：{string.Join("；", panelErrors)}";
    }

    private async void LaunchBoundFunction_Click(object sender, RoutedEventArgs e)
    {
        var binding = _selectedBindingKey is null
            ? null
            : FindBinding(_selectedBindingKey);
        CloseBindingPopups();
        if (binding is not null)
        {
            await ExecuteBindingAsync(binding);
        }
    }

    private void DeleteBoundFunction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBindingKey is null
            || FindBinding(_selectedBindingKey) is not { } binding)
        {
            return;
        }

        _settings.FunctionBindings.Items.Remove(binding);
        ApplyLauncherBindings();
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        RegisterConfiguredHotkeys();
        _hotkeyService?.RegisterPanelKeys(GetFunctionBindings());
        var deletedKey = _selectedBindingKey;
        CloseBindingPopups();
        StatusText.Text = $"已删除 {deletedKey} 键的功能快捷键";
        DiagnosticLog.Write($"已删除功能快捷键 {deletedKey}。");
    }

    private void CloseBindingPopups_Click(object sender, RoutedEventArgs e)
    {
        CloseBindingPopups();
    }

    private void BindingPopup_Closed(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(
            () =>
            {
                _isBindingPopupOpen =
                    UnboundBindingPopup.IsOpen
                    || ToolSettingsPopup.IsOpen
                    || FolderSettingsPopup.IsOpen
                    || BoundBindingPopup.IsOpen;
                if (!_isBindingPopupOpen && IsVisible && !_isSelectingScreenshot)
                {
                    _hotkeyService?.RegisterPanelKeys(GetFunctionBindings());
                }
            },
            DispatcherPriority.Background);
    }

    private void CloseBindingPopups()
    {
        UnboundBindingPopup.IsOpen = false;
        ToolSettingsPopup.IsOpen = false;
        FolderSettingsPopup.IsOpen = false;
        BoundBindingPopup.IsOpen = false;
        _isBindingPopupOpen = false;
        _selectedBindingKey = null;
        _isEditingBinding = false;
    }

    private void ApplyKeyBindingsToForm()
    {
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        foreach (var button in FindVisualChildren<Button>(KeyboardGrid))
        {
            if (button.Tag is not string key || !SupportedBindingKeys.Contains(key))
            {
                continue;
            }

            button.Style = (Style)FindResource("EmptyKeyStyle");
            button.ClearValue(Control.BackgroundProperty);
            button.ContentTemplate = null;
            button.Content = key;
            button.ToolTip = $"{key} 键当前未绑定";

            if (FindBinding(key) is { } binding)
            {
                button.Style = (Style)FindResource("BoundKeyStyle");
                button.Background = binding.FunctionId == FunctionIds.OpenApplication
                    ? (System.Windows.Media.Brush)FindResource("KeyBackgroundBrush")
                    : GetBindingBrush(binding.ColorTheme);
                button.Content = GetBindingContent(binding);
                button.ContentTemplate = GetFunctionTemplate(binding.FunctionId);
                button.ToolTip =
                    $"{GetBindingName(binding)}（{FormatLauncherShortcut(modifier, key)}），点击可重新绑定";
            }
        }
    }

    private FunctionKeyBinding? FindBinding(string key)
    {
        return _settings.FunctionBindings.Items.FirstOrDefault(
            binding =>
                string.Equals(
                    binding.Key,
                    key,
                    StringComparison.OrdinalIgnoreCase));
    }

    private List<FunctionKeyBinding> GetFunctionBindings()
    {
        return _settings.FunctionBindings.Items
            .Where(binding => NormalizeFunctionId(binding.FunctionId) is not null)
            .GroupBy(binding => binding.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    private DataTemplate GetFunctionTemplate(string functionId)
    {
        var resourceName = functionId switch
        {
            FunctionIds.StickyNote => "StickyNoteKeyContentTemplate",
            FunctionIds.PinClipboard => "PinClipboardKeyContentTemplate",
            FunctionIds.ShowDesktop => "ShowDesktopKeyContentTemplate",
            FunctionIds.OpenFolder => "FolderKeyContentTemplate",
            FunctionIds.OpenApplication => "ApplicationKeyContentTemplate",
            _ => "ScreenshotKeyContentTemplate"
        };
        return (DataTemplate)FindResource(resourceName);
    }

    private static string GetFunctionName(string functionId)
    {
        return functionId switch
        {
            FunctionIds.StickyNote => "便签",
            FunctionIds.ScreenshotTranslation => "截图翻译",
            FunctionIds.PinClipboard => "钉图",
            FunctionIds.ShowDesktop => "返回桌面",
            FunctionIds.OpenApplication => "应用",
            _ => "截图"
        };
    }

    private static string GetFunctionDescription(string functionId)
    {
        return functionId switch
        {
            FunctionIds.StickyNote => "新建一条便签",
            FunctionIds.ScreenshotTranslation => "将截图翻译成简体中文",
            FunctionIds.PinClipboard => "钉住剪贴板内容",
            FunctionIds.ShowDesktop => "快速回到桌面",
            FunctionIds.OpenApplication => "启动所选应用",
            _ => "区域截图"
        };
    }

    private static object GetBindingContent(FunctionKeyBinding binding)
    {
        return binding.FunctionId switch
        {
            FunctionIds.OpenFolder => binding,
            FunctionIds.OpenApplication => (object?)FileIconService.GetIcon(
                binding.TargetPath ?? string.Empty,
                isDirectory: false,
                requestedSize: 40) ?? binding.Key,
            _ => binding.Key
        };
    }

    private static string GetBindingName(FunctionKeyBinding binding)
    {
        return binding.FunctionId switch
        {
            FunctionIds.OpenFolder => string.IsNullOrWhiteSpace(binding.DisplayName) ? "文件夹" : binding.DisplayName,
            FunctionIds.OpenApplication => string.IsNullOrWhiteSpace(binding.DisplayName) ? "应用" : binding.DisplayName,
            _ => GetFunctionName(binding.FunctionId)
        };
    }

    private static string GetBindingDescription(FunctionKeyBinding binding)
    {
        return binding.FunctionId is FunctionIds.OpenFolder or FunctionIds.OpenApplication
            ? binding.TargetPath ?? string.Empty
            : GetFunctionDescription(binding.FunctionId);
    }

    private System.Windows.Media.Brush GetBindingBrush(string? colorTheme)
    {
        var resourceName = NormalizeColorTheme(colorTheme) + "Gradient";
        return (System.Windows.Media.Brush)FindResource(resourceName);
    }

    private static string? TryGetDisplayKey(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return key.ToString().ToUpperInvariant();
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((int)key - (int)Key.D0).ToString();
        }

        return key switch
        {
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            _ => null
        };
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class FormsWindowHandle(IntPtr handle) : Forms.IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        SetEverythingMode(true);
    }

    private void QuickPanelTabButton_Click(object sender, RoutedEventArgs e)
    {
        SetEverythingMode(false);
    }

    private void EverythingTabButton_Click(object sender, RoutedEventArgs e)
    {
        SetEverythingMode(true);
    }

    private void SetEverythingMode(bool enabled)
    {
        if (_isBindingPopupOpen)
        {
            CloseBindingPopups();
        }

        _isEverythingMode = enabled;
        KeyboardGrid.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        EverythingSearchGrid.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        QuickPanelTabButton.Tag = enabled ? null : "Active";
        EverythingTabButton.Tag = enabled ? "Active" : null;
        _hotkeyService?.UnregisterPanelKeys();

        if (enabled)
        {
            LoadCommonSearchResults();
            UpdateSearchState(_lastSearchResultCount);
            Dispatcher.BeginInvoke(
                () =>
                {
                    EverythingSearchTextBox.Focus();
                    EverythingSearchTextBox.CaretIndex = EverythingSearchTextBox.Text.Length;
                },
                DispatcherPriority.Input);
            StatusText.Text = "Everything 文件搜索 · 输入名称后回车打开";
            return;
        }

        _searchCancellation?.Cancel();
        var errors = _hotkeyService?.RegisterPanelKeys(GetFunctionBindings()) ?? [];
        StatusText.Text = errors.Count == 0
            ? "快捷面板 · 按空格切换 Everything"
            : "面板单键注册失败：" + string.Join("；", errors);
        Keyboard.Focus(RootGrid);
    }

    private async void EverythingSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        EverythingSearchPlaceholder.Visibility = string.IsNullOrEmpty(EverythingSearchTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClearEverythingSearchButton.Visibility = string.IsNullOrEmpty(EverythingSearchTextBox.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var cancellationToken = _searchCancellation.Token;
        var query = EverythingSearchTextBox.Text.Trim();
        if (query.Length == 0)
        {
            _lastSearchResultCount = null;
            EverythingSearchResultsList.ItemsSource = null;
            UpdateSearchState();
            return;
        }

        try
        {
            await Task.Delay(65, cancellationToken);
            var timer = Stopwatch.StartNew();
            StatusText.Text = $"正在搜索“{query}”…";
            var results = await _everythingSearchService.SearchAsync(query, _settings.Everything, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            EverythingSearchResultsList.ItemsSource = results;
            DiagnosticLog.Write($"文件查询至绑定 {timer.ElapsedMilliseconds} ms，{results.Count} 条。");
            _lastSearchResultCount = results.Count;
            if (results.Count > 0)
            {
                EverythingSearchResultsList.SelectedIndex = 0;
            }
            UpdateSearchState(results.Count);
            StatusText.Text = results.Count == 0
                ? $"未找到与“{query}”匹配的文件或文件夹"
                : $"Everything 找到 {results.Count} 条结果 · 回车打开";
        }
        catch (OperationCanceledException)
        {
            // 新输入会取消旧查询，旧结果无需更新界面。
        }
        catch (EverythingIndexingException error)
        {
            _lastSearchResultCount = 0;
            EverythingSearchResultsList.ItemsSource = null;
            ShowSearchIndexingState(error.Message);
            DiagnosticLog.Write($"Everything 正在建立索引：{error.Message}");
        }
        catch (EverythingUnavailableException error)
        {
            _lastSearchResultCount = 0;
            EverythingSearchResultsList.ItemsSource = null;
            ShowSearchUnavailableState(error.Message);
            DiagnosticLog.Write($"Everything 不可用：{error}");
        }
        catch (Exception error)
        {
            _lastSearchResultCount = 0;
            EverythingSearchResultsList.ItemsSource = null;
            ShowSearchUnavailableState("搜索发生异常，请稍后重试。");
            DiagnosticLog.Write($"Everything 搜索异常：{error}");
        }
    }

    private void EverythingSearchTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(EverythingSearchTextBox.Text))
            {
                EverythingSearchTextBox.Clear();
            }
            else
            {
                SetEverythingMode(false);
            }
            return;
        }

        if (e.Key == Key.Down && EverythingSearchResultsList.Items.Count > 0)
        {
            e.Handled = true;
            EverythingSearchResultsList.SelectedIndex = Math.Min(
                EverythingSearchResultsList.SelectedIndex + 1,
                EverythingSearchResultsList.Items.Count - 1);
            EverythingSearchResultsList.ScrollIntoView(EverythingSearchResultsList.SelectedItem);
            return;
        }

        if (e.Key == Key.Up && EverythingSearchResultsList.Items.Count > 0)
        {
            e.Handled = true;
            EverythingSearchResultsList.SelectedIndex = Math.Max(
                EverythingSearchResultsList.SelectedIndex - 1,
                0);
            EverythingSearchResultsList.ScrollIntoView(EverythingSearchResultsList.SelectedItem);
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (EverythingSearchResultsList.SelectedItem is EverythingSearchResult result)
            {
                OpenSearchResult(result);
            }
        }
    }

    private void ClearEverythingSearchButton_Click(object sender, RoutedEventArgs e)
    {
        EverythingSearchTextBox.Clear();
        EverythingSearchTextBox.Focus();
    }

    private void SearchResultItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: EverythingSearchResult result })
        {
            e.Handled = true;
            OpenSearchResult(result);
        }
    }

    private void EverythingSearchGrid_PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<TextBox>(source) is not null
            || FindAncestor<Button>(source) is not null
            || FindAncestor<ListBoxItem>(source) is not null
            || FindAncestor<ScrollBar>(source) is not null)
        {
            return;
        }

        ReleaseEverythingSearchFocus();
        e.Handled = true;
    }

    private void ReleaseEverythingSearchFocus()
    {
        FocusManager.SetFocusedElement(this, RootGrid);
        RootGrid.Focus();
        Keyboard.Focus(RootGrid);
        StatusText.Text = "Everything 文件搜索 · 已退出输入状态";
    }

    private void OpenSearchResult(EverythingSearchResult result)
    {
        if (!File.Exists(result.FullPath) && !Directory.Exists(result.FullPath))
        {
            ShowError($"无法打开：路径不存在或已失效。\n{result.FullPath}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(result.FullPath) { UseShellExecute = true });
            RecordSearchUsage(result.FullPath);
            _hotkeyService?.UnregisterPanelKeys();
            _outsideClickMonitor.Stop();
            Hide();
            DiagnosticLog.Write($"已通过 Everything 打开：{result.FullPath}");
        }
        catch (Exception error)
        {
            ShowError($"无法打开搜索结果：{error.Message}");
        }
    }

    private void RecordSearchUsage(string fullPath)
    {
        _settings.SearchUsage ??= new SearchUsageSettings();
        _settings.SearchUsage.Items ??= [];
        var item = _settings.SearchUsage.Items.FirstOrDefault(
            usage => string.Equals(usage.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            item = new SearchUsageItem { FullPath = fullPath };
            _settings.SearchUsage.Items.Add(item);
        }

        item.OpenCount++;
        item.LastOpenedUtc = DateTime.UtcNow;
        _settings.SearchUsage.Items = _settings.SearchUsage.Items
            .OrderByDescending(usage => usage.OpenCount)
            .ThenByDescending(usage => usage.LastOpenedUtc)
            .Take(30)
            .ToList();
        _settingsService.Save(_settings);
    }

    private void LoadCommonSearchResults()
    {
        _settings.SearchUsage ??= new SearchUsageSettings();
        _settings.SearchUsage.Items ??= [];
        var commonResults = new List<EverythingSearchResult>();
        foreach (var usage in _settings.SearchUsage.Items
                     .OrderByDescending(item => item.OpenCount)
                     .ThenByDescending(item => item.LastOpenedUtc))
        {
            if (commonResults.Count >= 3)
            {
                break;
            }

            var result = CreateLocalSearchResult(usage.FullPath, shortcutDisplay: null);
            if (result is not null)
            {
                commonResults.Add(result);
            }
        }

        foreach (var binding in GetFunctionBindings()
                     .Where(item => item.FunctionId == FunctionIds.OpenFolder))
        {
            if (commonResults.Count >= 3
                || string.IsNullOrWhiteSpace(binding.TargetPath)
                || commonResults.Any(result => string.Equals(
                    result.FullPath,
                    binding.TargetPath,
                    StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var shortcut = FormatLauncherShortcut(
                NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier),
                binding.Key);
            var result = CreateLocalSearchResult(binding.TargetPath, shortcut);
            if (result is not null)
            {
                commonResults.Add(result);
            }
        }

        CommonSearchResultsList.ItemsSource = commonResults;
        CommonSearchEmptyHint.Visibility = commonResults.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static EverythingSearchResult? CreateLocalSearchResult(
        string fullPath,
        string? shortcutDisplay)
    {
        var isDirectory = Directory.Exists(fullPath);
        if (!isDirectory && !File.Exists(fullPath))
        {
            return null;
        }

        var trimmedPath = fullPath.TrimEnd(Path.DirectorySeparatorChar);
        var name = Path.GetFileName(trimmedPath);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = trimmedPath;
        }

        long? size = null;
        DateTime? modified = null;
        try
        {
            if (isDirectory)
            {
                modified = Directory.GetLastWriteTime(fullPath);
            }
            else
            {
                var fileInfo = new FileInfo(fullPath);
                size = fileInfo.Length;
                modified = fileInfo.LastWriteTime;
            }
        }
        catch
        {
            // 文件信息读取失败仍允许展示和打开。
        }

        return new EverythingSearchResult
        {
            Name = name,
            FullPath = fullPath,
            PathDisplay = isDirectory ? fullPath : Path.GetDirectoryName(fullPath) ?? fullPath,
            IsDirectory = isDirectory,
            Size = size,
            ModifiedTime = modified,
            Icon = FileIconService.GetIcon(fullPath, isDirectory),
            ShortcutDisplay = shortcutDisplay ?? string.Empty
        };
    }

    private void UpdateSearchState(int? resultCount = null)
    {
        var hasQuery = !string.IsNullOrWhiteSpace(EverythingSearchTextBox.Text);
        EverythingInitialStateGrid.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
        EverythingResultsStateGrid.Visibility = hasQuery && resultCount.GetValueOrDefault() > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        EverythingEmptyStateGrid.Visibility = hasQuery && resultCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (hasQuery && resultCount == 0)
        {
            EverythingEmptyTitleText.Text = "未找到相关结果";
            EverythingEmptyMessageText.Text = $"没有找到与“{EverythingSearchTextBox.Text.Trim()}”匹配的文件或文件夹";
        }
    }

    private void ShowSearchUnavailableState(string message)
    {
        EverythingInitialStateGrid.Visibility = Visibility.Collapsed;
        EverythingResultsStateGrid.Visibility = Visibility.Collapsed;
        EverythingEmptyStateGrid.Visibility = Visibility.Visible;
        EverythingEmptyTitleText.Text = "Everything 暂不可用";
        EverythingEmptyMessageText.Text = message;
        StatusText.Text = message;
    }

    private void ShowSearchIndexingState(string message)
    {
        EverythingInitialStateGrid.Visibility = Visibility.Collapsed;
        EverythingResultsStateGrid.Visibility = Visibility.Collapsed;
        EverythingEmptyStateGrid.Visibility = Visibility.Visible;
        EverythingEmptyTitleText.Text = "正在建立文件索引";
        EverythingEmptyMessageText.Text = message;
        StatusText.Text = message;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private bool IsIpadShortcutUsedByLauncher(UniversalControl.Core.ShortcutBinding shortcut)
    {
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        var launcherModifiers = modifier switch
        {
            AltModifier => UniversalControl.Core.ShortcutModifiers.Alt,
            CtrlShiftModifier => UniversalControl.Core.ShortcutModifiers.Control | UniversalControl.Core.ShortcutModifiers.Shift,
            _ => UniversalControl.Core.ShortcutModifiers.Control
        };
        return launcherModifiers == shortcut.Modifiers
            && GetFunctionBindings().Any(binding => binding.Key.Length == 1 && binding.Key[0] == shortcut.Key);
    }

    private void OpenSettings(bool screenshot = false, bool ipad = false)
    {
        if (_settingsWindow is not null)
        {
            if (screenshot)
            {
                _settingsWindow.ShowScreenshotSettings();
            }
            if (ipad)
            {
                _settingsWindow.ShowIpadSettings();
            }
            _settingsWindow.Activate();
            return;
        }

        CloseBindingPopups();
        _hotkeyService?.UnregisterPanelKeys();
        _outsideClickMonitor.Stop();
        Hide();

        _ipadInput ??= new IpadInputService(Dispatcher, IsIpadShortcutUsedByLauncher);
        _settingsWindow = new SettingsWindow(_settings, _settingsService, _ipadInput, _diagnosticsMode);
        _settingsWindow.ClipboardHistorySettingsChanged += () => ApplyClipboardHistorySettings(takeCapacity: true);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            ApplyLauncherBindings();
            ApplySettingsToForm();
            var errors = RegisterConfiguredHotkeys();
            ShowPanel();
            if (errors.Count > 0)
            {
                StatusText.Text = "部分快捷键注册失败：" + string.Join("；", errors);
            }
        };
        if (screenshot)
        {
            _settingsWindow.ShowScreenshotSettings();
        }
        if (ipad)
        {
            _settingsWindow.ShowIpadSettings();
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
        DiagnosticLog.Write("设置窗口已打开。");
    }

    private void Panel_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        if (_isEverythingMode && IsDescendantOf(source, EverythingSearchGrid))
        {
            if (FindAncestor<TextBox>(source) is not null
                || FindAncestor<Button>(source) is not null
                || FindAncestor<ListBoxItem>(source) is not null
                || FindAncestor<ScrollBar>(source) is not null)
            {
                return;
            }

            ReleaseEverythingSearchFocus();
            e.Handled = true;
            return;
        }

        if (FindAncestor<Button>(source) is not null)
        {
            return;
        }

        try
        {
            DragMove();
            e.Handled = true;
        }
        catch (InvalidOperationException error)
        {
            DiagnosticLog.Write($"移动即用面板失败：{error.Message}");
        }
    }

    private static T? FindAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private static bool IsDescendantOf(
        DependencyObject? source,
        DependencyObject ancestor)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, ancestor))
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private async Task ExitApplicationAsync()
    {
        if (_exiting)
        {
            return;
        }
        if (_openStickyNotes.Values.ToArray().Any(window => !window.FlushChanges()))
        {
            ShowError("便签尚未保存，请先保留草稿或重试。");
            return;
        }
        _exiting = true;
        try
        {
            if (_ipadInput is not null)
            {
                await _ipadInput.DisposeAsync();
            }
        }
        finally
        {
            _allowClose = true;
            Close();
            Application.Current.Shutdown();
        }
    }

    private static void ShowError(string message)
    {
        MessageBox.Show(message, "即用技术 Spike", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(
        NativePoint point,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        IntPtr monitor,
        ref MonitorInfo monitorInfo);

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(
        IntPtr monitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr iconHandle);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
    }

}
