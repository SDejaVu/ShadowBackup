namespace ShadowBackup.Core.Models;

public enum BackupType
{
    Full = 0,
    Incremental = 1,
    Differential = 2
}

public enum ScheduleFrequency
{
    Daily = 0,
    Weekly = 1,
    Monthly = 2
}

public sealed class BackupConfig
{
    public int SchemaVersion { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<BackupJob> Jobs { get; set; } = new();
}

/// <summary>Общие настройки поведения приложения (трей, уведомления).</summary>
public sealed class AppSettings
{
    public bool NotifyOnCompletion { get; set; } = true;
    public bool MinimizeHint { get; set; } = true;
    public bool StartMinimized { get; set; }
}

public sealed class BackupJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public List<SourceItem> Sources { get; set; } = new();
    public string Destination { get; set; } = string.Empty;
    public List<string> ExcludePatterns { get; set; } = new();
    public BackupType Type { get; set; } = BackupType.Full;
    public int FullEveryDays { get; set; } = 7;

    /// <summary>Число потоков копирования/восстановления файлов. 0 — автоматически (2–8 по числу ядер).</summary>
    public int CopyThreads { get; set; }

    public bool UseVss { get; set; } = true;
    public bool FallbackToLive { get; set; }
    public bool Enabled { get; set; } = true;
    public ScheduleConfig Schedule { get; set; } = new();
    public RetentionPolicy Retention { get; set; } = new();
    public ScheduleConfig CleanupSchedule { get; set; } = new();
    public string StorageFolder { get; set; } = string.Empty;
}

public sealed class SourceItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Path { get; set; } = string.Empty;
}

public sealed class ScheduleConfig
{
    public bool Enabled { get; set; } = true;
    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Daily;
    public List<DayOfWeek> DaysOfWeek { get; set; } = new() { DayOfWeek.Monday };
    public int DayOfMonth { get; set; } = 1;
    public string Time { get; set; } = "03:00";
}

public sealed class RetentionPolicy
{
    public bool LimitByAge { get; set; } = true;
    public int KeepDays { get; set; } = 30;
    public bool LimitByCount { get; set; }
    public int KeepLastCount { get; set; } = 20;
    public bool AlwaysKeepFull { get; set; } = true;
    public int KeepFullCount { get; set; } = 2;
}

public static class Defaults
{
    public static readonly string[] DefaultExcludePatterns =
    {
        "pagefile.sys",
        "hiberfil.sys",
        "swapfile.sys",
        "System Volume Information",
        "$Recycle.Bin"
    };

    public static BackupJob CreateJob()
    {
        return new BackupJob
        {
            ExcludePatterns = DefaultExcludePatterns.ToList(),
            Schedule = new ScheduleConfig
            {
                Enabled = true,
                Frequency = ScheduleFrequency.Daily,
                Time = "03:00"
            },
            Retention = new RetentionPolicy
            {
                LimitByAge = true,
                KeepDays = 30,
                LimitByCount = false,
                KeepLastCount = 20,
                AlwaysKeepFull = true,
                KeepFullCount = 2
            },
            CleanupSchedule = new ScheduleConfig
            {
                Enabled = true,
                Frequency = ScheduleFrequency.Daily,
                Time = "04:00"
            }
        };
    }
}
