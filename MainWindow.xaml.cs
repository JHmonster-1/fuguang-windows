using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Fuguang.Spike.Models;
using Fuguang.Spike.Services;
using Forms = System.Windows.Forms;

namespace Fuguang.Spike;

public partial class MainWindow : Window
{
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
            Hide();
            DiagnosticLog.Write("主窗口因失焦隐藏。");
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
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
                    await BeginScreenshotAsync();
                    break;
                case HotkeyService.PinClipboardId:
                    PinClipboardContent();
                    break;
                case HotkeyService.ShowDesktopId:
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
    }

    private async Task BeginScreenshotAsync()
    {
        if (_isSelectingScreenshot)
        {
            return;
        }

        _isSelectingScreenshot = true;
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

    private void SaveShortcutsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_hotkeyService is null)
        {
            return;
        }

        var previous = _settings.Shortcuts.Clone();
        var candidate = new ShortcutSettings
        {
            OpenPanel = PanelShortcutTextBox.Text.Trim(),
            Screenshot = ScreenshotShortcutTextBox.Text.Trim(),
            PinClipboard = PinShortcutTextBox.Text.Trim(),
            ShowDesktop = DesktopShortcutTextBox.Text.Trim()
        };

        var duplicate = new[]
        {
            candidate.OpenPanel,
            candidate.Screenshot,
            candidate.PinClipboard,
            candidate.ShowDesktop
        }
        .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
        .FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null)
        {
            StatusText.Text = $"保存失败：快捷键 {duplicate.Key} 被重复使用。";
            return;
        }

        var errors = _hotkeyService.RegisterAll(candidate);
        if (errors.Count > 0)
        {
            _hotkeyService.RegisterAll(previous);
            StatusText.Text = "保存失败：" + string.Join("；", errors);
            return;
        }

        _settings.Shortcuts = candidate;
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        StatusText.Text = $"快捷键已保存到 {_settingsService.SettingsPath}";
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
        PanelShortcutTextBox.Text = _settings.Shortcuts.OpenPanel;
        ScreenshotShortcutTextBox.Text = _settings.Shortcuts.Screenshot;
        PinShortcutTextBox.Text = _settings.Shortcuts.PinClipboard;
        DesktopShortcutTextBox.Text = _settings.Shortcuts.ShowDesktop;
        ScreenshotHint.Text = _settings.Shortcuts.Screenshot;
        PinHint.Text = _settings.Shortcuts.PinClipboard;
        DesktopHint.Text = _settings.Shortcuts.ShowDesktop;
    }

    private void ScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        _ = BeginScreenshotAsync();
    }

    private void PinClipboardButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        PinClipboardContent();
    }

    private void ShowDesktopButton_Click(object sender, RoutedEventArgs e)
    {
        _ = ShowDesktopAsync();
    }

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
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
