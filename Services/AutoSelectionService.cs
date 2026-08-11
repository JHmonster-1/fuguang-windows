using System.Drawing;
using System.Runtime.InteropServices;
using DrawingPoint = System.Drawing.Point;

namespace Fuguang.Spike.Services;

public sealed record AutoSelectionCandidate(Rectangle PixelBounds);

public static class AutoSelectionService
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint DwmwaExtendedFrameBounds = 9;
    private const uint DwmwaCloaked = 14;

    public static IReadOnlyList<AutoSelectionCandidate> GetCandidates(
        DrawingPoint screenPoint,
        IntPtr overlayHandle,
        Rectangle captureBounds)
    {
        var root = FindUnderlyingRootWindow(screenPoint, overlayHandle);
        if (root == IntPtr.Zero)
        {
            return [];
        }

        var rectangles = new List<Rectangle>();
        var childChain = GetChildWindowChain(root, screenPoint);
        for (var index = childChain.Count - 1; index >= 0; index--)
        {
            AddCandidate(rectangles, GetVisibleWindowBounds(childChain[index]), screenPoint, captureBounds);
        }

        AddCandidate(rectangles, GetClientBounds(root), screenPoint, captureBounds);
        AddCandidate(rectangles, GetVisibleWindowBounds(root), screenPoint, captureBounds);

        return rectangles
            .OrderBy(rectangle => (long)rectangle.Width * rectangle.Height)
            .Select(rectangle => new AutoSelectionCandidate(rectangle))
            .ToArray();
    }

    public static Rectangle GetCurrentScreenBounds(DrawingPoint screenPoint, Rectangle captureBounds)
    {
        var monitor = MonitorFromPoint(new NativePoint(screenPoint.X, screenPoint.Y), MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return captureBounds;
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info)
            ? Rectangle.Intersect(ToRectangle(info.Monitor), captureBounds)
            : captureBounds;
    }

    private static IntPtr FindUnderlyingRootWindow(DrawingPoint point, IntPtr overlayHandle)
    {
        var result = IntPtr.Zero;
        EnumWindows(
            (window, _) =>
            {
                if (window == overlayHandle
                    || !IsWindowVisible(window)
                    || IsIconic(window)
                    || IsWindowCloaked(window))
                {
                    return true;
                }

                var bounds = GetVisibleWindowBounds(window);
                if (IsUsable(bounds) && bounds.Contains(point))
                {
                    result = window;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return result;
    }

    private static List<IntPtr> GetChildWindowChain(IntPtr root, DrawingPoint screenPoint)
    {
        var result = new List<IntPtr>();
        var parent = root;
        for (var depth = 0; depth < 12; depth++)
        {
            var clientPoint = new NativePoint(screenPoint.X, screenPoint.Y);
            if (!ScreenToClient(parent, ref clientPoint))
            {
                break;
            }

            var child = RealChildWindowFromPoint(parent, clientPoint);
            if (child == IntPtr.Zero || child == parent || !IsWindowVisible(child))
            {
                break;
            }

            var bounds = GetVisibleWindowBounds(child);
            if (!IsUsable(bounds) || !bounds.Contains(screenPoint))
            {
                break;
            }

            result.Add(child);
            parent = child;
        }

        return result;
    }

    private static Rectangle GetClientBounds(IntPtr window)
    {
        if (!GetClientRect(window, out var clientRect))
        {
            return Rectangle.Empty;
        }

        var topLeft = new NativePoint(clientRect.Left, clientRect.Top);
        var bottomRight = new NativePoint(clientRect.Right, clientRect.Bottom);
        return ClientToScreen(window, ref topLeft) && ClientToScreen(window, ref bottomRight)
            ? Rectangle.FromLTRB(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y)
            : Rectangle.Empty;
    }

    private static Rectangle GetVisibleWindowBounds(IntPtr window)
    {
        if (DwmGetWindowAttribute(
                window,
                DwmwaExtendedFrameBounds,
                out NativeRect frameBounds,
                Marshal.SizeOf<NativeRect>()) == 0)
        {
            var frame = ToRectangle(frameBounds);
            if (IsUsable(frame))
            {
                return frame;
            }
        }

        return GetWindowRect(window, out var windowBounds)
            ? ToRectangle(windowBounds)
            : Rectangle.Empty;
    }

    private static bool IsWindowCloaked(IntPtr window)
    {
        return DwmGetWindowAttribute(window, DwmwaCloaked, out int cloaked, sizeof(int)) == 0
            && cloaked != 0;
    }

    private static void AddCandidate(
        List<Rectangle> candidates,
        Rectangle candidate,
        DrawingPoint screenPoint,
        Rectangle captureBounds)
    {
        candidate = Rectangle.Intersect(candidate, captureBounds);
        if (!IsUsable(candidate)
            || !candidate.Contains(screenPoint)
            || candidates.Any(existing => NearlyEquals(existing, candidate)))
        {
            return;
        }

        candidates.Add(candidate);
    }

    private static bool NearlyEquals(Rectangle left, Rectangle right)
    {
        return Math.Abs(left.Left - right.Left) <= 2
            && Math.Abs(left.Top - right.Top) <= 2
            && Math.Abs(left.Right - right.Right) <= 2
            && Math.Abs(left.Bottom - right.Bottom) <= 2;
    }

    private static bool IsUsable(Rectangle rectangle)
    {
        return rectangle.Width >= 8 && rectangle.Height >= 8;
    }

    private static Rectangle ToRectangle(NativeRect rectangle)
    {
        return Rectangle.FromLTRB(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
    }

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr window, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr RealChildWindowFromPoint(IntPtr parent, NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr window,
        uint attribute,
        out NativeRect value,
        int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr window,
        uint attribute,
        out int value,
        int valueSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }
}
