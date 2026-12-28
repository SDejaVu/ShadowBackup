using System.Globalization;
using System.Text;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App.Ui;

internal static class UiText
{
    public static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly string[] ShortMonths =
        { "янв.", "февр.", "мар.", "апр.", "мая", "июн.", "июл.", "авг.", "сент.", "окт.", "нояб.", "дек." };

    private static readonly string[] GenitiveMonths =
    {
        "января", "февраля", "марта", "апреля", "мая", "июня",
        "июля", "августа", "сентября", "октября", "ноября", "декабря"
    };

    private static readonly DayOfWeek[] WeekOrder =
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    };

    public static string TypeName(BackupType type) => type switch
    {
        BackupType.Full => "Полный",
        BackupType.Incremental => "Инкрементальный",
        BackupType.Differential => "Дифференциальный",
        _ => type.ToString()
    };

    public static string TypeShort(BackupType type) => type switch
    {
        BackupType.Full => "Полный",
        BackupType.Incremental => "Инкрем.",
        BackupType.Differential => "Дифф.",
        _ => type.ToString()
    };

    public static (Color Back, Color Fore) TypeColors(BackupType type) => type switch
    {
        BackupType.Full => (UiTheme.AccentSoft, UiTheme.Accent),
        BackupType.Incremental => (UiTheme.SuccessSoft, UiTheme.Success),
        BackupType.Differential => (UiTheme.WarningSoft, UiTheme.Warning),
        _ => (UiTheme.Page, UiTheme.TextSecondary)
    };

    public static string FullTypeDescription(BackupType type) => type switch
    {
        BackupType.Full =>
            "Полный: каждый запуск копирует все выбранные файлы заново. Такой набор автономен — для восстановления не нужны другие копии.",
        BackupType.Incremental =>
            "Инкрементальный: после первого полного копии сохраняют только изменения с момента предыдущего запуска. Восстановление последовательно применяет всю цепочку.",
        BackupType.Differential =>
            "Дифференциальный: после первого полного каждый набор копирует все изменения с момента последнего полного. Для восстановления нужны полный набор и один дифференциальный.",
        _ => string.Empty
    };

    public static string FrequencyName(ScheduleFrequency frequency) => frequency switch
    {
        ScheduleFrequency.Daily => "Ежедневно",
        ScheduleFrequency.Weekly => "По дням недели",
        ScheduleFrequency.Monthly => "Ежемесячно",
        _ => frequency.ToString()
    };

    public static string WeekdayShort(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Пн",
        DayOfWeek.Tuesday => "Вт",
        DayOfWeek.Wednesday => "Ср",
        DayOfWeek.Thursday => "Чт",
        DayOfWeek.Friday => "Пт",
        DayOfWeek.Saturday => "Сб",
        _ => "Вс"
    };

    public static string ScheduleSummary(ScheduleConfig? schedule)
    {
        if (schedule == null || !schedule.Enabled) return "Расписание отключено";
        var time = ScheduleCalculator.TryParseTime(schedule.Time, out var ts) ? PathUtil.FormatInvariantTime(ts) : schedule.Time;

        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
                return $"Ежедневно в {time}";
            case ScheduleFrequency.Weekly:
            {
                var days = schedule.DaysOfWeek?.Distinct().ToHashSet() ?? new HashSet<DayOfWeek>();
                if (days.Count == 0) return "Дни недели не выбраны";
                if (days.Count == 7) return $"Ежедневно в {time}";
                var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
                if (weekdays.All(days.Contains) && !days.Contains(DayOfWeek.Saturday) && !days.Contains(DayOfWeek.Sunday))
                    return $"По будням в {time}";
                if (days.Count == 2 && days.Contains(DayOfWeek.Saturday) && days.Contains(DayOfWeek.Sunday))
                    return $"По выходным в {time}";
                var order = string.Join(", ", WeekOrder.Where(days.Contains).Select(WeekdayShort));
                return $"По дням: {order}, в {time}";
            }
            case ScheduleFrequency.Monthly:
                return $"Ежемесячно, {schedule.DayOfMonth} числа в {time}";
            default:
                return schedule.Time;
        }
    }

    public static string SchedulePreview(ScheduleConfig schedule, DateTime? nowLocal = null)
    {
        if (!schedule.Enabled) return "Расписание отключено — задание можно запускать только вручную.";
        var now = nowLocal ?? DateTime.Now;
        var runs = ScheduleCalculator.GetNextRuns(schedule, now, 3);
        if (runs.Count == 0) return "Расписание настроено некорректно: проверьте дни и время.";
        var text = new StringBuilder("Следующие запуски: ");
        text.Append(string.Join(";  ", runs.Select(FormatRunShort)));
        text.Append(". Время местное.");
        return text.ToString();
    }

    public static string FormatRunShort(DateTime local) =>
        $"{local.Day} {ShortMonths[local.Month - 1]}, {local:HH:mm}";

    public static string FormatRunRelative(DateTime local, DateTime? now = null)
    {
        var n = now ?? DateTime.Now;
        if (local.Date == n.Date) return $"сегодня, {local:HH:mm}";
        if (local.Date == n.Date.AddDays(1)) return $"завтра, {local:HH:mm}";
        return FormatRunShort(local);
    }

    public static string FormatDateTime(DateTime utc) => utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Ru);

    public static string FormatDateTimeFull(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return $"{local.Day} {GenitiveMonths[local.Month - 1]} {local.Year} г., {local:HH:mm}";
    }

    public static string Plural(int count, string one, string few, string many)
    {
        var n = Math.Abs(count) % 100;
        if (n is >= 11 and <= 14) return many;
        return (n % 10) switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }

    public static string FilesWord(int n) => Plural(n, "файл", "файла", "файлов");
    public static string SetsWord(int n) => Plural(n, "комплект", "комплекта", "комплектов");
    public static string DaysWord(int n) => Plural(n, "день", "дня", "дней");
    public static string SourcesWord(int n) => Plural(n, "источник", "источника", "источников");

    public static string RetentionSummary(RetentionPolicy retention)
    {
        var parts = new List<string>();
        if (retention.LimitByAge) parts.Add($"хранить {retention.KeepDays} {DaysWord(retention.KeepDays)}");
        if (retention.LimitByCount) parts.Add($"не более {retention.KeepLastCount} последних версий");
        if (retention.AlwaysKeepFull) parts.Add($"всегда сохранять {retention.KeepFullCount} полн.");
        return parts.Count == 0 ? "правила не заданы" : string.Join("; ", parts);
    }

    public static string RetentionSentences(RetentionPolicy retention)
    {
        var sentences = new List<string>();
        if (retention.LimitByAge)
            sentences.Add($"Бэкапы старше {retention.KeepDays} {DaysWord(retention.KeepDays)} удаляются.");
        if (retention.LimitByCount)
            sentences.Add($"Хранятся только {retention.KeepLastCount} последних {SetsWord(retention.KeepLastCount)}.");
        if (retention.AlwaysKeepFull)
            sentences.Add($"Последние {retention.KeepFullCount} полных {Plural(retention.KeepFullCount, "копия", "копии", "копий")} не удаляются, даже если они старше срока.");
        if (sentences.Count == 0) return "Правила не включены — очистка ничего не удаляет.";
        return string.Join(" ", sentences) +
               " Базовые копии, необходимые для оставшихся инкрементальных или дифференциальных наборов, сохраняются до истечения срока зависимых копий.";
    }

    public static string DeltaText(BackupSetInfo set)
    {
        var parts = new List<string>();
        if (set.FilesAdded > 0) parts.Add($"+{set.FilesAdded}");
        if (set.FilesModified > 0) parts.Add($"~{set.FilesModified}");
        if (set.FilesDeleted > 0) parts.Add($"−{set.FilesDeleted}");
        return parts.Count == 0 ? "без изменений" : string.Join("  ", parts);
    }

    public static string ChainText(BackupSetInfo set, IReadOnlyDictionary<string, BackupSetInfo> byId)
    {
        if (set.Type == BackupType.Full) return "Автономная";
        if (string.IsNullOrEmpty(set.BaseSetId)) return "База не указана";
        return byId.TryGetValue(set.BaseSetId, out var baseSet)
            ? $"← {FormatDateTime(baseSet.CreatedUtc)}"
            : "← база отсутствует";
    }

    public static string ScheduleAndVssSummary(BackupJob job)
    {
        var schedule = job.Enabled ? ScheduleSummary(job.Schedule) : "Задание отключено";
        return $"{schedule} · {(job.UseVss ? "VSS" : "без VSS")}";
    }

    public static string JobTypeWithAutoFull(BackupJob job)
    {
        if (job.Type == BackupType.Full) return "Полный — каждый запуск";
        var suffix = job.FullEveryDays > 0
            ? $"новый полный каждые {job.FullEveryDays} {DaysWord(job.FullEveryDays)}"
            : "полный только при первом запуске или потере базы";
        return $"{TypeName(job.Type)} · {suffix}";
    }

    public static string ShortenPath(string path, int maxLength = 70)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLength) return path;
        var keep = Math.Max(10, maxLength - 1);
        return "…" + path[^keep..];
    }
}
