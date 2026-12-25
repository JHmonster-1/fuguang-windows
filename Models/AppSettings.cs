using System.Text.Json.Serialization;

namespace Jiyong.Spike.Models;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 3;
    public ShortcutSettings Shortcuts { get; set; } = new();
    public FunctionBindingSettings FunctionBindings { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
    public ScreenshotSettings Screenshot { get; set; } = new();
    public bool ClipboardHistoryEnabled { get; set; } = true;
    public int ClipboardHistoryCapacityMb { get; set; } = Services.ClipboardHistoryStore.DefaultCapacityMb;
    public int StickyNoteLimit { get; set; } = Services.StickyNoteStore.DefaultLimit;
    public EverythingSettings Everything { get; set; } = new();
    public SearchUsageSettings SearchUsage { get; set; } = new();
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; }
    public bool HideWindowAfterStartup { get; set; }
}

public sealed class FunctionBindingSettings
{
    public List<FunctionKeyBinding> Items { get; set; } =
    [
        new()
        {
            Key = "S",
            FunctionId = FunctionIds.Screenshot,
            ColorTheme = BindingColorThemes.Violet
        }
    ];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScreenshotKey { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PinClipboardKey { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShowDesktopKey { get; set; }
}

public sealed class FunctionKeyBinding
{
    public string Key { get; set; } = string.Empty;
    public string FunctionId { get; set; } = string.Empty;
    public string ColorTheme { get; set; } = BindingColorThemes.Violet;
    public string? DisplayName { get; set; }
    public string? TargetPath { get; set; }
}

public static class FunctionIds
{
    public const string Screenshot = "Screenshot";
    public const string ScreenshotTranslation = "ScreenshotTranslation";
    public const string StickyNote = "StickyNote";
    public const string PinClipboard = "PinClipboard";
    public const string ShowDesktop = "ShowDesktop";
    public const string OpenFolder = "OpenFolder";
    public const string OpenApplication = "OpenApplication";
}

public static class BindingColorThemes
{
    public const string Violet = "Violet";
    public const string Cobalt = "Cobalt";
    public const string Indigo = "Indigo";
    public const string Grape = "Grape";
    public const string Ocean = "Ocean";
    public const string Teal = "Teal";
}

public sealed class ScreenshotSettings
{
    public string TranslationTargetLanguage { get; set; } = "zh";
    public bool IsRounded { get; set; }
    public bool AutomaticallyRecognizeQrCode { get; set; } = true;
    public bool AutomaticallyDetectPageElements { get; set; } = true;
}

public sealed class ShortcutSettings
{
    public string OpenPanel { get; set; } = "Ctrl+Space";
    public string LauncherModifier { get; set; } = "Ctrl";
    public string Screenshot { get; set; } = "Ctrl+S";
    public string PinClipboard { get; set; } = "Ctrl+P";
    public string ShowDesktop { get; set; } = "Ctrl+D";

    public ShortcutSettings Clone()
    {
        return new ShortcutSettings
        {
            OpenPanel = OpenPanel,
            LauncherModifier = LauncherModifier,
            Screenshot = Screenshot,
            PinClipboard = PinClipboard,
            ShowDesktop = ShowDesktop
        };
    }
}

public sealed record EverythingSettings
{
    public bool MatchPath { get; init; }
    public bool MatchCase { get; init; }
    public bool MatchWholeWord { get; init; }
    public int MaxResults { get; init; } = 50;
}
