using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Jiyong.Spike.Services;

internal sealed class ClipboardHistoryMonitor : IDisposable
{
    private const int ClipboardUpdate = 0x031D;
    private readonly HwndSource _source;
    private readonly ClipboardHistoryStore _store;
    private readonly Func<bool> _canOpen;
    private readonly Action<IntPtr> _open;
    private readonly HookProc _keyboard;
    private IntPtr _hook;
    private bool _listening;
    private bool _enabled;
    private bool _capturing;
    private int _pendingWrites;
    private bool _vDown;
    private uint _pendingSequence;
    private uint _handledSequence;
    private int _capacity;

    internal ClipboardHistoryMonitor(Window main, ClipboardHistoryStore store, Func<bool> canOpen, Action<IntPtr> open)
    {
        _source = HwndSource.FromHwnd(new WindowInteropHelper(main).Handle)!;
        _store = store;
        _canOpen = canOpen;
        _open = open;
        _keyboard = KeyboardHook;
        _source.AddHook(WindowMessage);
    }

    internal bool Configure(bool enabled, int capacity)
    {
        _capacity = capacity;
        if (!enabled)
        {
            Stop();
            return true;
        }

        if (!_enabled)
        {
            _enabled = true;
            _handledSequence = _pendingSequence = GetClipboardSequenceNumber();
        }
        if (!_listening) _listening = AddClipboardFormatListener(_source.Handle);
        if (_hook == IntPtr.Zero) _hook = SetWindowsHookEx(13, _keyboard, GetModuleHandle(null), 0);
        return _listening && _hook != IntPtr.Zero;
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_enabled && message == ClipboardUpdate)
        {
            _pendingSequence = GetClipboardSequenceNumber();
            if (!_capturing) _source.Dispatcher.BeginInvoke(CaptureAsync, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    private async void CaptureAsync()
    {
        if (_capturing) return;
        _capturing = true;
        try
        {
            while (_enabled && _pendingSequence != _handledSequence)
            {
                var sequence = _pendingSequence;
                _handledSequence = sequence;
                string? text = null;
                BitmapSource? image = null;
                for (var attempt = 0; attempt < 3 && _enabled; attempt++)
                {
                    try
                    {
                        if (GetClipboardSequenceNumber() != sequence) break;
                        var data = Clipboard.GetDataObject();
                        if (data is null || IsExcluded(data)) break;
                        if (data.GetDataPresent(DataFormats.UnicodeText))
                            text = data.GetData(DataFormats.UnicodeText) as string;
                        else if (data.GetDataPresent("PNG", false) || data.GetDataPresent(DataFormats.Bitmap))
                        {
                            image = ReadClipboardImage(data);
                            if (image is not null)
                            {
                                // Avoid retaining oversized decoded bitmaps in the history pipeline.
                                if ((((long)image.PixelWidth * image.Format.BitsPerPixel + 7) / 8) * image.PixelHeight
                                    > _capacity * 1024L * 1024 * 4 || !image.CanFreeze)
                                    image = null;
                                else
                                    image.Freeze();
                            }
                        }
                        break;
                    }
                    catch (ExternalException) when (attempt < 2)
                    {
                        await Task.Delay(25);
                    }
                }
                if (_enabled && _pendingWrites < 8 && GetClipboardSequenceNumber() == sequence && (text is { Length: > 0 } || image is not null))
                    _ = SaveAsync(text, image);
            }
        }
        catch (Exception error)
        {
            DiagnosticLog.Write($"保存剪贴板历史失败：{error.GetType().Name}。");
        }
        finally
        {
            _capturing = false;
            if (_enabled && _pendingSequence != _handledSequence)
                _source.Dispatcher.BeginInvoke(CaptureAsync, DispatcherPriority.Background);
        }
    }

    private static BitmapSource? ReadClipboardImage(IDataObject data)
    {
        if (data.GetDataPresent("PNG", false))
        {
            try
            {
                if (data.GetData("PNG", false) is Stream png)
                {
                    if (png.CanSeek) png.Position = 0;
                    return BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                }
            }
            catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or ExternalException)
            {
                DiagnosticLog.Write($"剪贴板 PNG 解码失败，尝试位图：{error.GetType().Name}。");
            }
        }
        return Clipboard.GetImage();
    }

    private async Task SaveAsync(string? text, BitmapSource? image)
    {
        _pendingWrites++;
        try { await _store.AddAsync(text, image, _capacity); }
        catch (Exception error) { DiagnosticLog.Write($"写入剪贴板历史失败：{error.GetType().Name}。"); }
        finally { _pendingWrites--; }
    }

    internal void IgnoreCurrentClipboard() => _handledSequence = _pendingSequence = GetClipboardSequenceNumber();

    private static bool IsExcluded(IDataObject data)
    {
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false)) return true;
        if (!data.GetDataPresent("CanIncludeInClipboardHistory", false)) return false;
        return data.GetData("CanIncludeInClipboardHistory", false) switch
        {
            int flag => flag == 0,
            byte[] bytes when bytes.Length >= 4 => BitConverter.ToUInt32(bytes) == 0,
            MemoryStream stream when stream.Length >= 4 => BitConverter.ToUInt32(stream.ToArray()) == 0,
            _ => true
        };
    }

    private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Marshal.ReadInt32(lParam) == 0x56 && (Marshal.ReadInt32(lParam, 8) & 0x10) == 0)
        {
            var message = wParam.ToInt32();
            if (_vDown)
            {
                if (message is 0x0101 or 0x0105) _vDown = false;
                return new IntPtr(1);
            }
            if (_enabled && (message is 0x0100 or 0x0104)
                && (Pressed(0x5B) || Pressed(0x5C)) && !Pressed(0x10) && !Pressed(0x11) && !Pressed(0x12)
                && _canOpen())
            {
                _vDown = true;
                var target = GetForegroundWindow();
                DesktopService.MaskWindowsKeyRelease();
                _source.Dispatcher.BeginInvoke(() =>
                {
                    if (_enabled) _open(target);
                }, DispatcherPriority.Input);
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool Pressed(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void Stop()
    {
        _enabled = false;
        _vDown = false;
        var handle = _source.Handle;
        if (_listening && handle != IntPtr.Zero) RemoveClipboardFormatListener(handle);
        _listening = false;
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    public void Dispose()
    {
        Stop();
        _source.RemoveHook(WindowMessage);
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? module);
}
