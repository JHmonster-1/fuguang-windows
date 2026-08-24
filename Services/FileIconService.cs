using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Jiyong.Spike.Services;

public static class FileIconService
{
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiUseFileAttributes = 0x000000010;

    public static ImageSource? GetIcon(string path, bool isDirectory, int requestedSize = 24)
    {
        var iconSourcePath = isDirectory ? path : ResolveIconSourcePath(path);
        var attributes = isDirectory ? FileAttributeDirectory : FileAttributeNormal;
        var iconSize = Math.Clamp(requestedSize, 16, 64);
        var flags = ShgfiIcon;
        if (iconSize <= 24)
        {
            flags |= ShgfiSmallIcon;
        }
        if (!File.Exists(iconSourcePath) && !Directory.Exists(iconSourcePath))
        {
            flags |= ShgfiUseFileAttributes;
        }

        var result = NativeMethods.SHGetFileInfo(
            iconSourcePath,
            attributes,
            out var info,
            (uint)Marshal.SizeOf<ShellFileInfo>(),
            flags);
        if (result == IntPtr.Zero || info.IconHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                info.IconHandle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(iconSize, iconSize));
            source.Freeze();
            return source;
        }
        finally
        {
            NativeMethods.DestroyIcon(info.IconHandle);
        }
    }

    private static string ResolveIconSourcePath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return path;
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return path;
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args: [path]);
            var targetPath = shortcut?.GetType().InvokeMember(
                "TargetPath",
                BindingFlags.GetProperty,
                binder: null,
                target: shortcut,
                args: null) as string;
            return !string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath)
                ? targetPath
                : path;
        }
        catch
        {
            return path;
        }
        finally
        {
            ReleaseComObject(shortcut);
            ReleaseComObject(shell);
        }
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.FinalReleaseComObject(value);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    private static class NativeMethods
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr SHGetFileInfo(
            string path,
            uint fileAttributes,
            out ShellFileInfo shellFileInfo,
            uint shellFileInfoSize,
            uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(IntPtr iconHandle);
    }
}
