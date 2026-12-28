using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public static class JobValidator
{
    public static bool TryValidate(BackupJob job, bool checkSourcesExist, out string error)
    {
        error = string.Empty;
        if (job == null)
        {
            error = "Задание не создано.";
            return false;
        }

        var name = job.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            error = "Укажите название задания.";
            return false;
        }
        if (name.Length > 100)
        {
            error = "Название задания не должно превышать 100 символов.";
            return false;
        }

        if (job.Sources == null || job.Sources.Count == 0)
        {
            error = "Добавьте хотя бы один источник (папку или файл).";
            return false;
        }

        string destFull;
        try
        {
            destFull = PathUtil.NormalizePath(job.Destination ?? string.Empty);
        }
        catch (Exception ex)
        {
            error = "Некорректная папка назначения: " + ex.Message;
            return false;
        }

        if (!Path.IsPathFullyQualified(destFull))
        {
            error = "Папка назначения должна быть указана полным путём.";
            return false;
        }

        var seenSourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourcePaths = new List<string>();
        foreach (var source in job.Sources)
        {
            string full;
            try
            {
                full = PathUtil.NormalizePath(source.Path ?? string.Empty);
            }
            catch (Exception ex)
            {
                error = $"Некорректный путь источника «{source.Path}»: {ex.Message}";
                return false;
            }

            if (!Path.IsPathFullyQualified(full))
            {
                error = $"Источник «{source.Path}» должен быть указан полным путём.";
                return false;
            }

            if (checkSourcesExist && !File.Exists(PathUtil.Ext(full)) && !Directory.Exists(PathUtil.Ext(full)))
            {
                error = $"Источник недоступен: «{full}». Подключите диск или измените задание.";
                return false;
            }

            if (!seenSourcePaths.Add(full))
            {
                error = $"Источник «{full}» добавлен дважды.";
                return false;
            }

            if (PathUtil.IsSameOrInside(destFull, full))
            {
                error = $"Папка назначения не должна находиться внутри источника «{full}». Иначе копии будут попадать в собственный бэкап.";
                return false;
            }
            if (PathUtil.IsSameOrInside(full, destFull))
            {
                error = $"Источник «{full}» не должен находиться внутри папки назначения «{destFull}».";
                return false;
            }

            foreach (var other in sourcePaths)
            {
                if (PathUtil.IsSameOrInside(full, other) || PathUtil.IsSameOrInside(other, full))
                {
                    error = $"Источники не должны совпадать или вкладываться друг в друга: «{other}» и «{full}».";
                    return false;
                }
            }
            sourcePaths.Add(full);
        }

        if (!Enum.IsDefined(job.Type))
        {
            error = "Неизвестный тип резервного копирования.";
            return false;
        }

        if (job.FullEveryDays < 0 || job.FullEveryDays > 365)
        {
            error = "Интервал создания нового полного бэкапа должен быть от 0 до 365 дней.";
            return false;
        }

        if (job.CopyThreads < 0 || job.CopyThreads > ParallelFileWork.MaxWorkers)
        {
            error = $"Количество потоков копирования должно быть от 0 до {ParallelFileWork.MaxWorkers} (0 — автоматически).";
            return false;
        }

        if (job.Enabled && job.Schedule.Enabled && !ValidateSchedule(job.Schedule, "расписания копирования", out error))
            return false;
        if (job.Enabled && job.CleanupSchedule.Enabled && !ValidateSchedule(job.CleanupSchedule, "расписания очистки", out error))
            return false;

        var retention = job.Retention;
        if (!retention.LimitByAge && !retention.LimitByCount && !retention.AlwaysKeepFull)
        {
            error = "В правилах хранения должен быть включён хотя бы один пункт.";
            return false;
        }
        if (retention.LimitByAge && (retention.KeepDays < 1 || retention.KeepDays > 3650))
        {
            error = "Срок хранения должен быть от 1 до 3650 дней.";
            return false;
        }
        if (retention.LimitByCount && (retention.KeepLastCount < 1 || retention.KeepLastCount > 10000))
        {
            error = "Количество хранимых версий должно быть от 1 до 10 000.";
            return false;
        }
        if (retention.AlwaysKeepFull && (retention.KeepFullCount < 1 || retention.KeepFullCount > 1000))
        {
            error = "Количество полных копий, которые всегда сохраняются, должно быть от 1 до 1000.";
            return false;
        }

        return true;
    }

    public static bool ValidateSchedule(ScheduleConfig schedule, string owner, out string error)
    {
        error = string.Empty;
        if (schedule == null)
        {
            error = $"Не задано расписание ({owner}).";
            return false;
        }
        if (!ScheduleCalculator.TryParseTime(schedule.Time, out _))
        {
            error = $"Укажите время в формате ЧЧ:ММ для {owner}.";
            return false;
        }

        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
                return true;
            case ScheduleFrequency.Weekly:
                if (schedule.DaysOfWeek == null || schedule.DaysOfWeek.Count == 0)
                {
                    error = $"Выберите хотя бы один день недели для {owner}.";
                    return false;
                }
                return true;
            case ScheduleFrequency.Monthly:
                if (schedule.DayOfMonth < 1 || schedule.DayOfMonth > 28)
                {
                    error = $"День месяца для {owner} должен быть от 1 до 28 (чтобы расписание работало в любом месяце).";
                    return false;
                }
                return true;
            default:
                error = $"Неизвестная периодичность в {owner}.";
                return false;
        }
    }
}
