using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Fuguang.Spike.Models;

namespace Fuguang.Spike.Services;

public sealed class HotkeyService : IDisposable
{
    public const int OpenPanelId = 1001;
    public const int ScreenshotId = 1002;
    public const int PinClipboardId = 1003;
    public const int ShowDesktopId = 1004;

    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly IntPtr _windowHandle;
    private readonly HwndSource _source;
    private readonly HashSet<int> _registeredIds = [];

    public HotkeyService(Window window)
    {
        _windowHandle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_windowHandle)
            ?? throw new InvalidOperationException("无法获取窗口消息源。");
        _source.AddHook(WindowMessageHook);
    }

    public event EventHandler<int>? HotkeyPressed;

    public IReadOnlyList<string> RegisterAll(ShortcutSettings shortcuts)
    {
        UnregisterAll();
        var errors = new List<string>();

        Register(OpenPanelId, "打开面板", shortcuts.OpenPanel, errors);
        Register(ScreenshotId, "区域截图", shortcuts.Screenshot, errors);
        Register(PinClipboardId, "钉住剪贴板", shortcuts.PinClipboard, errors);
        Register(ShowDesktopId, "回到桌面", shortcuts.ShowDesktop, errors);

        return errors;
    }

    public static bool TryParse(string shortcut, out uint modifiers, out uint virtualKey, out string error)
    {
        modifiers = ModNoRepeat;
        virtualKey = 0;
        error = string.Empty;

        var parts = shortcut
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length < 2)
        {
            error = "快捷键必须至少包含一个修饰键和一个主键，例如 Ctrl+Shift+A。";
            return false;
        }

        for (var index = 0; index < parts.Length - 1; index++)
        {
            switch (parts[index].ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= ModControl;
                    break;
                case "ALT":
                    modifiers |= ModAlt;
                    break;
                case "SHIFT":
                    modifiers |= ModShift;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= ModWin;
                    break;
                default:
                    error = $"无法识别修饰键“{parts[index]}”。";
                    return false;
            }
        }

        try
        {
            var keyConverter = new KeyConverter();
            var converted = keyConverter.ConvertFromString(parts[^1]);
            if (converted is not Key key || key == Key.None || key == Key.F12)
            {
                error = "主键无效；F12 为调试器保留键，不能使用。";
                return false;
            }

            virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
            return virtualKey != 0;
        }
        catch
        {
            error = $"无法识别主键“{parts[^1]}”。";
            return false;
        }
    }

    private void Register(int id, string actionName, string shortcut, ICollection<string> errors)
    {
        if (!TryParse(shortcut, out var modifiers, out var virtualKey, out var parseError))
        {
            errors.Add($"{actionName}：{parseError}");
            return;
        }

        if (!RegisterHotKey(_windowHandle, id, modifiers, virtualKey))
        {
            errors.Add($"{actionName}：快捷键 {shortcut} 已被占用或系统拒绝注册。");
            return;
        }

        _registeredIds.Add(id);
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmHotkey)
        {
            return IntPtr.Zero;
        }

        handled = true;
        HotkeyPressed?.Invoke(this, wParam.ToInt32());
        return IntPtr.Zero;
    }

    private void UnregisterAll()
    {
        foreach (var id in _registeredIds)
        {
            UnregisterHotKey(_windowHandle, id);
        }

        _registeredIds.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WindowMessageHook);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr windowHandle, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);
}
