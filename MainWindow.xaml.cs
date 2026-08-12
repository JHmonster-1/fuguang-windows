using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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

    private static readonly HashSet<string> SupportedBindingKeys =
    [
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=",
        "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P",
        "A", "S", "D", "F", "G", "H", "J", "K", "L",
        "Z", "X", "C", "V", "B", "N", "M"
    ];

    private readonly SettingsService _settingsService = new();
    private readonly AppSettings _settings;
    private readonly bool _diagnosticsMode;
    private readonly DispatcherTimer _outsideClickMonitor;
    private HotkeyService? _hotkeyService;
    private Forms.NotifyIcon? _trayIcon;
    private bool _allowClose;
    private bool _isSelectingScreenshot;
    private bool _isBindingPopupOpen;
    private bool _isEditingBinding;
    private string? _selectedBindingKey;
    private string _selectedFunctionId = FunctionIds.Screenshot;
    private string _selectedColorTheme = BindingColorThemes.Violet;
    private bool _folderPickerOpenedForCurrentPopup;
    private DateTime _suppressAutoHideUntilUtc;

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

        _hotkeyService?.Dispose();
        _trayIcon?.Dispose();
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
        menu.Items.Add("区域截图", null, (_, _) => Dispatcher.InvokeAsync(BeginScreenshotAsync));
        menu.Items.Add("钉住剪贴板", null, (_, _) => Dispatcher.Invoke(PinClipboardContent));
        menu.Items.Add("回到桌面", null, (_, _) => Dispatcher.InvokeAsync(ShowDesktopAsync));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "即用技术 Spike",
            Icon = LoadBrandTrayIcon() ?? SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowPanel);
    }

    private static System.Drawing.Icon? LoadBrandTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/Brand/jiyong-logo-64.png"));
            if (resource is null)
            {
                return null;
            }

            using var source = new Bitmap(resource.Stream);
            var visibleBounds = GetVisibleBounds(source);
            using var trayBitmap = new Bitmap(
                64,
                64,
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
                    new System.Drawing.Rectangle(1, 1, 62, 62),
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
            DiagnosticLog.Write($"加载即用品牌托盘图标失败，使用系统默认图标：{error.Message}");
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
        var panelKeyErrors = _hotkeyService?.RegisterPanelKeys(bindings) ?? [];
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
                    _trayIcon?.ShowBalloonTip(1200, "即用", "截图已复制到剪贴板。按钉图快捷键即可固定到桌面。", Forms.ToolTipIcon.Info);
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

    private async Task ExecuteFunctionAsync(string functionId)
    {
        switch (functionId)
        {
            case FunctionIds.PinClipboard:
                _hotkeyService?.UnregisterPanelKeys();
                Hide();
                PinClipboardContent();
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
        if (binding.FunctionId == FunctionIds.OpenFolder)
        {
            OpenFolder(binding);
            return;
        }

        await ExecuteFunctionAsync(binding.FunctionId);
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
            FunctionIds.PinClipboard => FunctionIds.PinClipboard,
            FunctionIds.ShowDesktop => FunctionIds.ShowDesktop,
            FunctionIds.OpenFolder => FunctionIds.OpenFolder,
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
        return string.Equals(
            modifier,
            CtrlShiftModifier,
            StringComparison.OrdinalIgnoreCase)
            ? CtrlShiftModifier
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
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        var bindings = GetFunctionBindings();
        CtrlModifierButton.Tag = modifier == CtrlModifier ? "Active" : null;
        CtrlShiftModifierButton.Tag = modifier == CtrlShiftModifier ? "Active" : null;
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

        if (_isBindingPopupOpen && e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseBindingPopups();
            return;
        }

        if (_isBindingPopupOpen)
        {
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
        BoundPopupKeyContent.ContentTemplate = binding.FunctionId == FunctionIds.OpenFolder
            ? (DataTemplate)FindResource("FolderPopupKeyContentTemplate")
            : GetFunctionTemplate(binding.FunctionId);
        BoundPopupFunctionNameText.Text = GetBindingName(binding);
        BoundPopupBindingTypeText.Text = binding.FunctionId == FunctionIds.OpenFolder
            ? "文件夹"
            : "工具";
        BoundPopupFunctionDescriptionText.Text = GetBindingDescription(binding);
        var bindingBrush = GetBindingBrush(binding.ColorTheme);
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

    private void UnboundToolButton_Click(object sender, RoutedEventArgs e)
    {
        OpenToolSettingsPopup(isEditing: false);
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
            && FindBinding(_selectedBindingKey) is { FunctionId: FunctionIds.OpenFolder })
        {
            OpenFolderSettingsPopup(isEditing: true);
            return;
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
                button.Background = GetBindingBrush(binding.ColorTheme);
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
            FunctionIds.PinClipboard => "PinClipboardKeyContentTemplate",
            FunctionIds.ShowDesktop => "ShowDesktopKeyContentTemplate",
            FunctionIds.OpenFolder => "FolderKeyContentTemplate",
            _ => "ScreenshotKeyContentTemplate"
        };
        return (DataTemplate)FindResource(resourceName);
    }

    private static string GetFunctionName(string functionId)
    {
        return functionId switch
        {
            FunctionIds.PinClipboard => "钉图",
            FunctionIds.ShowDesktop => "返回桌面",
            _ => "截图"
        };
    }

    private static string GetFunctionDescription(string functionId)
    {
        return functionId switch
        {
            FunctionIds.PinClipboard => "钉住剪贴板内容",
            FunctionIds.ShowDesktop => "快速回到桌面",
            _ => "区域截图"
        };
    }

    private static object GetBindingContent(FunctionKeyBinding binding)
    {
        return binding.FunctionId == FunctionIds.OpenFolder
            ? binding
            : binding.Key;
    }

    private static string GetBindingName(FunctionKeyBinding binding)
    {
        return binding.FunctionId == FunctionIds.OpenFolder
            ? string.IsNullOrWhiteSpace(binding.DisplayName) ? "文件夹" : binding.DisplayName
            : GetFunctionName(binding.FunctionId);
    }

    private static string GetBindingDescription(FunctionKeyBinding binding)
    {
        return binding.FunctionId == FunctionIds.OpenFolder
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
        if (sender is not Button { CommandParameter: string requestedModifier })
        {
            return;
        }

        var modifier = NormalizeLauncherModifier(requestedModifier);
        if (string.Equals(
                _settings.Shortcuts.LauncherModifier,
                modifier,
                StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = $"当前已使用 {modifier} + 对应键位";
            return;
        }

        _settings.Shortcuts.LauncherModifier = modifier;
        ApplyLauncherBindings();
        ApplySettingsToForm();
        var errors = RegisterConfiguredHotkeys();
        if (errors.Count == 0)
        {
            StatusText.Text = $"已切换为 {modifier} + 对应键位";
        }
        DiagnosticLog.Write(
            errors.Count == 0
                ? $"修饰键已切换为 {modifier}。"
                : $"修饰键切换为 {modifier} 后存在注册失败：{string.Join("；", errors)}");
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

    private void ExitApplication()
    {
        _allowClose = true;
        Close();
        Application.Current.Shutdown();
    }

    private static void ShowError(string message)
    {
        MessageBox.Show(message, "即用技术 Spike", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr iconHandle);

}
