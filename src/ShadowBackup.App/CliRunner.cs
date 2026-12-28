using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Services;

namespace ShadowBackup.App;

/// <summary>Невидимый режим для задач Планировщика Windows: --run-job и --cleanup-job.</summary>
internal static class CliRunner
{
    public static async Task<int> RunAsync(string[] args)
    {
        var logger = new FileLogger();
        try
        {
            var command = args[0].ToLowerInvariant();
            if (command == "--uninstall-tasks")
            {
                return RemoveScheduledTasks(logger);
            }
            if (args.Length < 2 || !Guid.TryParse(args[1], out var jobId))
            {
                logger.Error($"{command}: не указан корректный идентификатор задания.");
                return 1;
            }

            var config = new ConfigStore().Load();
            var job = config.Jobs.FirstOrDefault(j => j.Id == jobId);
            if (job == null)
            {
                logger.Error($"{command}: задание {jobId} не найдено в настройках.");
                return 1;
            }

            var scheduled = args.Any(a => string.Equals(a, "--scheduled", StringComparison.OrdinalIgnoreCase));

            if (command == "--run-job")
            {
                if (!job.Enabled || !job.Schedule.Enabled)
                {
                    logger.Info($"Задание «{job.Name}»: плановый запуск пропущен — задание или его расписание отключено.");
                    return 0;
                }
                if (!scheduled) logger.Info($"Задание «{job.Name}»: ручной запуск из командной строки.");
                var engine = new BackupEngine(logger);
                await engine.RunAsync(job).ConfigureAwait(false);
                return 0;
            }

            if (command == "--cleanup-job")
            {
                if (!job.Enabled || !job.CleanupSchedule.Enabled)
                {
                    logger.Info($"Задание «{job.Name}»: плановая очистка пропущена — задание или расписание очистки отключено.");
                    return 0;
                }
                if (!scheduled) logger.Info($"Задание «{job.Name}»: ручная очистка из командной строки.");
                new CleanupService(logger).Run(job);
                return 0;
            }

            logger.Error($"Неизвестная команда: {command}");
            return 1;
        }
        catch (JobBusyException)
        {
            // Задание уже выполняется другим процессом. Для Планировщика это не ошибка: следующий запуск по расписанию сработает позже.
            return 0;
        }
        catch (BackupException)
        {
            // Движок уже записал подробность в журнал.
            return 1;
        }
        catch (ShadowBackupException ex)
        {
            logger.Error(ex.Message);
            return 1;
        }
        catch (Exception ex)
        {
            logger.Error("Непредвиденная ошибка CLI: " + ex);
            return 1;
        }
    }

    /// <summary>Удаляет задачи Планировщика Windows всех заданий перед деинсталляцией (вызывается установщиком).</summary>
    private static int RemoveScheduledTasks(FileLogger logger)
    {
        try
        {
            logger.Info("Деинсталляция: удаление задач Планировщика Windows...");
            var config = new ConfigStore().Load();
            var scheduler = new TaskSchedulerService(logger: logger);
            var errors = new List<string>();
            foreach (var job in config.Jobs)
            {
                var result = scheduler.RemoveAllTasks(job.Id);
                if (result.Errors.Count == 0)
                {
                    logger.Info($"Задание «{job.Name}»: задачи расписания удалены (или отсутствовали).");
                }
                else
                {
                    foreach (var error in result.Errors)
                    {
                        logger.Warn($"Задание «{job.Name}»: {error}");
                        errors.Add(error);
                    }
                }
            }

            if (config.Jobs.Count == 0) logger.Info("В настройках нет заданий — задачи расписания удалять не требуется.");
            if (errors.Count > 0)
            {
                logger.Warn($"Не удалось удалить часть задач расписания: {errors.Count}. Возможно, требуются права администратора.");
                return 1;
            }
            logger.Info("Задачи Планировщика Windows удалены.");
            return 0;
        }
        catch (Exception ex)
        {
            logger.Error("Деинсталляция: не удалось удалить задачи расписания — " + ex.Message);
            return 1;
        }
    }
}
