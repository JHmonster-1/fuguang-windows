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
