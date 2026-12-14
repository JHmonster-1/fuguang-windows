using System.Windows.Media;

namespace Jiyong.Spike.Models;

public sealed class EverythingSearchResult
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required string PathDisplay { get; init; }
    public required bool IsDirectory { get; init; }
    public long? Size { get; init; }
    public DateTime? ModifiedTime { get; init; }
    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon ??= Services.FileIconService.GetIcon(FullPath, IsDirectory);
        set => _icon = value;
    }
    public string? ShortcutDisplay { get; init; }

    public string SizeDisplay => IsDirectory || Size is null
        ? "—"
        : FormatFileSize(Size.Value);

    public string ModifiedTimeDisplay => ModifiedTime is null
        ? "—"
        : FormatModifiedTime(ModifiedTime.Value);

    private static string FormatFileSize(long size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(size, 0);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{value:0} {units[unitIndex]}"
            : $"{value:0.#} {units[unitIndex]}";
    }

    private static string FormatModifiedTime(DateTime value)
    {
        var local = value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
        var today = DateTime.Today;
        if (local.Date == today)
        {
            return $"今天 {local:HH:mm}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return $"昨天 {local:HH:mm}";
        }

        return local.Year == today.Year
            ? local.ToString("MM/dd HH:mm")
            : local.ToString("yyyy/MM/dd");
    }
}

public sealed class SearchUsageSettings
{
    public List<SearchUsageItem> Items { get; set; } = [];
}

public sealed class SearchUsageItem
{
    public string FullPath { get; set; } = string.Empty;
    public int OpenCount { get; set; }
    public DateTime LastOpenedUtc { get; set; }
}
