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

    private void SelectTab(Button active)
    {
        GeneralSettingsPanel.Visibility = active == GeneralTabButton ? Visibility.Visible : Visibility.Collapsed;
        ScreenshotSettingsPanel.Visibility = active == ScreenshotTabButton ? Visibility.Visible : Visibility.Collapsed;
        EverythingSettingsPanel.Visibility = active == EverythingTabButton ? Visibility.Visible : Visibility.Collapsed;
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
        RefreshTranslationCredentialState("尚未配置。请填写百度图片翻译 APP ID 和密钥。");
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
