using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

/// <summary>
/// Переключение между двумя способами автозапуска: служба Windows (рекомендуется для серверов и постоянной работы)
/// и задачи Планировщика Windows (режим по умолчанию без службы). При установке службы задачи Планировщика
/// удаляются, чтобы не было двойных запусков; при удалении службы задачи создаются заново.
/// </summary>
public static class ServiceInstallHelper
{
    public static string ResolveExecutablePath()
    {
        var process = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(process) &&
            !Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return process;

        return Path.Combine(AppContext.BaseDirectory, "ShadowBackup.exe");
    }

    public static bool Install(IAppLogger? logger, out string? error, string? exePath = null)
    {
        error = null;
        exePath = string.IsNullOrWhiteSpace(exePath) ? ResolveExecutablePath() : exePath;

        if (!WindowsElevation.IsAdministrator())
        {
            error = "Для установки службы нужны права администратора.";
            return false;
        }

        // Сначала убираем задачи Планировщика, чтобы не было двух параллельных расписаний.
        BackupConfig? config = null;
        try
        {
            config = new ConfigStore().Load();
        }
        catch (Exception ex)
        {
            logger?.Warn($"Служба: не удалось прочитать настройки для снятия задач Планировщика — {ex.Message}");
        }

        if (config != null)
        {
            var tasks = new TaskSchedulerService(logger: logger);
            foreach (var job in config.Jobs)
            {
                var result = tasks.RemoveAllTasks(job.Id);
                foreach (var taskError in result.Errors)
                    logger?.Warn($"Служба: не удалось удалить задачу Планировщика задания «{job.Name}» — {taskError}");
            }
        }

        if (!WindowsServiceManager.Install(exePath, out error))
        {
            logger?.Error("Служба ShadowBackup не установлена: " + error);
            return false;
        }

        if (!WindowsServiceManager.Start(out var startError))
        {
            error = "Служба установлена, но не запустилась: " + startError;
            logger?.Error(error);
            return false;
        }

        logger?.Info($"Служба ShadowBackup установлена и запущена (исполняемый файл: {exePath}). Расписание теперь ведёт служба; задачи Планировщика Windows удалены.");
        return true;
    }

    /// <summary>
    /// Удаляет службу. При restoreTaskScheduler=true (удаление из настроек приложения) заново регистрирует
    /// задачи Планировщика Windows для всех заданий; при деинсталляции передаётся false.
    /// </summary>
    public static bool Uninstall(IAppLogger? logger, bool restoreTaskScheduler, out string? error)
    {
        error = null;
        if (!WindowsServiceManager.Uninstall(out error))
        {
            logger?.Error("Служба ShadowBackup не удалена: " + error);
            return false;
        }

        logger?.Info("Служба ShadowBackup остановлена и удалена.");
        if (!restoreTaskScheduler) return true;

        try
        {
            var config = new ConfigStore().Load();
            var tasks = new TaskSchedulerService(logger: logger);
            foreach (var job in config.Jobs)
            {
                var result = tasks.Apply(job);
                foreach (var taskError in result.Errors)
                    logger?.Warn($"Задание «{job.Name}»: не удалось зарегистрировать задачу Планировщика — {taskError}");
            }
            logger?.Info("Расписания заданий переведены обратно в Планировщик Windows.");
        }
        catch (Exception ex)
        {
            logger?.Warn("Не удалось перерегистрировать задачи Планировщика после удаления службы: " + ex.Message);
        }
        return true;
    }

    public static bool Start(IAppLogger? logger, out string? error)
    {
        if (WindowsServiceManager.Start(out error))
        {
            logger?.Info("Служба ShadowBackup запущена.");
            return true;
        }
        logger?.Error("Не удалось запустить службу ShadowBackup: " + error);
        return false;
    }

    public static bool Stop(IAppLogger? logger, out string? error)
    {
        if (WindowsServiceManager.Stop(out error))
        {
            logger?.Info("Служба ShadowBackup остановлена.");
            return true;
        }
        logger?.Error("Не удалось остановить службу ShadowBackup: " + error);
        return false;
    }
}
