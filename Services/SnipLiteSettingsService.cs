using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Jiyong.Spike.Services;

internal static class SnipLiteSettingsService
{
    private const string IniName = "sniplite.ini";
    private const string Section = "sniplite";
    private static readonly object SyncRoot = new();
    private static readonly string[] StandaloneHotkeys =
    [
        "hotkey", "copy_hotkey", "quick_hotkey", "pin_hotkey", "toggle_hotkey",
        "pick_hotkey", "record_hotkey", "ocr_hotkey", "ocr_copy_hotkey", "window_hotkey", "long_hotkey", "size_hotkey", "restore_hotkey"
    ];
    private static bool _initialized;

    internal static string EnginePath => Path.Combine(AppContext.BaseDirectory, "SnipLite", "sniplite.exe");
    private static string UserDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JiyongSpike", "SnipLite");
    private static string SettingsPath => Path.Combine(UserDirectory, IniName);

    internal static void EnsureInitialized()
    {
        lock (SyncRoot)
        {
            if (_initialized)
            {
                return;
            }

            var adjacentIni = Path.Combine(Path.GetDirectoryName(EnginePath)!, IniName);
            var upperPath = new StringBuilder(adjacentIni);
            _ = CharUpperBuff(upperPath, (uint)upperPath.Length);
            // SnipLite 2.0 keys the per-user location file by this hash of the adjacent INI path.
            var hash = upperPath.ToString().Aggregate(14695981039346656037UL,
                (value, character) => unchecked((value ^ character) * 1099511628211UL));
            var locationDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sniplite", "locations");
            var locationPath = Path.Combine(locationDirectory, $"{hash:X16}.path");

            Directory.CreateDirectory(UserDirectory);
            Directory.CreateDirectory(locationDirectory);
            var sourceIni = File.Exists(SettingsPath)
                ? SettingsPath
                : FindPreviousIni(locationPath, adjacentIni);
            var settings = ReadIni(sourceIni);
            WriteSettings(settings);
            // The location file is raw UTF-16LE, without a BOM or a trailing newline.
            if (!string.Equals(ReadLocation(locationPath), UserDirectory, StringComparison.OrdinalIgnoreCase))
            {
                var temporaryPath = locationPath + ".tmp";
                File.WriteAllBytes(temporaryPath, Encoding.Unicode.GetBytes(UserDirectory));
                File.Move(temporaryPath, locationPath, overwrite: true);
            }
            _initialized = true;
        }
    }

    internal static string Read(string key, string fallback = "")
    {
        EnsureInitialized();
        var value = new StringBuilder(512);
        _ = GetPrivateProfileString(Section, key, fallback, value, (uint)value.Capacity, SettingsPath);
        return value.ToString();
    }

    internal static void Save(IReadOnlyDictionary<string, string> changes)
    {
        EnsureInitialized();
        lock (SyncRoot)
        {
            WriteSettings(ReadIni(SettingsPath), changes);
        }
    }

    internal static async Task ReloadRunningAsync()
    {
        var window = FindWindowEx(new IntPtr(-3), IntPtr.Zero, "jiyong.sniplite.daemon", null);
        if (window == IntPtr.Zero)
        {
            return;
        }

        _ = GetWindowThreadProcessId(window, out var id);
        if (id == 0)
        {
            return;
        }

        try
        {
            using var daemon = Process.GetProcessById((int)id);
            if (!string.Equals(daemon.MainModule?.FileName, EnginePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // SnipLite 2.0 uses a message-only window. Reload the verified instance in place.
            if (!await Task.Run(() => PostMessage(window, 0x8000 + 200, IntPtr.Zero, IntPtr.Zero)))
            {
                DiagnosticLog.Write("刷新截图组件设置失败：无法通知截图进程。");
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            DiagnosticLog.Write($"刷新截图组件设置失败：{error.GetType().Name}。");
        }
    }

    private static string FindPreviousIni(string locationPath, string adjacentIni)
    {
        var previousDirectory = ReadLocation(locationPath);
        if (previousDirectory.Length < 260 && !previousDirectory.Contains('\0')
            && Path.IsPathFullyQualified(previousDirectory))
        {
            var previousIni = Path.Combine(previousDirectory, IniName);
            if (File.Exists(previousIni))
            {
                return previousIni;
            }
        }
        return adjacentIni;
    }

    private static string ReadLocation(string path) =>
        File.Exists(path) ? Encoding.Unicode.GetString(File.ReadAllBytes(path)) : string.Empty;

    private static string ReadIni(string path)
    {
        if (!File.Exists(path))
        {
            return $"[{Section}]{Environment.NewLine}";
        }

        try
        {
            return File.ReadAllText(path, new UTF8Encoding(false, true));
        }
        catch (DecoderFallbackException)
        {
            var ansi = CodePagesEncodingProvider.Instance.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
            return File.ReadAllText(path, ansi ?? Encoding.UTF8);
        }
    }

    private static void WriteSettings(string document, IReadOnlyDictionary<string, string>? changes = null)
    {
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, document, Encoding.Unicode);
        try
        {
            if (changes is not null)
            {
                foreach (var (key, value) in changes)
                {
                    WriteKey(temporaryPath, key, value);
                }
            }
            WriteKey(temporaryPath, "tray", "0");
            WriteKey(temporaryPath, "auto_update", "0");
            foreach (var key in StandaloneHotkeys)
            {
                WriteKey(temporaryPath, key, "none");
            }
            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static void WriteKey(string path, string key, string value)
    {
        if (!WritePrivateProfileString(Section, key, value, path))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CharUpperBuff(StringBuilder text, uint length);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileString(string section, string key, string fallback,
        StringBuilder value, uint capacity, string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WritePrivateProfileString(string section, string key, string value, string path);
}
