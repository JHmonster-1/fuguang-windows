using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Jiyong.Spike.Models;

namespace Jiyong.Spike.Services;

public sealed class HotkeyService : IDisposable
{
    public const int OpenPanelId = 1001;

    private const int ConfiguredFunctionBaseId = 1200;
    private const int PanelFunctionBaseId = 1300;
    private const int FunctionIdRangeSize = 100;
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly IntPtr _windowHandle;
    private readonly HwndSource _source;
    private readonly HashSet<int> _configuredIds = [];
    private readonly HashSet<int> _panelKeyIds = [];
    private readonly Dictionary<int, FunctionKeyBinding> _bindings = [];

    public HotkeyService(Window window)
    {
        _windowHandle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_windowHandle)
            ?? throw new InvalidOperationException("无法获取窗口消息源。");
        _source.AddHook(WindowMessageHook);
    }

    public event EventHandler<int>? HotkeyPressed;

    public IReadOnlyList<string> RegisterAll(
        ShortcutSettings shortcuts,
        IReadOnlyList<FunctionKeyBinding> bindings)
    {
        UnregisterConfigured();
        var errors = new List<string>();
        Register(OpenPanelId, "打开面板", shortcuts.OpenPanel, errors, _configuredIds);

        var modifier = string.Equals(
            shortcuts.LauncherModifier,
            "Ctrl+Shift",
            StringComparison.OrdinalIgnoreCase)
            ? "Ctrl+Shift"
            : "Ctrl";

        for (var index = 0;
             index < bindings.Count && index < FunctionIdRangeSize;
             index++)
        {
            var binding = bindings[index];
            var id = ConfiguredFunctionBaseId + index;
            Register(
                id,
                GetBindingName(binding),
                BuildShortcut(modifier, binding.Key),
                errors,
                _configuredIds);
            if (_configuredIds.Contains(id))
            {
                _bindings[id] = binding;
            }
        }

        return errors;
    }

    public IReadOnlyList<string> RegisterPanelKeys(
        IReadOnlyList<FunctionKeyBinding> bindings)
    {
        UnregisterPanelKeys();
        var errors = new List<string>();

        for (var index = 0;
             index < bindings.Count && index < FunctionIdRangeSize;
             index++)
        {
            var binding = bindings[index];
            var id = PanelFunctionBaseId + index;
            RegisterPlainKey(
                id,
                $"{GetBindingName(binding)}键 {binding.Key}",
                ConvertBindingKey(binding.Key),
                errors);
            if (_panelKeyIds.Contains(id))
            {
                _bindings[id] = binding;
            }
        }

        return errors;
    }

    public bool TryGetBinding(int hotkeyId, out FunctionKeyBinding binding)
    {
        return _bindings.TryGetValue(hotkeyId, out binding!);
    }

    private static string GetBindingName(FunctionKeyBinding binding)
    {
        return binding.FunctionId switch
        {
            FunctionIds.PinClipboard => "钉图",
            FunctionIds.ShowDesktop => "返回桌面",
            FunctionIds.OpenFolder => string.IsNullOrWhiteSpace(binding.DisplayName)
                ? "文件夹"
                : binding.DisplayName,
            FunctionIds.OpenApplication => string.IsNullOrWhiteSpace(binding.DisplayName)
                ? "应用"
                : binding.DisplayName,
            _ => "区域截图"
        };
    }

    private static string BuildShortcut(string modifier, string key)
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

    private static Key ConvertBindingKey(string key)
    {
        if (key.Length == 1 && char.IsDigit(key[0]))
        {
            return (Key)((int)Key.D0 + (key[0] - '0'));
        }

        if (key.Length == 1 && char.IsLetter(key[0]))
        {
            return (Key)((int)Key.A + (char.ToUpperInvariant(key[0]) - 'A'));
        }

        return key switch
        {
            "-" => Key.OemMinus,
            "=" => Key.OemPlus,
            _ => Key.None
        };
    }

    public static bool TryParse(
        string shortcut,
        out uint modifiers,
        out uint virtualKey,
        out string error)
    {
        modifiers = ModNoRepeat;
        virtualKey = 0;
        error = string.Empty;
        var parts = shortcut.Split(
            '+',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length < 2)
        {
            error = "快捷键必须至少包含一个修饰键和一个主键。";
            return false;
        }

        for (var index = 0; index < parts.Length - 1; index++)
        {
            switch (parts[index].ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL": modifiers |= ModControl; break;
                case "ALT": modifiers |= ModAlt; break;
                case "SHIFT": modifiers |= ModShift; break;
                case "WIN":
                case "WINDOWS": modifiers |= ModWin; break;
                default:
                    error = $"无法识别修饰键“{parts[index]}”。";
                    return false;
            }
        }

        try
        {
            var converted = new KeyConverter().ConvertFromString(parts[^1]);
            if (converted is not Key key || key == Key.None || key == Key.F12)
            {
                error = "主键无效，F12 为调试保留键。";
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

    private void Register(
        int id,
        string actionName,
        string shortcut,
        ICollection<string> errors,
        ISet<int> registeredIds)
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

        registeredIds.Add(id);
    }

    private void RegisterPlainKey(
        int id,
        string actionName,
        Key key,
        ICollection<string> errors)
    {
        if (key == Key.None)
        {
            errors.Add($"{actionName}：键位无效。");
            return;
        }

        var virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (!RegisterHotKey(_windowHandle, id, ModNoRepeat, virtualKey))
        {
            errors.Add($"{actionName}：单键已被占用或系统拒绝注册。");
            return;
        }

        _panelKeyIds.Add(id);
    }

    private IntPtr WindowMessageHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmHotkey)
        {
            return IntPtr.Zero;
        }

        handled = true;
        HotkeyPressed?.Invoke(this, wParam.ToInt32());
        return IntPtr.Zero;
    }

    private void UnregisterConfigured()
    {
        foreach (var id in _configuredIds)
        {
            UnregisterHotKey(_windowHandle, id);
            _bindings.Remove(id);
        }
        _configuredIds.Clear();
    }

    public void UnregisterPanelKeys()
    {
        foreach (var id in _panelKeyIds)
        {
            UnregisterHotKey(_windowHandle, id);
            _bindings.Remove(id);
        }
        _panelKeyIds.Clear();
    }

    public void Dispose()
    {
        UnregisterConfigured();
        UnregisterPanelKeys();
        _source.RemoveHook(WindowMessageHook);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(
        IntPtr windowHandle,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);
}
