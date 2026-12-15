using System.Runtime.InteropServices;

namespace Jiyong.Spike.Services;

public static class DesktopService
{
    private const int InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const ushort VkD = 0x44;
    private const ushort VkV = 0x56;
    private const ushort VkControl = 0x11;
    private const ushort VkShift = 0x10;
    private const ushort VkMenu = 0x12;
    private const ushort VkLeftWindows = 0x5B;
    private const ushort VkRightWindows = 0x5C;

    public static async Task ShowDesktopAsync()
    {
        // 全局快捷键触发时 Ctrl/Shift 可能仍处于按下状态。
        // 等待修饰键释放后再发送 Win+D，避免变成 Ctrl+Shift+Win+D。
        for (var attempt = 0; attempt < 20 && IsAnyModifierPressed(); attempt++)
        {
            await Task.Delay(25);
        }

        var inputs = new[]
        {
            CreateKeyboardInput(VkLeftWindows, 0),
            CreateKeyboardInput(VkD, 0),
            CreateKeyboardInput(VkD, KeyEventKeyUp),
            CreateKeyboardInput(VkLeftWindows, KeyEventKeyUp)
        };

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
        {
            throw new InvalidOperationException($"Windows 只接收了 {sent}/{inputs.Length} 个键盘事件。");
        }
    }

    internal static void MaskWindowsKeyRelease()
    {
        // Explorer otherwise sees a lone Win key after the hook consumes V.
        const ushort unassignedKey = 0xE8;
        var inputs = new[] { CreateKeyboardInput(unassignedKey, 0), CreateKeyboardInput(unassignedKey, KeyEventKeyUp) };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    internal static async Task<bool> PasteAsync(Func<bool> isTargetFocused)
    {
        for (var attempt = 0; attempt < 20 && IsAnyModifierPressed(); attempt++)
            await Task.Delay(25);

        if (IsAnyModifierPressed() || !isTargetFocused()) return false;
        var inputs = new[]
        {
            CreateKeyboardInput(VkControl, 0),
            CreateKeyboardInput(VkV, 0),
            CreateKeyboardInput(VkV, KeyEventKeyUp),
            CreateKeyboardInput(VkControl, KeyEventKeyUp)
        };
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent is > 0 and < 4)
        {
            var release = new[] { CreateKeyboardInput(VkV, KeyEventKeyUp), CreateKeyboardInput(VkControl, KeyEventKeyUp) };
            SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
        }
        // Once V-down was accepted, the target may already have pasted.
        return sent >= 2;
    }

    private static bool IsAnyModifierPressed()
    {
        return IsPressed(VkControl)
               || IsPressed(VkShift)
               || IsPressed(VkMenu)
               || IsPressed(VkLeftWindows)
               || IsPressed(VkRightWindows);
    }

    private static bool IsPressed(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    private static Input CreateKeyboardInput(ushort virtualKey, uint flags)
    {
        return new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = flags
                }
            }
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public int Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public KeyboardInput Keyboard;

        // INPUT 的联合体在 64 位 Windows 下以 MOUSEINPUT 的大小为准。
        // 保留该字段可确保 Marshal.SizeOf<Input>() 与 Win32 期望的 40 字节一致。
        [FieldOffset(0)]
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
