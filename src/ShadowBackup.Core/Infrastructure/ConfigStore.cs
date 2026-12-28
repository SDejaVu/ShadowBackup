using System.Text.Json;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Infrastructure;

public sealed class ConfigStore
{
    public string ConfigPath { get; }

    public ConfigStore(string? configPath = null)
    {
        ConfigPath = configPath ?? AppPaths.ConfigFile;
    }

    public BackupConfig Load()
    {
        var ext = PathUtil.Ext(ConfigPath);
        if (!File.Exists(ext)) return new BackupConfig();

        if (TryRead(ext, out var config, out var primaryError))
            return Normalize(config!);

        var bak = PathUtil.Ext(ConfigPath + ".bak");
        if (File.Exists(bak) && TryRead(bak, out var backupConfig, out _))
            return Normalize(backupConfig!);

        throw new BackupDataException(
            $"Не удалось прочитать файл настроек «{ConfigPath}»: {primaryError}. " +
            "Исправьте файл вручную или удалите его, чтобы начать с пустой конфигурации (резервные копии на диске не пострадают).");
    }

    public void Save(BackupConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var json = JsonSerializer.Serialize(config, JsonDefaults.Config);
        FileSystemUtil.WriteAllTextAtomic(ConfigPath, json, keepBackup: true);
    }

    private static bool TryRead(string path, out BackupConfig? config, out string? error)
    {
        config = null;
        error = null;
        try
        {
            var json = File.ReadAllText(path);
            config = JsonSerializer.Deserialize<BackupConfig>(json, JsonDefaults.Config);
            if (config == null)
            {
                error = "файл пуст";
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static BackupConfig Normalize(BackupConfig config)
    {
        config.Settings ??= new AppSettings();
        config.Jobs ??= new List<BackupJob>();
        foreach (var job in config.Jobs)
        {
            job.Sources ??= new List<SourceItem>();
            job.ExcludePatterns ??= new List<string>();
            job.Schedule ??= new ScheduleConfig();
            job.Schedule.DaysOfWeek ??= new List<DayOfWeek>();
            job.CleanupSchedule ??= new ScheduleConfig();
            job.CleanupSchedule.DaysOfWeek ??= new List<DayOfWeek>();
            job.Retention ??= new RetentionPolicy();
            if (job.Id == Guid.Empty) job.Id = Guid.NewGuid();
            var usedSourceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in job.Sources)
            {
                if (!PathUtil.IsSafeId(source.Id) || !usedSourceIds.Add(source.Id))
                {
                    do { source.Id = Guid.NewGuid().ToString("N")[..8]; } while (!usedSourceIds.Add(source.Id));
                }
            }
        }
        return config;
    }
}
