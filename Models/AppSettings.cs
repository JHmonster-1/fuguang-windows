namespace Fuguang.Spike.Models;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public ShortcutSettings Shortcuts { get; set; } = new();
    public ScreenshotSettings Screenshot { get; set; } = new();
}

public sealed class ScreenshotSettings
{
    public bool IsRounded { get; set; }
}

public sealed class ShortcutSettings
{
    public string OpenPanel { get; set; } = "Ctrl+Shift+Space";
    public string Screenshot { get; set; } = "Ctrl+Shift+A";
    public string PinClipboard { get; set; } = "Ctrl+Shift+P";
    public string ShowDesktop { get; set; } = "Ctrl+Shift+D";

    public ShortcutSettings Clone()
    {
        return new ShortcutSettings
        {
            OpenPanel = OpenPanel,
            Screenshot = Screenshot,
            PinClipboard = PinClipboard,
            ShowDesktop = ShowDesktop
        };
    }
}
