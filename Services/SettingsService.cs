using System.Text.Json;
using Jiyong.Spike.Models;

namespace Jiyong.Spike.Services;

public sealed class SettingsService
{
    private readonly string _settingsDirectory;
    private readonly string _settingsPath;
    private readonly string _legacySettingsPath;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true
    };

    public SettingsService()
    {
        _settingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JiyongSpike");
        _settingsPath = Path.Combine(_settingsDirectory, "settings.json");
        _legacySettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FuguangSpike",
            "settings.json");
    }

    public string SettingsPath => _settingsPath;

    public AppSettings Load()
    {
        var sourcePath = File.Exists(_settingsPath) ? _settingsPath : _legacySettingsPath;

        try
        {
            if (!File.Exists(sourcePath))
            {
                return new AppSettings();
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(sourcePath),
                _jsonOptions) ?? new AppSettings();

            if (!string.Equals(sourcePath, _settingsPath, StringComparison.OrdinalIgnoreCase))
            {
                Save(settings);
            }

            return settings;
        }
        catch
        {
            BackupBrokenSettings(sourcePath);
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(_settingsDirectory);
        var temporaryPath = _settingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, _jsonOptions));
        File.Move(temporaryPath, _settingsPath, true);
    }

    private static void BackupBrokenSettings(string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath))
            {
                return;
            }

            var backupPath = Path.Combine(
                Path.GetDirectoryName(sourcePath)!,
                $"settings.broken.{DateTime.Now:yyyyMMddHHmmss}.json");
            File.Move(sourcePath, backupPath, true);
        }
        catch
        {
            // 配置损坏不能阻止应用以默认设置启动。
        }
    }
}
