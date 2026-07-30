using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Fuguang.Spike.Models;
using Fuguang.Spike.Services;
using Forms = System.Windows.Forms;

namespace Fuguang.Spike;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> BoundKeys =
    [
        "4", "W", "E", "T", "Y", "U", "O", "P",
        "A", "S", "D", "F", "G", "H", "K",
        "X", "C", "V", "B"
    ];

    private readonly SettingsService _settingsService = new();
    private readonly AppSettings _settings;
    private readonly bool _diagnosticsMode;
    private HotkeyService? _hotkeyService;
    private Forms.NotifyIcon? _trayIcon;
    private bool _allowClose;
    private bool _isSelectingScreenshot;
    private DateTime _suppressAutoHideUntilUtc;

    public MainWindow(bool diagnosticsMode = false)
    {
        InitializeComponent();
        _diagnosticsMode = diagnosticsMode;
        if (_diagnosticsMode)
        {
            ShowInTaskbar = true;
        }
        DiagnosticLog.Write($"主窗口构造，诊断模式：{_diagnosticsMode}");
        _settings = _settingsService.Load();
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
        _hotkeyService = new HotkeyService(this);
        _hotkeyService.HotkeyPressed += HotkeyService_HotkeyPressed;
        RegisterConfiguredHotkeys();
        CreateTrayIcon();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        DiagnosticLog.Write("主窗口 Loaded。");
        ShowPanel();
    }

    private void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        DiagnosticLog.Write($"主窗口 Deactivated，诊断模式：{_diagnosticsMode}，截图中：{_isSelectingScreenshot}。");
        if (!_diagnosticsMode
            && !_isSelectingScreenshot
            && DateTime.UtcNow >= _suppressAutoHideUntilUtc)
        {
            _hotkeyService?.UnregisterPanelKeys();
            Hide();
            DiagnosticLog.Write("主窗口因失焦隐藏。");
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            _hotkeyService?.UnregisterPanelKeys();
            Hide();
            return;
        }

        _hotkeyService?.Dispose();
        _trayIcon?.Dispose();
    }

    private void HotkeyService_HotkeyPressed(object? sender, int hotkeyId)
    {
        Dispatcher.InvokeAsync(async () =>
        {
            switch (hotkeyId)
            {
                case HotkeyService.OpenPanelId:
                    ShowPanel();
                    break;
                case HotkeyService.ScreenshotId:
                case HotkeyService.PanelScreenshotId:
                    await BeginScreenshotAsync();
                    break;
                case HotkeyService.PinClipboardId:
                    PinClipboardContent();
                    break;
                case HotkeyService.PanelPinClipboardId:
                    _hotkeyService?.UnregisterPanelKeys();
                    Hide();
                    PinClipboardContent();
                    break;
                case HotkeyService.ShowDesktopId:
                case HotkeyService.PanelShowDesktopId:
                    await ShowDesktopAsync();
                    break;
            }
        });
    }

    private void CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开浮光", null, (_, _) => Dispatcher.Invoke(ShowPanel));
        menu.Items.Add("区域截图", null, (_, _) => Dispatcher.InvokeAsync(BeginScreenshotAsync));
        menu.Items.Add("钉住剪贴板", null, (_, _) => Dispatcher.Invoke(PinClipboardContent));
        menu.Items.Add("回到桌面", null, (_, _) => Dispatcher.InvokeAsync(ShowDesktopAsync));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "浮光技术 Spike",
            Icon = SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowPanel);
    }

    private void ShowPanel()
    {
        DiagnosticLog.Write($"ShowPanel，当前可见：{IsVisible}。");
        _suppressAutoHideUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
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
        var panelKeyErrors = _hotkeyService?.RegisterPanelKeys() ?? [];
        if (panelKeyErrors.Count > 0)
        {
            StatusText.Text = "面板单键注册失败：" + string.Join("；", panelKeyErrors);
            DiagnosticLog.Write(StatusText.Text);
        }
        else
        {
            DiagnosticLog.Write("面板单键 S / D / P 注册成功。");
        }
        Dispatcher.BeginInvoke(
            () => Keyboard.Focus(RootGrid),
            DispatcherPriority.Input);
    }

    private async Task BeginScreenshotAsync()
    {
        if (_isSelectingScreenshot)
        {
            return;
        }

        _isSelectingScreenshot = true;
        _hotkeyService?.UnregisterPanelKeys();
        Hide();
        await Task.Delay(180);

        try
        {
            var desktop = ScreenCaptureService.CaptureVirtualDesktop();
            var overlay = new SelectionOverlay(
                desktop,
                _settings.Screenshot.IsRounded,
                _diagnosticsMode);
            overlay.RoundedChanged += isRounded =>
            {
                _settings.Screenshot.IsRounded = isRounded;
                _settingsService.Save(_settings);
                DiagnosticLog.Write($"截图圆角偏好已保存：{isRounded}。");
            };
            overlay.SelectionCompleted += (_, image) =>
            {
                try
                {
                    ScreenCaptureService.CopyImageToClipboard(image);
                    _trayIcon?.ShowBalloonTip(1200, "浮光", "截图已复制到剪贴板。按钉图快捷键即可固定到桌面。", Forms.ToolTipIcon.Info);
                }
                catch (Exception error)
                {
                    ShowError(error.Message);
                }
            };
            overlay.PinRequested += (_, request) =>
            {
                var pinWindow = new PinWindow(request.Image, request.ScreenBounds, _diagnosticsMode);
                pinWindow.Show();
                DiagnosticLog.Write(
                    $"截图选区已直接钉图，尺寸：{request.Image.PixelWidth}×{request.Image.PixelHeight}，"
                    + $"位置：{request.ScreenBounds.Left:0},{request.ScreenBounds.Top:0}。");
            };
            overlay.Closed += (_, _) => _isSelectingScreenshot = false;
            overlay.Show();
            overlay.Activate();
        }
        catch (Exception error)
        {
            _isSelectingScreenshot = false;
            ShowError($"无法开始截图：{error.Message}");
        }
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

    private void ApplyLauncherBindings()
    {
        var changed = false;
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.Screenshot,
            "Ctrl+Alt+S",
            value => _settings.Shortcuts.Screenshot = value);
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.ShowDesktop,
            "Ctrl+Alt+D",
            value => _settings.Shortcuts.ShowDesktop = value);
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.PinClipboard,
            "Ctrl+Alt+P",
            value => _settings.Shortcuts.PinClipboard = value);

        if (changed)
        {
            _settingsService.Save(_settings);
            DiagnosticLog.Write("浮光面板动作快捷键已更新为 Ctrl+Alt+S / D / P。");
        }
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

    private void RegisterConfiguredHotkeys()
    {
        if (_hotkeyService is null)
        {
            return;
        }

        var errors = _hotkeyService.RegisterAll(_settings.Shortcuts);
        StatusText.Text = errors.Count == 0
            ? "全局快捷键注册成功。"
            : "部分快捷键注册失败：" + string.Join("；", errors);
    }

    private void ApplySettingsToForm()
    {
        StatusText.Text = "面板内直接按：S 截图 · D 桌面 · P 钉图";
    }

    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat
            || Keyboard.Modifiers != ModifierKeys.None
            || _isSelectingScreenshot)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.S:
                e.Handled = true;
                DiagnosticLog.Write("面板内按下 S，执行区域截图。");
                await BeginScreenshotAsync();
                break;
            case Key.D:
                e.Handled = true;
                DiagnosticLog.Write("面板内按下 D，执行回到桌面。");
                await ShowDesktopAsync();
                break;
            case Key.P:
                e.Handled = true;
                DiagnosticLog.Write("面板内按下 P，执行钉住剪贴板。");
                _hotkeyService?.UnregisterPanelKeys();
                Hide();
                PinClipboardContent();
                break;
        }
    }

    private async void KeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key })
        {
            return;
        }

        switch (key)
        {
            case "S":
                await BeginScreenshotAsync();
                break;
            case "D":
                await ShowDesktopAsync();
                break;
            case "P":
                _hotkeyService?.UnregisterPanelKeys();
                Hide();
                PinClipboardContent();
                break;
            default:
                StatusText.Text = BoundKeys.Contains(key)
                    ? $"{key} 键已保持绑定，具体动作待后续配置"
                    : $"{key} 键当前未绑定";
                break;
        }
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "搜索绑定将在后续版本开放";
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text =
            $"面板 {_settings.Shortcuts.OpenPanel} · 截图 {_settings.Shortcuts.Screenshot} · "
            + $"桌面 {_settings.Shortcuts.ShowDesktop} · 钉图 {_settings.Shortcuts.PinClipboard}";
    }

    private void ModifierButton_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = "当前版本固定使用 Ctrl + Alt，其他修饰键暂保留绑定状态";
    }

    private void Panel_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed
            || FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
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
            DiagnosticLog.Write($"移动浮光面板失败：{error.Message}");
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

    private void ExitApplication()
    {
        _allowClose = true;
        Close();
        Application.Current.Shutdown();
    }

    private static void ShowError(string message)
    {
        MessageBox.Show(message, "浮光技术 Spike", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
