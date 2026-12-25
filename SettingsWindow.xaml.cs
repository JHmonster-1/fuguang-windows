using System.Globalization;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Input;
using Jiyong.Spike.Models;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class SettingsWindow : Window
{
    internal event Action? ClipboardHistorySettingsChanged;
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly IpadInputService _ipadInput;
    private UniversalControl.App.BridgeController? _displayedIpad;
    private bool _updatingIpad, _ipadBusy, _settingsClosed;
    private string? _ipadError;
    private readonly VolcengineImageTranslationService _imageTranslationService = new();
    private bool _isReady;
    private bool _restoringTranslationLanguage;
    private bool _isRevertingStartupToggle;

    internal SettingsWindow(
        AppSettings settings,
        SettingsService settingsService,
        IpadInputService ipadInput,
        bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }
        _settings = settings;
        _settingsService = settingsService;
        ClipboardHistoryEnabledInput.IsChecked = _settings.ClipboardHistoryEnabled;
        ClipboardCapacityInput.Text = Math.Clamp(_settings.ClipboardHistoryCapacityMb, 1, ClipboardHistoryStore.MaximumCapacityMb)
            .ToString(CultureInfo.InvariantCulture);
        StickyNoteLimitInput.Text = Math.Clamp(_settings.StickyNoteLimit, 1, StickyNoteStore.MaximumLimit).ToString(CultureInfo.InvariantCulture);
        _ipadInput = ipadInput;
        IpadComputerName.Text = $"这台电脑：{Environment.MachineName}";
        _ipadInput.Changed += IpadStateChanged;
        Closed += (_, _) =>
        {
            _settingsClosed = true;
            _ipadInput.Changed -= IpadStateChanged;
        };
        RefreshIpadSettings();

        var startupEnabled = StartupService.IsEnabled();
        if (_settings.General.StartWithWindows != startupEnabled)
        {
            _settings.General.StartWithWindows = startupEnabled;
            _settingsService.Save(_settings);
        }

        StartWithWindowsToggle.IsChecked = _settings.General.StartWithWindows;
        HideAfterStartupToggle.IsChecked = _settings.General.HideWindowAfterStartup;
        foreach (var language in VolcengineImageTranslationClient.TargetLanguages)
            TranslationTargetLanguageInput.Items.Add(new ComboBoxItem { Tag = language.Code, Content = language.Name });
        TranslationTargetLanguageInput.SelectedValue =
            VolcengineImageTranslationClient.NormalizeTarget(_settings.Screenshot.TranslationTargetLanguage);
        RefreshTranslationCredentialState();
        LoadSnipSettings();
        LoadEverythingSettings();
        ApplyModifierVisuals();
        _isReady = true;
    }

    private void GeneralTabButton_Click(object sender, RoutedEventArgs e) => SelectTab(GeneralTabButton);

    private void ScreenshotTabButton_Click(object sender, RoutedEventArgs e) => ShowScreenshotSettings();

    public void ShowScreenshotSettings() => SelectTab(ScreenshotTabButton);

    private void EverythingTabButton_Click(object sender, RoutedEventArgs e) => SelectTab(EverythingTabButton);

    private void IpadTabButton_Click(object sender, RoutedEventArgs e) => ShowIpadSettings();

    internal void ShowIpadSettings() => SelectTab(IpadTabButton);

    private void StickyNoteTabButton_Click(object sender, RoutedEventArgs e) => SelectTab(StickyNoteTabButton);

    private void SaveStickyNoteLimit_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(StickyNoteLimitInput.Text.Trim(), out var limit)
            || limit < 1 || limit > StickyNoteStore.MaximumLimit)
        {
            StickyNoteSettingsStatus.Text = $"请输入 1 到 {StickyNoteStore.MaximumLimit} 之间的整数。";
            return;
        }

        var previous = _settings.StickyNoteLimit;
        _settings.StickyNoteLimit = limit;
        try
        {
            SaveSettings("便签保存数量");
            StickyNoteSettingsStatus.Text = "已保存，下次新建便签时生效。";
        }
        catch (Exception error)
        {
            _settings.StickyNoteLimit = previous;
            DiagnosticLog.Write($"保存便签设置失败：{error.GetType().Name}。");
            StickyNoteSettingsStatus.Text = "保存失败，请重试。";
        }
    }

    private void ClipboardHistoryTab_Click(object sender, RoutedEventArgs e) => SelectTab(ClipboardHistoryTabButton);

    private void ClipboardHistoryEnabled_Click(object sender, RoutedEventArgs e)
    {
        var previous = _settings.ClipboardHistoryEnabled;
        _settings.ClipboardHistoryEnabled = ClipboardHistoryEnabledInput.IsChecked == true;
        try
        {
            SaveSettings("剪贴板历史开关");
        }
        catch (Exception error)
        {
            _settings.ClipboardHistoryEnabled = previous;
            ClipboardHistoryEnabledInput.IsChecked = previous;
            DiagnosticLog.Write($"保存剪贴板开关失败：{error.GetType().Name}。");
            ClipboardSettingsStatus.Text = "保存失败，请重试。";
            return;
        }

        ClipboardHistorySettingsChanged?.Invoke();
        ClipboardSettingsStatus.Text = _settings.ClipboardHistoryEnabled ? "已启用" : "已关闭";
    }

    private void SaveClipboardHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ClipboardCapacityInput.Text.Trim(), out var capacity)
            || capacity < 1 || capacity > ClipboardHistoryStore.MaximumCapacityMb)
        {
            ClipboardSettingsStatus.Text = $"请输入 1 到 {ClipboardHistoryStore.MaximumCapacityMb} 之间的整数。";
            return;
        }

        var previousCapacity = _settings.ClipboardHistoryCapacityMb;
        try
        {
            _settings.ClipboardHistoryCapacityMb = capacity;
            SaveSettings("剪贴板历史容量");
        }
        catch (Exception error)
        {
            _settings.ClipboardHistoryCapacityMb = previousCapacity;
            DiagnosticLog.Write($"保存剪贴板设置失败：{error.GetType().Name}。");
            ClipboardSettingsStatus.Text = "保存失败，请重试。";
            return;
        }
        ClipboardHistorySettingsChanged?.Invoke();
        ClipboardSettingsStatus.Text = "已保存";
    }

    private void SelectTab(Button active)
    {
        ClipboardHistorySettingsPanel.Visibility = active == ClipboardHistoryTabButton ? Visibility.Visible : Visibility.Collapsed;
        ClipboardHistoryTabButton.Tag = active == ClipboardHistoryTabButton ? "Active" : null;
        GeneralSettingsPanel.Visibility = active == GeneralTabButton ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotSettingsPanel.Visibility = active == ScreenshotTabButton ? Visibility.Visible : Visibility.Collapsed;
        EverythingSettingsPanel.Visibility = active == EverythingTabButton ? Visibility.Visible : Visibility.Collapsed;
        StickyNoteSettingsPanel.Visibility = active == StickyNoteTabButton ? Visibility.Visible : Visibility.Collapsed;
        StickyNoteTabButton.Tag = active == StickyNoteTabButton ? "Active" : null;
        IpadSettingsPanel.Visibility = active == IpadTabButton ? Visibility.Visible : Visibility.Collapsed;
        IpadTabButton.Tag = active == IpadTabButton ? "Active" : null;
        GeneralTabButton.Tag = active == GeneralTabButton ? "Active" : null;
        ScreenshotTabButton.Tag = active == ScreenshotTabButton ? "Active" : null;
        EverythingTabButton.Tag = active == EverythingTabButton ? "Active" : null;
    }

    private void LoadSnipSettings()
    {
        try
        {
            SelectOption(SnipDetect, SnipLiteSettingsService.Read("detect", "controls"));
            SelectOption(SnipTheme, SnipLiteSettingsService.Read("theme", "auto"));
            SnipAlsoSave.IsChecked = SnipLiteSettingsService.Read("also_save", "0") == "1";
            SnipSaveDirectory.Text = SnipLiteSettingsService.Read("save_dir",
                SnipLiteSettingsService.Read("quick_dir"));
            SnipAppName.IsChecked = SnipLiteSettingsService.Read("app_name", "0") == "1";
            SnipPinTop.IsChecked = SnipLiteSettingsService.Read("pin_top", "1") == "1";
            SnipColorHex.IsChecked = SnipLiteSettingsService.Read("color_hex", "1") == "1";
            SelectOption(SnipRecordFormat, SnipLiteSettingsService.Read("rec_format", "mp4"));
            SnipRecordBorder.IsChecked = SnipLiteSettingsService.Read("rec_border", "1") == "1";
            SnipRecordDirectory.Text = SnipLiteSettingsService.Read("rec_dir");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"读取截图设置失败：{error.GetType().Name}。");
            SnipSettingsStatus.Text = "无法读取截图设置。";
        }
    }

    private static void SelectOption(ComboBox control, string value)
    {
        control.SelectedValue = value.ToLowerInvariant();
        if (control.SelectedIndex < 0)
        {
            control.SelectedIndex = 0;
        }
    }

    private void BrowseSnipSave_Click(object sender, RoutedEventArgs e) => BrowseDirectory(SnipSaveDirectory);

    private void BrowseSnipRecord_Click(object sender, RoutedEventArgs e) => BrowseDirectory(SnipRecordDirectory);

    private void BrowseDirectory(TextBox field)
    {
        var dialog = new OpenFolderDialog { Title = "选择保存目录" };
        if (Directory.Exists(field.Text))
        {
            dialog.InitialDirectory = field.Text;
        }
        if (dialog.ShowDialog(this) == true)
        {
            field.Text = dialog.FolderName;
        }
    }

    private static string ReadSaveDirectory(TextBox field)
    {
        var path = field.Text.Trim();
        if (path.Length >= 260 || (path.Length > 0 && !Directory.Exists(path)))
        {
            throw new ArgumentException("请选择有效的保存目录，或留空使用默认目录。");
        }
        return path;
    }

    private async void SaveSnipSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var changes = new Dictionary<string, string>
            {
                ["detect"] = (string?)SnipDetect.SelectedValue ?? "controls",
                ["theme"] = (string?)SnipTheme.SelectedValue ?? "auto",
                ["also_save"] = SnipAlsoSave.IsChecked == true ? "1" : "0",
                ["save_dir"] = ReadSaveDirectory(SnipSaveDirectory),
                ["app_name"] = SnipAppName.IsChecked == true ? "1" : "0",
                ["pin_top"] = SnipPinTop.IsChecked == true ? "1" : "0",
                ["color_hex"] = SnipColorHex.IsChecked == true ? "1" : "0",
                ["rec_format"] = (string?)SnipRecordFormat.SelectedValue ?? "mp4",
                ["rec_border"] = SnipRecordBorder.IsChecked == true ? "1" : "0",
                ["rec_dir"] = ReadSaveDirectory(SnipRecordDirectory)
            };
            SnipLiteSettingsService.Save(changes);
            await SnipLiteSettingsService.ReloadRunningAsync();
            SnipSettingsStatus.Text = "截图设置已保存。";
        }
        catch (ArgumentException error)
        {
            SnipSettingsStatus.Text = error.Message;
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存截图设置失败：{error.GetType().Name}。");
            SnipSettingsStatus.Text = "无法保存截图设置，请重试。";
        }
    }

    private void LoadEverythingSettings()
    {
        var settings = _settings.Everything;
        EverythingMatchPath.IsChecked = settings.MatchPath;
        EverythingMatchCase.IsChecked = settings.MatchCase;
        EverythingMatchWholeWord.IsChecked = settings.MatchWholeWord;
        EverythingMaxResults.SelectedValue = settings.MaxResults.ToString(CultureInfo.InvariantCulture);
        if (EverythingMaxResults.SelectedIndex < 0)
        {
            EverythingMaxResults.SelectedValue = "50";
        }
    }

    private void SaveEverythingSettings_Click(object sender, RoutedEventArgs e)
    {
        var previous = _settings.Everything;
        _settings.Everything = new EverythingSettings
        {
            MatchPath = EverythingMatchPath.IsChecked == true,
            MatchCase = EverythingMatchCase.IsChecked == true,
            MatchWholeWord = EverythingMatchWholeWord.IsChecked == true,
            MaxResults = int.Parse((string?)EverythingMaxResults.SelectedValue ?? "50", CultureInfo.InvariantCulture)
        };
        try
        {
            SaveSettings("文件搜索");
            EverythingSettingsStatus.Text = "搜索设置已保存。";
        }
        catch (Exception error)
        {
            _settings.Everything = previous;
            DiagnosticLog.Write($"保存文件搜索设置失败：{error.GetType().Name}。");
            EverythingSettingsStatus.Text = "无法保存搜索设置，请重试。";
        }
    }

    private void IpadStateChanged()
    {
        if (!_settingsClosed && !Dispatcher.HasShutdownStarted)
        {
            Dispatcher.BeginInvoke(RefreshIpadSettings);
        }
    }

    private sealed record IpadPeerOption(string Id, string Name, string Readiness)
    {
        public override string ToString() => $"{Name} · {Readiness}";
    }

    private void RefreshIpadSettings()
    {
        if (_settingsClosed)
        {
            return;
        }

        var controller = _ipadInput.Controller;
        var busy = _ipadBusy || controller?.Busy == true;
        var peers = controller?.Transport.Peers() ?? [];
        var options = peers.Select(peer => new IpadPeerOption(peer.Id, peer.Name, peer.Readiness))
            .Concat(_ipadInput.PairedPeers
                .Where(device => !peers.Any(peer => string.Equals(peer.Id, device.Id, StringComparison.OrdinalIgnoreCase)))
                .Select(device => new IpadPeerOption(device.Id, device.Name, "Windows 已记录配对，等待键鼠连接")))
            .ToArray();
        var selectedOption = options.FirstOrDefault(device =>
            string.Equals(device.Id, controller?.SelectedPeerId, StringComparison.OrdinalIgnoreCase));
        var selected = peers.FirstOrDefault(peer =>
            string.Equals(peer.Id, selectedOption?.Id, StringComparison.OrdinalIgnoreCase));
        var remote = controller?.Router.IsRemote == true;

        _updatingIpad = true;
        try
        {
            // Replacing ItemsSource while the menu is open can interrupt a user's selection.
            if (!IpadPeers.IsDropDownOpen)
            {
                if (IpadPeers.ItemsSource is not IEnumerable<IpadPeerOption> shown
                    || !shown.SequenceEqual(options))
                {
                    IpadPeers.ItemsSource = options;
                }
                IpadPeers.SelectedValue = selectedOption?.Id;
                IpadPeerPlaceholder.Visibility = selectedOption is null ? Visibility.Visible : Visibility.Collapsed;
                IpadPeerPlaceholder.Text = options.Length == 0 ? "未发现设备" : "选择已配对的设备";
            }
            if (_displayedIpad != controller)
            {
                _displayedIpad = controller;
                IpadEdgeEnabled.IsChecked = controller?.Settings.AutoSwitch == true;
                IpadEdge.SelectedValue = controller?.Settings.Edge.ToString() ?? "Right";
                IpadSensitivity.Value = controller?.Settings.MouseSensitivity ?? 1;
            }
        }
        finally
        {
            _updatingIpad = false;
        }

        IpadCheckButton.IsEnabled = !busy;
        IpadStartButton.IsEnabled = !busy && controller is null;
        IpadStopButton.IsEnabled = !busy && controller is not null;
        IpadRefreshButton.IsEnabled = !busy && controller is not null;
        if (!IpadPeers.IsDropDownOpen)
        {
            IpadPeers.IsEnabled = !busy && options.Length > 0;
        }
        IpadSwitchButton.IsEnabled = !busy && (remote || selected?.Ready == true);
        IpadSwitchButton.Content = remote ? "返回 Windows" : "切换到 iPad";
        IpadSaveButton.IsEnabled = !busy && controller is not null;
        IpadEdgeEnabled.IsEnabled = IpadSaveButton.IsEnabled;
        IpadEdge.IsEnabled = IpadSaveButton.IsEnabled;
        IpadSensitivity.IsEnabled = IpadSaveButton.IsEnabled;
        IpadConnectionStatus.Text = _ipadError ?? (controller switch
        {
            null => "先点「开始配对」，再从 iPad 发起配对。若这台 iPad 已经配对，可以直接连接电脑。",
            _ when !controller.Transport.Publishing || remote => controller.Message,
            _ when options.Length == 0 =>
                "正在广播。请在 iPad 的蓝牙设置中点电脑名称，并完成 iPad 和 Windows 上出现的配对提示。",
            _ when selectedOption is null =>
                "请从列表中选择要控制的 iPad。如果两端仍有配对提示，请先完成确认。",
            _ when selected?.Ready == true =>
                "键鼠通道已就绪。现在可以切换到 iPad。",
            _ when selected is { Paired: false } =>
                "配对尚未完成。请查看 Windows 的蓝牙通知和 iPad 的配对弹窗，完成两端确认。",
            _ when selected is { Suspended: true } =>
                "iPad 暂停了键鼠连接。请解锁 iPad，等键鼠通道恢复。",
            _ =>
                "还在等待键鼠连接。请确认两端没有待处理的配对提示，并在 iPad 的蓝牙设置中确认电脑显示「已连接」。"
        });
        IpadChannelStatus.Visibility = selectedOption is null ? Visibility.Collapsed : Visibility.Visible;
        IpadChannelStatus.Text = $"键盘：{(selected?.Keyboard == true ? "已就绪" : "等待连接")}　"
            + $"鼠标：{(selected?.Mouse == true ? "已就绪" : "等待连接")}";
        if (controller is not null)
        {
            var toggle = selected is not null && controller.Settings.IPadShortcutsEnabled
                && controller.Transport.CanToggleKeyboard(selected.Id);
            IpadHotkeyHelp.Text = $"{controller.ActivationShortcut}  ·  {controller.ReturnShortcutText}"
                + (toggle ? "\n控制设备时按 F8 显示或隐藏屏幕键盘" : "");
        }
    }

    private async Task RunIpadActionAsync(Func<Task> operation)
    {
        if (_ipadBusy)
        {
            return;
        }

        _ipadBusy = true;
        _ipadError = null;
        RefreshIpadSettings();
        try
        {
            await operation();
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"iPad 键鼠操作失败：{error.GetType().Name}。");
            _ipadError = error.Message;
        }
        finally
        {
            _ipadBusy = false;
            RefreshIpadSettings();
        }
    }

    private async void CheckIpadAdapter_Click(object sender, RoutedEventArgs e) =>
        await RunIpadActionAsync(async () => _ipadError = await _ipadInput.CheckAdapterAsync());

    private async void StartIpadInput_Click(object sender, RoutedEventArgs e) =>
        await RunIpadActionAsync(_ipadInput.StartAsync);

    private async void StopIpadInput_Click(object sender, RoutedEventArgs e) =>
        await RunIpadActionAsync(_ipadInput.StopAsync);

    private async void RefreshIpadDevices_Click(object sender, RoutedEventArgs e) =>
        await RunIpadActionAsync(_ipadInput.RefreshDevicesAsync);

    private void IpadPeers_DropDownClosed(object? sender, EventArgs e) => IpadStateChanged();

    private async void SwitchIpadInput_Click(object sender, RoutedEventArgs e) =>
        await RunIpadActionAsync(_ipadInput.SwitchAsync);

    private void IpadPeer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isReady && !_updatingIpad)
        {
            _ipadError = null;
            _ipadInput.SelectPeer(IpadPeers.SelectedValue as string);
        }
    }

    private async void SaveIpadInput_Click(object sender, RoutedEventArgs e)
    {
        await RunIpadActionAsync(() =>
        {
            if (_ipadInput.Controller is { } controller)
            {
                var edge = Enum.TryParse<UniversalControl.Core.ScreenEdge>(IpadEdge.SelectedValue as string, out var chosen)
                    ? chosen : UniversalControl.Core.ScreenEdge.Right;
                controller.Save(controller.Settings with
                {
                    AutoSwitch = IpadEdgeEnabled.IsChecked == true,
                    Edge = edge,
                    MouseSensitivity = IpadSensitivity.Value
                });
                IpadSettingsStatus.Text = "键鼠设置已保存。";
            }

            return Task.CompletedTask;
        });
    }

    private void StartWithWindowsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isReady || _isRevertingStartupToggle)
        {
            return;
        }

        var enabled = StartWithWindowsToggle.IsChecked == true;
        try
        {
            StartupService.SetEnabled(enabled);
            _settings.General.StartWithWindows = enabled;
            _settingsService.Save(_settings);
            DiagnosticLog.Write($"开机自动启动设置已更新：{enabled}。");
        }
        catch (Exception error)
        {
            _isRevertingStartupToggle = true;
            StartWithWindowsToggle.IsChecked = !enabled;
            _isRevertingStartupToggle = false;
            MessageBox.Show(
                $"无法更新开机启动设置：{error.Message}",
                "即用",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void HideAfterStartupToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isReady)
        {
            return;
        }

        _settings.General.HideWindowAfterStartup = HideAfterStartupToggle.IsChecked == true;
        SaveSettings("启动后隐藏窗口");
    }

    private void SaveTranslationCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        var appId = TranslationAccessKeyIdTextBox.Text.Trim();
        var appSecret = TranslationSecretAccessKeyPasswordBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
        {
            TranslationCredentialStatusText.Text = "请输入完整的 AK 和 SK。";
            TranslationCredentialStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(255, 153, 153));
            return;
        }

        try
        {
            _imageTranslationService.SaveCredentials(appId, appSecret);
            TranslationSecretAccessKeyPasswordBox.Clear();
            RefreshTranslationCredentialState("配置已安全保存，首次翻译时验证。");
            DiagnosticLog.Write("火山引擎图片翻译凭据已在设置中更新。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存火山引擎图片翻译凭据失败：{error.GetType().Name}。");
            TranslationCredentialStatusText.Text = "保存失败，请稍后重试。";
            TranslationCredentialStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(255, 153, 153));
        }
    }

    private void ClearTranslationCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _imageTranslationService.ClearCredentials();
            TranslationAccessKeyIdTextBox.Clear();
            TranslationSecretAccessKeyPasswordBox.Clear();
            RefreshTranslationCredentialState(_imageTranslationService.HasCredentials
                ? "本地凭据已清除；环境变量仍然生效。"
                : "尚未配置。请填写火山引擎 AK 和 SK。");
            DiagnosticLog.Write("火山引擎图片翻译本地凭据已清除。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"清除火山引擎图片翻译凭据失败：{error.GetType().Name}。");
            TranslationCredentialStatusText.Text = "清除失败，请重试。";
        }
    }

    private void TranslationTargetLanguageInput_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isReady || _restoringTranslationLanguage || TranslationTargetLanguageInput.SelectedValue is not string selected)
            return;

        var previous = VolcengineImageTranslationClient.NormalizeTarget(_settings.Screenshot.TranslationTargetLanguage);
        _settings.Screenshot.TranslationTargetLanguage = VolcengineImageTranslationClient.NormalizeTarget(selected);
        try
        {
            SaveSettings("截图翻译目标语言");
        }
        catch (Exception error)
        {
            _settings.Screenshot.TranslationTargetLanguage = previous;
            _restoringTranslationLanguage = true;
            TranslationTargetLanguageInput.SelectedValue = previous;
            _restoringTranslationLanguage = false;
            DiagnosticLog.Write($"保存截图翻译目标语言失败：{error.GetType().Name}。");
            TranslationCredentialStatusText.Text = "语言保存失败，请重试。";
        }
    }

    private void RefreshTranslationCredentialState(string? statusMessage = null)
    {
        var configured = _imageTranslationService.TryGetConfiguredAccessKeyId(out var appId);
        TranslationAccessKeyIdTextBox.Text = configured ? appId : string.Empty;
        TranslationCredentialStatusText.Text = statusMessage ?? (configured
            ? "已配置；密钥已加密保存，不会在此处显示。"
            : "尚未配置 AK / SK，请先保存配置。");
        TranslationCredentialStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
            configured
                ? System.Windows.Media.Color.FromRgb(139, 124, 248)
                : System.Windows.Media.Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF));
        ClearTranslationCredentialsButton.IsEnabled = configured;
    }

    private void ModifierButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isReady
            || sender is not Button { CommandParameter: string requestedModifier })
        {
            return;
        }

        var modifier = requestedModifier.ToUpperInvariant() switch
        {
            "CTRL+SHIFT" => "Ctrl+Shift",
            "ALT" => "Alt",
            _ => "Ctrl"
        };
        if (string.Equals(
            _settings.Shortcuts.LauncherModifier,
            modifier,
            StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settings.Shortcuts.LauncherModifier = modifier;
        ApplyModifierVisuals();
        SaveSettings("修饰键");
    }

    private void ApplyModifierVisuals()
    {
        var modifier = _settings.Shortcuts.LauncherModifier?.ToUpperInvariant() switch
        {
            "CTRL+SHIFT" => "Ctrl+Shift",
            "ALT" => "Alt",
            _ => "Ctrl"
        };
        var isCtrlShift = modifier == "Ctrl+Shift";
        var isAlt = modifier == "Alt";
        CtrlModifierButton.Tag = !isCtrlShift && !isAlt ? "Active" : null;
        CtrlShiftModifierButton.Tag = isCtrlShift ? "Active" : null;
        AltModifierButton.Tag = isAlt ? "Active" : null;
    }

    private void SaveSettings(string settingName)
    {
        _settingsService.Save(_settings);
        DiagnosticLog.Write($"{settingName}设置已保存。");
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        Close();
    }
}
