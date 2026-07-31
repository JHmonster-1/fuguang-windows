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
    private HotkeyService? _hotkeyService;
    private Forms.NotifyIcon? _trayIcon;
    private bool _allowClose;
    private bool _isSelectingScreenshot;
    private bool _isBindingPopupOpen;
    private bool _isEditingBinding;
    private string? _selectedBindingKey;
    private string _selectedColorTheme = BindingColorThemes.Violet;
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
            && !_isBindingPopupOpen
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
            if (HotkeyService.IsScreenshotHotkey(hotkeyId))
            {
                await BeginScreenshotAsync();
                return;
            }

            switch (hotkeyId)
            {
                case HotkeyService.OpenPanelId:
                    ShowPanel();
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
        var screenshotKeys = GetScreenshotKeys();
        var panelKeyErrors = _hotkeyService?.RegisterPanelKeys(screenshotKeys) ?? [];
        if (panelKeyErrors.Count > 0)
        {
            StatusText.Text = "面板单键注册失败：" + string.Join("；", panelKeyErrors);
            DiagnosticLog.Write(StatusText.Text);
        }
        else
        {
            DiagnosticLog.Write(
                $"面板单键 {string.Join(" / ", screenshotKeys)} / D / P 注册成功。");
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
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        var changed = NormalizeFunctionBindings();
        var screenshotKeys = GetScreenshotKeys();
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.LauncherModifier,
            modifier,
            value => _settings.Shortcuts.LauncherModifier = value);

        var primaryScreenshotShortcut = screenshotKeys.Count > 0
            ? BuildLauncherShortcut(modifier, screenshotKeys[0])
            : string.Empty;
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.Screenshot,
            primaryScreenshotShortcut,
            value => _settings.Shortcuts.Screenshot = value);
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.ShowDesktop,
            BuildLauncherShortcut(
                modifier,
                _settings.FunctionBindings.ShowDesktopKey),
            value => _settings.Shortcuts.ShowDesktop = value);
        changed |= SetShortcutIfDifferent(
            _settings.Shortcuts.PinClipboard,
            BuildLauncherShortcut(
                modifier,
                _settings.FunctionBindings.PinClipboardKey),
            value => _settings.Shortcuts.PinClipboard = value);

        if (changed)
        {
            _settingsService.Save(_settings);
            DiagnosticLog.Write(
                $"浮光面板截图快捷键已更新为 {string.Join("、", screenshotKeys.Select(key => FormatLauncherShortcut(modifier, key)))}。");
        }
    }

    private bool NormalizeFunctionBindings()
    {
        var changed = false;
        var bindings = _settings.FunctionBindings;
        if (!string.IsNullOrWhiteSpace(bindings.ScreenshotKey))
        {
            var legacyKey = NormalizeBindingKey(bindings.ScreenshotKey, "S");
            bindings.Items =
            [
                new()
                {
                    Key = legacyKey,
                    FunctionId = FunctionIds.Screenshot,
                    ColorTheme = BindingColorThemes.Violet
                }
            ];
            bindings.ScreenshotKey = null;
            changed = true;
        }

        bindings.Items ??= [];
        var normalizedItems = new List<FunctionKeyBinding>();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in bindings.Items)
        {
            if (!string.Equals(
                    binding.FunctionId,
                    FunctionIds.Screenshot,
                    StringComparison.OrdinalIgnoreCase))
            {
                changed = true;
                continue;
            }

            var key = NormalizeBindingKey(binding.Key, string.Empty);
            if (string.IsNullOrEmpty(key)
                || key is "D" or "P"
                || !usedKeys.Add(key))
            {
                changed = true;
                continue;
            }

            var colorTheme = NormalizeColorTheme(binding.ColorTheme);
            if (!string.Equals(binding.Key, key, StringComparison.Ordinal)
                || !string.Equals(binding.ColorTheme, colorTheme, StringComparison.Ordinal))
            {
                changed = true;
            }

            normalizedItems.Add(
                new FunctionKeyBinding
                {
                    Key = key,
                    FunctionId = FunctionIds.Screenshot,
                    ColorTheme = colorTheme
                });
        }

        if (changed || normalizedItems.Count != bindings.Items.Count)
        {
            bindings.Items = normalizedItems;
        }

        return changed;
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
            GetScreenshotShortcuts());
        StatusText.Text = errors.Count == 0
            ? "全局快捷键注册成功。"
            : "部分快捷键注册失败：" + string.Join("；", errors);
        return errors;
    }

    private void ApplySettingsToForm()
    {
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        var screenshotKeys = GetScreenshotKeys();
        CtrlModifierButton.Tag = modifier == CtrlModifier ? "Active" : null;
        CtrlShiftModifierButton.Tag = modifier == CtrlShiftModifier ? "Active" : null;
        BindingCountText.Text = $"· {screenshotKeys.Count + 2} 个绑定";
        ApplyKeyBindingsToForm();
        StatusText.Text =
            screenshotKeys.Count == 0
                ? "截图当前没有快捷键；点击未绑定键位添加"
                : $"截图已绑定 {string.Join("、", screenshotKeys.Select(key => FormatLauncherShortcut(modifier, key)))}";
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

        if (Keyboard.Modifiers != ModifierKeys.None
            || TryGetDisplayKey(e.Key) is not { } key)
        {
            return;
        }

        if (FindScreenshotBinding(key) is not null)
        {
            e.Handled = true;
            DiagnosticLog.Write($"面板内按下 {key}，执行区域截图。");
            await BeginScreenshotAsync();
            return;
        }

        switch (key)
        {
            case "D":
                e.Handled = true;
                DiagnosticLog.Write("面板内按下 D，执行回到桌面。");
                await ShowDesktopAsync();
                break;
            case "P":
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
        if (sender is not Button button
            || button.Tag is not string key)
        {
            return;
        }

        if (FindScreenshotBinding(key) is { } binding)
        {
            ShowBoundBindingPopup(button, binding);
            return;
        }

        switch (key)
        {
            case "D":
                await ShowDesktopAsync();
                break;
            case "P":
                _hotkeyService?.UnregisterPanelKeys();
                Hide();
                PinClipboardContent();
                break;
            default:
                ShowUnboundBindingPopup(button, key);
                break;
        }
    }

    private void ShowUnboundBindingPopup(Button placementTarget, string key)
    {
        CloseBindingPopups();
        _selectedBindingKey = key;
        _isEditingBinding = false;
        UnboundBindingPopup.PlacementTarget = placementTarget;
        UnboundBindingPopup.IsOpen = true;
        _isBindingPopupOpen = true;
        StatusText.Text = $"{key} 键未绑定；请选择绑定类型";
    }

    private void ShowBoundBindingPopup(
        Button placementTarget,
        FunctionKeyBinding binding)
    {
        CloseBindingPopups();
        _selectedBindingKey = binding.Key;
        _isEditingBinding = true;
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        BoundPopupShortcutText.Text =
            FormatLauncherShortcut(modifier, binding.Key);
        BoundPopupKeyContent.Content = binding.Key;
        var bindingBrush = GetBindingBrush(binding.ColorTheme);
        if (BoundPopupKeyContent.Parent is Border keyBorder)
        {
            keyBorder.Background = bindingBrush;
        }

        BoundBindingPopup.PlacementTarget = placementTarget;
        BoundBindingPopup.IsOpen = true;
        _isBindingPopupOpen = true;
        StatusText.Text = $"{binding.Key} 键已绑定截图";
    }

    private void UnboundToolButton_Click(object sender, RoutedEventArgs e)
    {
        OpenToolSettingsPopup(isEditing: false);
    }

    private void EditBoundFunction_Click(object sender, RoutedEventArgs e)
    {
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
        var binding = FindScreenshotBinding(_selectedBindingKey);
        _isEditingBinding = isEditing && binding is not null;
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

        UnboundBindingPopup.IsOpen = false;
        BoundBindingPopup.IsOpen = false;
        ToolSettingsPopup.PlacementTarget = placementTarget;
        ToolSettingsPopup.IsOpen = true;
        _isBindingPopupOpen = true;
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

        var existingBinding = FindScreenshotBinding(_selectedBindingKey);
        var oldColorTheme = existingBinding?.ColorTheme;
        if (existingBinding is null)
        {
            existingBinding = new FunctionKeyBinding
            {
                Key = _selectedBindingKey,
                FunctionId = FunctionIds.Screenshot,
                ColorTheme = _selectedColorTheme
            };
            _settings.FunctionBindings.Items.Add(existingBinding);
        }
        else
        {
            existingBinding.ColorTheme = _selectedColorTheme;
        }

        ApplyLauncherBindings();
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        var globalErrors = RegisterConfiguredHotkeys();
        if (HasScreenshotRegistrationError(globalErrors))
        {
            if (oldColorTheme is null)
            {
                _settings.FunctionBindings.Items.Remove(existingBinding);
            }
            else
            {
                existingBinding.ColorTheme = oldColorTheme;
            }

            ApplyLauncherBindings();
            _settingsService.Save(_settings);
            ApplySettingsToForm();
            RegisterConfiguredHotkeys();
            _hotkeyService?.RegisterPanelKeys(GetScreenshotKeys());
            ToolSettingsPopup.IsOpen = true;
            _isBindingPopupOpen = true;
            StatusText.Text =
                $"{BindingSettingsShortcutText.Text} 注册失败或已被占用，请更换键位";
            return;
        }

        var panelErrors = _hotkeyService?.RegisterPanelKeys(GetScreenshotKeys()) ?? [];
        CloseBindingPopups();
        StatusText.Text = panelErrors.Count == 0
            ? $"已保存截图绑定 {BindingSettingsShortcutText.Text}"
            : $"绑定已保存；面板单键注册失败：{string.Join("；", panelErrors)}";
    }

    private async void LaunchBoundFunction_Click(object sender, RoutedEventArgs e)
    {
        CloseBindingPopups();
        await BeginScreenshotAsync();
    }

    private void DeleteBoundFunction_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBindingKey is null
            || FindScreenshotBinding(_selectedBindingKey) is not { } binding)
        {
            return;
        }

        _settings.FunctionBindings.Items.Remove(binding);
        ApplyLauncherBindings();
        _settingsService.Save(_settings);
        ApplySettingsToForm();
        RegisterConfiguredHotkeys();
        _hotkeyService?.RegisterPanelKeys(GetScreenshotKeys());
        var deletedKey = _selectedBindingKey;
        CloseBindingPopups();
        StatusText.Text = $"已删除 {deletedKey} 键的截图快捷键";
        DiagnosticLog.Write($"已删除截图快捷键 {deletedKey}。");
    }

    private void CloseBindingPopups_Click(object sender, RoutedEventArgs e)
    {
        CloseBindingPopups();
    }

    private void BindingPopup_Closed(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(
            () => _isBindingPopupOpen =
                UnboundBindingPopup.IsOpen
                || ToolSettingsPopup.IsOpen
                || BoundBindingPopup.IsOpen,
            DispatcherPriority.Background);
    }

    private void CloseBindingPopups()
    {
        UnboundBindingPopup.IsOpen = false;
        ToolSettingsPopup.IsOpen = false;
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

            if (FindScreenshotBinding(key) is { } binding)
            {
                button.Style = (Style)FindResource("BoundKeyStyle");
                button.Background = GetBindingBrush(binding.ColorTheme);
                button.ContentTemplate =
                    (DataTemplate)FindResource("ScreenshotKeyContentTemplate");
                button.ToolTip =
                    $"区域截图（{FormatLauncherShortcut(modifier, key)}），点击可重新绑定";
            }
            else if (key == _settings.FunctionBindings.ShowDesktopKey)
            {
                button.ToolTip =
                    $"回到桌面（{FormatLauncherShortcut(modifier, key)}）";
            }
            else if (key == _settings.FunctionBindings.PinClipboardKey)
            {
                button.ToolTip =
                    $"钉住剪贴板（{FormatLauncherShortcut(modifier, key)}）";
            }
        }
    }

    private FunctionKeyBinding? FindScreenshotBinding(string key)
    {
        return _settings.FunctionBindings.Items.FirstOrDefault(
            binding =>
                string.Equals(
                    binding.FunctionId,
                    FunctionIds.Screenshot,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    binding.Key,
                    key,
                    StringComparison.OrdinalIgnoreCase));
    }

    private List<string> GetScreenshotKeys()
    {
        return _settings.FunctionBindings.Items
            .Where(
                binding => string.Equals(
                    binding.FunctionId,
                    FunctionIds.Screenshot,
                    StringComparison.OrdinalIgnoreCase))
            .Select(binding => binding.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private List<string> GetScreenshotShortcuts()
    {
        var modifier = NormalizeLauncherModifier(_settings.Shortcuts.LauncherModifier);
        return GetScreenshotKeys()
            .Select(key => BuildLauncherShortcut(modifier, key))
            .ToList();
    }

    private System.Windows.Media.Brush GetBindingBrush(string? colorTheme)
    {
        var resourceName = NormalizeColorTheme(colorTheme) + "Gradient";
        return (System.Windows.Media.Brush)FindResource(resourceName);
    }

    private static bool HasScreenshotRegistrationError(
        IEnumerable<string> errors)
    {
        return errors.Any(
            error => error.StartsWith("区域截图", StringComparison.Ordinal));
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
