using System.Diagnostics;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public sealed class CleanupResult
{
    public int TotalBefore { get; init; }
    public int KeptCount { get; init; }
    public int DeletedCount { get; init; }
    public int FailedCount { get; init; }
    public int RemainingCount { get; init; }
    public long FreedBytes { get; init; }
    public DateTime RunUtc { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed class CleanupService
{
    private readonly CatalogStore _catalog;
    private readonly IAppLogger? _logger;

    public CleanupService(IAppLogger? logger = null)
    {
        _logger = logger;
        _catalog = new CatalogStore(logger);
    }

    public CleanupResult Run(BackupJob job, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        var sw = Stopwatch.StartNew();
        var now = nowUtc ?? DateTime.UtcNow;
        var root = JobStorage.GetRoot(job);

        if (!Directory.Exists(PathUtil.Ext(root)))
        {
            sw.Stop();
            _logger?.Info($"Задание «{job.Name}»: очистка — папка хранения ещё не создана, удалять нечего.");
            return new CleanupResult { RunUtc = now, Duration = sw.Elapsed };
        }

        JobLock jobLock;
        try
        {
            jobLock = JobLock.Acquire(root);
        }
        catch (JobBusyException)
        {
            _logger?.Warn($"Задание «{job.Name}»: очистка не запущена — задание уже выполняется.");
            throw;
        }

        using var _ = jobLock;
        try
        {
            var catalog = _catalog.Load(root);
            var plan = RetentionPlanner.Plan(catalog.Sets, job.Retention ?? new RetentionPolicy(), now);
            var totalBefore = catalog.Sets.Count;

            var removeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long freed = 0;
            var deleted = 0;
            var failed = 0;

            foreach (var id in plan.DeleteIds)
            {
                var set = catalog.Sets.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
                if (set == null) continue;

                try
                {
                    var setDir = JobStorage.GetSetDir(root, id);
                    if (Directory.Exists(PathUtil.Ext(setDir)))
                    {
                        FileSystemUtil.DeleteDirectoryRobust(setDir);
                        freed += Math.Max(0, set.StoredBytes);
                    }
                    removeIds.Add(id);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BackupDataException)
                {
                    failed++;
                    _logger?.Error($"Задание «{job.Name}»: не удалось удалить набор {id} — {ex.Message}");
                }
            }

            if (removeIds.Count > 0)
            {
                catalog.Sets.RemoveAll(s => removeIds.Contains(s.Id));
                _catalog.Save(root, catalog);
            }

            sw.Stop();
            var remaining = catalog.Sets.Count;
            var summary = $"Задание «{job.Name}»: очистка завершена — удалено {deleted} из {plan.DeleteIds.Count} намеченных, " +
                          $"сохранено {plan.KeepIds.Count}, осталось в каталоге {remaining}, освобождено {FileSystemUtil.FormatBytes(freed)}" +
                          (failed > 0 ? $", ошибок удаления: {failed}" : string.Empty) +
                          $"; длительность {sw.Elapsed.TotalSeconds:0.0} с.";
            if (failed > 0) _logger?.Warn(summary); else _logger?.Info(summary);

            return new CleanupResult
            {
                TotalBefore = totalBefore,
                KeptCount = plan.KeepIds.Count,
                DeletedCount = deleted,
                FailedCount = failed,
                RemainingCount = remaining,
                FreedBytes = freed,
                RunUtc = now,
                Duration = sw.Elapsed
            };
        }
        catch (JobBusyException)
        {
            throw;
        }
        catch (BackupException ex)
        {
            _logger?.Error($"Задание «{job.Name}»: ошибка очистки — {ex.Message}");
            throw;
        }
        catch (ShadowBackupException ex)
        {
            _logger?.Error($"Задание «{job.Name}»: ошибка очистки — {ex.Message}");
            throw new BackupException($"Не удалось выполнить очистку: {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            _logger?.Error($"Задание «{job.Name}»: непредвиденная ошибка очистки — {ex.Message}");
            throw new BackupException($"Непредвиденная ошибка при очистке: {ex.Message}", ex);
        }
    }
}
