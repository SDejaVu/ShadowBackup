using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public sealed class BackupEngine
{
    private readonly CatalogStore _catalog;
    private readonly VssService _vss;
    private readonly IAppLogger? _logger;

    public BackupEngine(IAppLogger? logger = null, VssService? vss = null)
    {
        _logger = logger;
        _catalog = new CatalogStore(logger);
        _vss = vss ?? new VssService(logger: logger);
    }

    public Task<BackupRunResult> RunAsync(BackupJob job, IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Task.Run(() => RunCore(job, progress, cancellationToken), cancellationToken);
    }

    private sealed class SourcePlan
    {
        public SourceItem Source { get; init; } = null!;
        public string FullPath { get; init; } = string.Empty;
        public string Root { get; init; } = string.Empty;
        public string? VolumeRoot { get; init; }
        public bool IsSingleFile { get; init; }
    }

    private sealed record Decision(BackupType Type, string? BaseSetId);

    private BackupRunResult RunCore(BackupJob job, IProgress<BackupProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var plannedType = job.Type;
        EnsureNoSourceDestinationOverlap(job);
        var root = JobStorage.GetRoot(job);

        JobLock jobLock;
        try
        {
            jobLock = JobLock.Acquire(root);
        }
        catch (JobBusyException)
        {
            _logger?.Warn($"Задание «{job.Name}»: уже выполняется — повторный запуск пропущен.");
            throw;
        }

        using var _ = jobLock;
        var activeSnapshots = new List<ShadowSnapshot>();
        string? setDir = null;
        RunStatusWriter? status = null;

        try
        {
            var startedUtc = DateTime.UtcNow;
            // Статус используется и для интерфейса, и для отображения прогресса фонового задания, запущенного Планировщиком.
            status = new RunStatusWriter(root, job, "backup", progress);

            var catalog = _catalog.Load(root);
            var decision = DecideBackup(root, job, catalog, startedUtc);
            var actualType = decision.Type;
            var baseSetId = decision.BaseSetId;

            status.Report(new BackupProgress
            {
                Phase = job.UseVss ? "Подготовка теневой копии" : "Подготовка",
                Percent = null
            });

            var plans = BuildSourcePlans(job, ct);
            var contexts = CreateReadContexts(job, plans, activeSnapshots, status, ct);
            var usedShadowCopy = activeSnapshots.Count > 0;

            // Восстанавливаем состояние базовой цепочки (для инкрементального/дифференциального режима).
            var baseState = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
            if (baseSetId != null)
            {
                try
                {
                    var chain = ChainHelper.GetChain(catalog, root, baseSetId);
                    baseState = ChainHelper.BuildStateFromChain(root, chain, _catalog);
                }
                catch (BackupDataException ex) when (job.Type != BackupType.Full)
                {
                    _logger?.Warn($"Задание «{job.Name}»: базовая цепочка недоступна ({ex.Message}); будет создан полный бэкап.");
                    actualType = BackupType.Full;
                    baseSetId = null;
                    baseState.Clear();
                }
            }

            status.Report(new BackupProgress { Phase = "Сканирование источников", Percent = null });
            var matcher = new ExclusionMatcher(job.ExcludePatterns);
            var scan = SourceScanner.Scan(
                job,
                contexts,
                matcher,
                sourcePath => status.Report(new BackupProgress
                {
                    Phase = "Сканирование источников",
                    CurrentItem = sourcePath,
                    Percent = null
                }),
                ct);

            if (scan.SkippedReparsePoints > 0)
            {
                _logger?.Warn($"Задание «{job.Name}»: пропущено символических ссылок и точек монтирования: {scan.SkippedReparsePoints}.");
            }

            var deletes = new List<ManifestEntry>();
            var upsertDirs = new List<ManifestEntry>();
            var upsertFiles = new List<ManifestEntry>();
            var fileCopies = new List<(ScannedItem Item, ManifestEntry Entry)>();
            var filesAdded = 0;
            var filesModified = 0;
            var filesDeleted = 0;

            foreach (var baseEntry in baseState.Values)
            {
                if (scan.Items.ContainsKey(ChainHelper.MakeKey(baseEntry.SourceId, baseEntry.RelativePath))) continue;
                deletes.Add(new ManifestEntry
                {
                    SourceId = baseEntry.SourceId,
                    RelativePath = baseEntry.RelativePath,
                    Kind = baseEntry.Kind,
                    Change = ManifestChange.Delete
                });
                if (baseEntry.Kind == ManifestEntryKind.File) filesDeleted++;
            }

            foreach (var item in scan.Items.Values)
            {
                var hasBase = baseState.TryGetValue(item.Key, out var baseEntry);
                if (hasBase && baseEntry != null)
                {
                    var sameKind = (baseEntry.Kind == ManifestEntryKind.File) == !item.IsDirectory;
                    if (sameKind && (item.IsDirectory || (baseEntry.Length == item.Length && baseEntry.LastWriteUtcTicks == item.LastWriteUtcTicks)))
                        continue;
                }

                var entry = new ManifestEntry
                {
                    SourceId = item.SourceId,
                    RelativePath = item.RelativePath,
                    Kind = item.IsDirectory ? ManifestEntryKind.Directory : ManifestEntryKind.File,
                    Change = ManifestChange.Upsert,
                    Length = item.Length,
                    LastWriteUtcTicks = item.LastWriteUtcTicks
                };

                if (item.IsDirectory)
                {
                    upsertDirs.Add(entry);
                }
                else
                {
                    upsertFiles.Add(entry);
                    fileCopies.Add((item, entry));
                    if (hasBase && baseEntry!.Kind == ManifestEntryKind.File) filesModified++;
                    else filesAdded++;
                }
            }

            deletes.Sort(CompareEntries);
            upsertDirs.Sort(CompareEntries);
            upsertFiles.Sort(CompareEntries);
            var entries = new List<ManifestEntry>(deletes.Count + upsertDirs.Count + upsertFiles.Count);
            entries.AddRange(deletes);
            entries.AddRange(upsertDirs);
            entries.AddRange(upsertFiles);

            var setId = CreateSetId(root, startedUtc);
            setDir = JobStorage.GetSetDir(root, setId);
            Directory.CreateDirectory(PathUtil.Ext(setDir));

            var totalBytes = fileCopies.Sum(x => x.Item.Length);
            var totalFiles = fileCopies.Count;
            long processedBytes = 0;
            var processedFiles = 0;
            var progressGate = new object();
            var lastReportTicks = Stopwatch.GetTimestamp();

            void ReportCopyProgress(string currentRelative, bool force)
            {
                var now = Stopwatch.GetTimestamp();
                if (!force && Stopwatch.GetElapsedTime(lastReportTicks, now) < TimeSpan.FromMilliseconds(120)) return;
                lock (progressGate)
                {
                    now = Stopwatch.GetTimestamp();
                    if (!force && Stopwatch.GetElapsedTime(lastReportTicks, now) < TimeSpan.FromMilliseconds(120)) return;
                    lastReportTicks = now;
                    var bytesDone = Interlocked.Read(ref processedBytes);
                    var filesDone = Volatile.Read(ref processedFiles);
                    var percent = totalBytes > 0
                        ? Math.Clamp((double)bytesDone / totalBytes, 0, 1)
                        : (totalFiles > 0 ? Math.Clamp((double)filesDone / totalFiles, 0, 1) : 1);
                    status.Report(new BackupProgress
                    {
                        Phase = "Копирование файлов",
                        CurrentItem = currentRelative,
                        Percent = percent,
                        ProcessedItems = filesDone,
                        TotalItems = totalFiles,
                        ProcessedBytes = Math.Min(bytesDone, totalBytes),
                        TotalBytes = totalBytes
                    });
                }
            }

            status.Report(new BackupProgress
            {
                Phase = "Копирование файлов",
                Percent = totalFiles == 0 ? 1.0 : 0.0,
                ProcessedItems = 0,
                TotalItems = totalFiles,
                ProcessedBytes = 0,
                TotalBytes = totalBytes
            });

            // Независимые файлы копируются параллельно; манифест и цепочка при этом остаются строго последовательными.
            var copyWorkers = ParallelFileWork.Run(fileCopies, job.CopyThreads, ct, (work, token) =>
            {
                var (item, entry) = work;
                var ctx = contexts[item.SourceId];
                var readPath = PathUtil.Combine(ctx.ReadRoot, item.RelativePath);
                var payloadPath = JobStorage.GetPayloadFile(setDir, item.SourceId, item.RelativePath);

                try
                {
                    FileSystemUtil.EnsureDirectory(Path.GetDirectoryName(payloadPath)!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new BackupException($"Не удалось создать папку для копии файла «{item.RelativePath}»: {ex.Message}", ex);
                }

                string hash;
                long bytes;
                try
                {
                    var currentRelative = item.RelativePath;
                    (hash, bytes) = CopyFileAndHash(readPath, payloadPath, token, delta =>
                    {
                        Interlocked.Add(ref processedBytes, delta);
                        ReportCopyProgress(currentRelative, force: false);
                    });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new BackupException($"Не удалось скопировать файл «{ctx.Root}\\{item.RelativePath}»: {ex.Message}", ex);
                }

                entry.Sha256 = hash;
                entry.Length = bytes;
                Interlocked.Increment(ref processedFiles);
                ReportCopyProgress(item.RelativePath, force: false);
            });

            ReportCopyProgress(string.Empty, force: true);

            status.Report(new BackupProgress
            {
                Phase = "Сохранение метаданных",
                Percent = 1.0,
                ProcessedItems = totalFiles,
                TotalItems = totalFiles,
                ProcessedBytes = totalBytes,
                TotalBytes = totalBytes
            });

            var completedUtc = DateTime.UtcNow;
            var manifest = new BackupManifest
            {
                SetId = setId,
                JobId = job.Id,
                Type = actualType,
                CreatedUtc = startedUtc,
                CompletedUtc = completedUtc,
                BaseSetId = baseSetId,
                Sources = scan.Sources.ToList(),
                Entries = entries
            };
            _catalog.SaveManifest(setDir, manifest);

            var storedBytes = fileCopies.Sum(x => x.Entry.Length);
            var info = new BackupSetInfo
            {
                Id = setId,
                Type = actualType,
                CreatedUtc = startedUtc,
                CompletedUtc = completedUtc,
                BaseSetId = baseSetId,
                StoredBytes = storedBytes,
                SnapshotBytes = scan.TotalFileBytes,
                FilesAdded = filesAdded,
                FilesModified = filesModified,
                FilesDeleted = filesDeleted,
                TotalFiles = scan.FileCount
            };

            catalog.JobId = job.Id;
            catalog.Sets.Add(info);
            _catalog.Save(root, catalog);
            // Набор учтён в каталоге — с этого момента он завершён и не должен удаляться как частичный.
            setDir = null;

            var chainLength = 1;
            if (baseSetId != null)
            {
                try { chainLength = ChainHelper.GetChain(catalog, root, baseSetId).Count + 1; }
                catch (BackupDataException) { chainLength = 1; }
            }

            sw.Stop();
            var typeLabel = actualType switch
            {
                BackupType.Full => "полный",
                BackupType.Incremental => "инкрементальный",
                _ => "дифференциальный"
            };
            _logger?.Info(
                $"Задание «{job.Name}»: создан {typeLabel} бэкап {setId}: скопировано {totalFiles} файл(ов) на {FileSystemUtil.FormatBytes(storedBytes)}, " +
                $"добавлено {filesAdded}, изменено {filesModified}, удалено {filesDeleted}, всего файлов в снимке {scan.FileCount}; " +
                $"потоков копирования: {copyWorkers}; VSS: {(usedShadowCopy ? "да" : "нет")}; длительность {sw.Elapsed.TotalSeconds:0.0} с.");

            status.Report(new BackupProgress { Phase = "Готово", Percent = 1.0 });

            return new BackupRunResult
            {
                Set = info,
                Catalog = catalog,
                ChainLabel = chainLength > 1 ? $"{chainLength} набора(ов)" : "Автономная",
                UsedShadowCopy = usedShadowCopy,
                Duration = sw.Elapsed,
                StorageRoot = root,
                PlannedType = plannedType
            };
        }
        catch (OperationCanceledException)
        {
            if (setDir != null) TryDeletePartialSet(job, setDir);
            _logger?.Warn($"Задание «{job.Name}»: операция отменена, незавершённая копия удалена.");
            throw;
        }
        catch (JobBusyException)
        {
            throw;
        }
        catch (BackupException ex)
        {
            if (setDir != null) TryDeletePartialSet(job, setDir);
            _logger?.Error($"Задание «{job.Name}»: ошибка — {ex.Message}");
            throw;
        }
        catch (Exception ex)
        {
            if (setDir != null) TryDeletePartialSet(job, setDir);
            _logger?.Error($"Задание «{job.Name}»: непредвиденная ошибка — {ex.Message}");
            throw new BackupException($"Непредвиденная ошибка при создании резервной копии: {ex.Message}", ex);
        }
        finally
        {
            DeleteSnapshots(activeSnapshots);
            status?.Complete();
        }
    }

    private void TryDeletePartialSet(BackupJob job, string setDir)
    {
        try
        {
            FileSystemUtil.DeleteDirectoryRobust(setDir);
        }
        catch (Exception ex)
        {
            _logger?.Warn($"Задание «{job.Name}»: не удалось удалить незавершённую копию «{setDir}»: {ex.Message}");
        }
    }

    /// <summary>Не даём создать папку хранения внутри источника (и наоборот) даже при ручном изменении конфигурации.</summary>
    private static void EnsureNoSourceDestinationOverlap(BackupJob job)
    {
        string destFull;
        try
        {
            destFull = PathUtil.NormalizePath(job.Destination ?? string.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new BackupException($"Некорректная папка назначения «{job.Destination}»: {ex.Message}", ex);
        }

        foreach (var source in job.Sources)
        {
            string full;
            try { full = PathUtil.NormalizePath(source.Path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }

            if (PathUtil.IsSameOrInside(destFull, full) || PathUtil.IsSameOrInside(full, destFull))
                throw new BackupException($"Папка назначения «{destFull}» и источник «{full}» не должны совпадать или вкладываться друг в друга.");
        }
    }

    private List<SourcePlan> BuildSourcePlans(BackupJob job, CancellationToken ct)
    {
        var plans = new List<SourcePlan>();
        foreach (var source in job.Sources)
        {
            ct.ThrowIfCancellationRequested();
            if (!PathUtil.IsSafeId(source.Id))
                throw new BackupException($"Некорректный внутренний идентификатор источника «{source.Id}».");
            string full;
            try
            {
                full = PathUtil.NormalizePath(source.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new BackupException($"Некорректный путь источника «{source.Path}»: {ex.Message}", ex);
            }

            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(PathUtil.Ext(full));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new BackupException($"Источник недоступен: «{full}». Подключите диск или измените задание. ({ex.Message})", ex);
            }

            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new BackupException($"Источник «{full}» является символической ссылкой или точкой монтирования. Укажите реальную папку или файл.");

            var isFile = (attrs & FileAttributes.Directory) == 0;
            var rootDir = isFile ? Path.GetDirectoryName(full) : full;
            if (string.IsNullOrEmpty(rootDir))
                throw new BackupException($"Не удалось определить папку для источника «{full}».");

            // Защита от рекурсивного копирования, даже если конфигурацию изменили вручную.
            try
            {
                var destFull = PathUtil.NormalizePath(job.Destination ?? string.Empty);
                if (PathUtil.IsSameOrInside(destFull, full) || PathUtil.IsSameOrInside(full, destFull))
                    throw new BackupException($"Папка назначения «{destFull}» и источник «{full}» не должны совпадать или вкладываться друг в друга.");
            }
            catch (BackupException)
            {
                throw;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new BackupException($"Некорректная папка назначения «{job.Destination}»: {ex.Message}", ex);
            }

            var volumeRoot = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(volumeRoot) && !PathUtil.IsDriveRootPath(volumeRoot))
                volumeRoot = null;

            plans.Add(new SourcePlan
            {
                Source = source,
                FullPath = full,
                Root = rootDir,
                VolumeRoot = volumeRoot,
                IsSingleFile = isFile
            });
        }
        return plans;
    }

    private Dictionary<string, SourceReadContext> CreateReadContexts(
        BackupJob job,
        List<SourcePlan> plans,
        List<ShadowSnapshot> activeSnapshots,
        IProgress<BackupProgress>? progress,
        CancellationToken ct)
    {
        var snapshotsByVolume = new Dictionary<string, ShadowSnapshot>(StringComparer.OrdinalIgnoreCase);

        if (job.UseVss)
        {
            var volumes = plans.Where(p => p.VolumeRoot != null)
                .Select(p => p.VolumeRoot!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (plans.Any(p => p.VolumeRoot == null))
                _logger?.Warn($"Задание «{job.Name}»: для сетевых или нелокальных источников теневое копирование недоступно — они читаются напрямую.");

            foreach (var volume in volumes)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new BackupProgress
                {
                    Phase = "Создание теневой копии",
                    CurrentItem = volume,
                    Percent = null
                });

                try
                {
                    var snapshot = _vss.CreateSnapshotAsync(volume, ct).GetAwaiter().GetResult();
                    activeSnapshots.Add(snapshot);
                    snapshotsByVolume[volume] = snapshot;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    DeleteSnapshots(activeSnapshots);
                    snapshotsByVolume.Clear();
                    if (job.FallbackToLive)
                    {
                        _logger?.Warn($"Задание «{job.Name}»: теневая копия тома {volume} недоступна ({ex.Message}); используется резервный режим без VSS — открытые файлы могут быть скопированы несогласованно.");
                        break;
                    }
                    throw new BackupException(
                        $"Не удалось создать теневую копию тома {volume}: {ex.Message} " +
                        "Запустите программу от имени администратора или включите в задании резервный режим без VSS.", ex);
                }
            }
        }
        else
        {
            _logger?.Info($"Задание «{job.Name}»: теневое копирование отключено, файлы читаются напрямую.");
        }

        var contexts = new Dictionary<string, SourceReadContext>(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in plans)
        {
            var readPath = plan.IsSingleFile ? plan.Root : plan.FullPath;
            string readRoot;
            if (plan.VolumeRoot != null && snapshotsByVolume.TryGetValue(plan.VolumeRoot, out var snapshot))
            {
                try
                {
                    readRoot = VssService.MapToSnapshotPath(readPath, plan.VolumeRoot, snapshot.DeviceObject);
                }
                catch (ArgumentException ex)
                {
                    throw new BackupException($"Не удалось сопоставить путь источника «{plan.Source.Path}» с теневым томом: {ex.Message}", ex);
                }
            }
            else
            {
                readRoot = readPath;
            }

            contexts[plan.Source.Id] = new SourceReadContext
            {
                SourceId = plan.Source.Id,
                OriginalPath = plan.FullPath,
                Root = plan.Root,
                ReadRoot = readRoot,
                IsSingleFile = plan.IsSingleFile
            };
        }
        return contexts;
    }

    private void DeleteSnapshots(List<ShadowSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return;
        var copy = snapshots.ToList();
        snapshots.Clear();
        for (var i = copy.Count - 1; i >= 0; i--)
        {
            try
            {
                _vss.DeleteSnapshotAsync(copy[i].Id, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger?.Warn($"Не удалось удалить теневую копию {copy[i].Id} ({copy[i].VolumeRoot}): {ex.Message}");
            }
        }
    }

    private Decision DecideBackup(string root, BackupJob job, BackupCatalog catalog, DateTime nowUtc)
    {
        if (job.Type == BackupType.Full) return new Decision(BackupType.Full, null);
        if (catalog.Sets.Count == 0) return new Decision(BackupType.Full, null);

        var ordered = ChainHelper.OrderAscending(catalog.Sets);
        var last = ordered[^1];
        var latestFull = ordered.LastOrDefault(s => s.Type == BackupType.Full);
        if (latestFull == null) return new Decision(BackupType.Full, null);

        if (!ChainHelper.TryGetChain(catalog, root, last.Id, out _, out _))
            return new Decision(BackupType.Full, null);

        var fullDue = job.FullEveryDays > 0 && (nowUtc - latestFull.CreatedUtc).TotalDays >= job.FullEveryDays;

        if (job.Type == BackupType.Incremental)
            return fullDue ? new Decision(BackupType.Full, null) : new Decision(BackupType.Incremental, last.Id);

        // Дифференциальный: база — последний полный набор.
        if (!ChainHelper.TryGetChain(catalog, root, latestFull.Id, out _, out _))
            return new Decision(BackupType.Full, null);
        return fullDue ? new Decision(BackupType.Full, null) : new Decision(BackupType.Differential, latestFull.Id);
    }

    private static (string Sha256, long Bytes) CopyFileAndHash(string readPath, string payloadPath, CancellationToken ct, Action<long>? onBytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = new FileStream(
            PathUtil.Ext(readPath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            131072, FileOptions.SequentialScan);
        using var output = new FileStream(
            PathUtil.Ext(payloadPath), FileMode.CreateNew, FileAccess.Write, FileShare.None,
            131072, FileOptions.SequentialScan);

        var buffer = ArrayPool<byte>.Shared.Rent(131072);
        long total = 0;
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
                total += read;
                onBytes?.Invoke(read);
            }
            output.Flush(flushToDisk: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), total);
    }

    private static int CompareEntries(ManifestEntry a, ManifestEntry b)
    {
        var c = StringComparer.OrdinalIgnoreCase.Compare(a.SourceId, b.SourceId);
        return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
    }

    private static string CreateSetId(string root, DateTime startedUtc)
    {
        var stamp = startedUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var suffix = Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
            var id = $"{stamp}-{suffix}";
            var dir = JobStorage.GetSetDir(root, id);
            if (!Directory.Exists(PathUtil.Ext(dir)) && !File.Exists(PathUtil.Ext(dir))) return id;
        }
        throw new BackupException("Не удалось подобрать уникальное имя для новой резервной копии.");
    }
}
