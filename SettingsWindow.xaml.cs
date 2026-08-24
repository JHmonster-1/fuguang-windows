using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Jiyong.Spike.Models;
using Jiyong.Spike.Services;

namespace Jiyong.Spike;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly BaiduImageTranslationService _imageTranslationService = new();
    private bool _isReady;
    private bool _isRevertingStartupToggle;

    public SettingsWindow(
        AppSettings settings,
        SettingsService settingsService,
        bool diagnosticsMode = false)
    {
        InitializeComponent();
        if (diagnosticsMode)
        {
            ShowInTaskbar = true;
        }
        _settings = settings;
        _settingsService = settingsService;

        var startupEnabled = StartupService.IsEnabled();
        if (_settings.General.StartWithWindows != startupEnabled)
        {
            _settings.General.StartWithWindows = startupEnabled;
            _settingsService.Save(_settings);
        }

        StartWithWindowsToggle.IsChecked = _settings.General.StartWithWindows;
        HideAfterStartupToggle.IsChecked = _settings.General.HideWindowAfterStartup;
        RecognizeQrCodeToggle.IsChecked = _settings.Screenshot.AutomaticallyRecognizeQrCode;
        DetectPageElementsToggle.IsChecked = _settings.Screenshot.AutomaticallyDetectPageElements;
        RefreshTranslationCredentialState();
        ApplyModifierVisuals();
        _isReady = true;
    }

    private void GeneralTabButton_Click(object sender, RoutedEventArgs e)
    {
        GeneralSettingsPanel.Visibility = Visibility.Visible;
        ScreenshotSettingsPanel.Visibility = Visibility.Collapsed;
        GeneralTabButton.Tag = "Active";
        ScreenshotTabButton.Tag = null;
    }

    private void ScreenshotTabButton_Click(object sender, RoutedEventArgs e)
    {
        GeneralSettingsPanel.Visibility = Visibility.Collapsed;
        ScreenshotSettingsPanel.Visibility = Visibility.Visible;
        GeneralTabButton.Tag = null;
        ScreenshotTabButton.Tag = "Active";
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

    private void RecognizeQrCodeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isReady)
        {
            return;
        }

        _settings.Screenshot.AutomaticallyRecognizeQrCode = RecognizeQrCodeToggle.IsChecked == true;
        SaveSettings("自动识别二维码");
    }

    private void DetectPageElementsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isReady)
        {
            return;
        }

        _settings.Screenshot.AutomaticallyDetectPageElements = DetectPageElementsToggle.IsChecked == true;
        SaveSettings("自动检测页面元素");
    }

    private void SaveTranslationCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        var appId = TranslationAppIdTextBox.Text.Trim();
        var appSecret = TranslationAppSecretPasswordBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
        {
            TranslationCredentialStatusText.Text = "请输入完整的 APP ID 和密钥。";
            TranslationCredentialStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(255, 153, 153));
            return;
        }

        try
        {
            _imageTranslationService.SaveCredentials(appId, appSecret);
            TranslationAppSecretPasswordBox.Clear();
            RefreshTranslationCredentialState("配置已安全保存，截图翻译现已可用。");
            DiagnosticLog.Write("百度图片翻译凭据已在设置中更新。");
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存百度图片翻译凭据失败：{error.GetType().Name}。");
            TranslationCredentialStatusText.Text = "保存失败，请稍后重试。";
            TranslationCredentialStatusText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(255, 153, 153));
        }
    }

    private void ClearTranslationCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        _imageTranslationService.ClearCredentials();
        TranslationAppIdTextBox.Clear();
        TranslationAppSecretPasswordBox.Clear();
        RefreshTranslationCredentialState("尚未配置，截图中的翻译按钮将保持置灰。");
        DiagnosticLog.Write("百度图片翻译凭据已从设置中清除。");
    }

    private void RefreshTranslationCredentialState(string? statusMessage = null)
    {
        var configured = _imageTranslationService.TryGetConfiguredAppId(out var appId);
        TranslationAppIdTextBox.Text = configured ? appId : string.Empty;
        TranslationCredentialStatusText.Text = statusMessage ?? (configured
            ? "已配置；密钥已加密保存，不会在此处显示。"
            : "尚未配置，截图中的翻译按钮将保持置灰。");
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
