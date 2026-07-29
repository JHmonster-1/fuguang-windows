using System.Text.Json;
using Fuguang.Spike.Models;

namespace Fuguang.Spike.Services;

public sealed class SettingsService
{
    private readonly string _settingsDirectory;
    private readonly string _settingsPath;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true
    };

    public SettingsService()
    {
        _settingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FuguangSpike");
        _settingsPath = Path.Combine(_settingsDirectory, "settings.json");
    }

    public string SettingsPath => _settingsPath;

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings();
        }
        catch
        {
            BackupBrokenSettings();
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

    private void BackupBrokenSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return;
            }

            Directory.CreateDirectory(_settingsDirectory);
            var backupPath = Path.Combine(
                _settingsDirectory,
                $"settings.broken.{DateTime.Now:yyyyMMddHHmmss}.json");
            File.Move(_settingsPath, backupPath, true);
        }
        catch
        {
            // 配置损坏不能阻止应用以默认设置启动。
        }
    }
}
