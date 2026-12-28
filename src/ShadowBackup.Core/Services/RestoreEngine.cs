using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public enum RestoreMode
{
    OriginalLocations = 0,
    AlternateFolder = 1
}

public sealed class RestoreOptions
{
    public RestoreMode Mode { get; init; } = RestoreMode.AlternateFolder;
    public string? TargetFolder { get; init; }
}

public sealed class RestoreResult
{
    public int FilesRestored { get; init; }
    public int DirectoriesRestored { get; init; }
    public long BytesRestored { get; init; }
    public int ChainLength { get; init; }
    public string TargetSummary { get; init; } = string.Empty;
    public TimeSpan Duration { get; init; }
}

public sealed class RestoreEngine
{
    private readonly CatalogStore _catalog;
    private readonly IAppLogger? _logger;

    public RestoreEngine(IAppLogger? logger = null)
    {
        _logger = logger;
        _catalog = new CatalogStore(logger);
    }

    public Task<RestoreResult> RestoreAsync(
        BackupJob job,
        string setId,
        RestoreOptions options,
        IProgress<BackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() => RestoreCore(job, setId, options, progress, cancellationToken), cancellationToken);
    }

    private RestoreResult RestoreCore(
        BackupJob job,
        string setId,
        RestoreOptions options,
        IProgress<BackupProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var root = JobStorage.GetRoot(job);

        JobLock jobLock;
        try
        {
            jobLock = JobLock.Acquire(root);
        }
        catch (JobBusyException)
        {
            _logger?.Warn($"Задание «{job.Name}»: восстановление не запущено — задание уже выполняется.");
            throw;
        }

        using var _ = jobLock;
        try
        {
            if (options.Mode == RestoreMode.AlternateFolder && string.IsNullOrWhiteSpace(options.TargetFolder))
                throw new BackupException("Укажите папку, в которую нужно восстановить копию.");

            var catalog = _catalog.Load(root);
            if (!catalog.Sets.Any(s => string.Equals(s.Id, setId, StringComparison.OrdinalIgnoreCase)))
                throw new BackupException("Выбранная резервная копия не найдена в каталоге задания.");

            var chain = ChainHelper.GetChain(catalog, root, setId);
            var sources = new Dictionary<string, ManifestSource>(StringComparer.OrdinalIgnoreCase);
            var state = new Dictionary<string, (ManifestEntry Entry, string SetDir)>(StringComparer.OrdinalIgnoreCase);

            foreach (var set in chain)
            {
                var manifest = _catalog.LoadManifest(root, set.Id);
                var setDir = JobStorage.GetSetDir(root, set.Id);
                foreach (var source in manifest.Sources)
                {
                    if (!PathUtil.IsSafeId(source.Id) || string.IsNullOrWhiteSpace(source.Root))
                        throw new BackupDataException($"Повреждено описание источников в наборе {set.Id}.");
                    sources[source.Id] = source;
                }

                foreach (var entry in manifest.Entries)
                {
                    if (!PathUtil.IsSafeId(entry.SourceId) || !PathUtil.IsSafeRelativePath(entry.RelativePath))
                        throw new BackupDataException($"Повреждена запись манифеста набора {set.Id}: «{entry.SourceId}/{entry.RelativePath}».");
                    var key = ChainHelper.MakeKey(entry.SourceId, entry.RelativePath);
                    if (entry.Change == ManifestChange.Delete)
                        state.Remove(key);
                    else
                        state[key] = (entry, setDir);
                }
            }

            string? alternateRoot = null;
            var alternateBases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string targetSummary;
            if (options.Mode == RestoreMode.AlternateFolder)
            {
                alternateRoot = PathUtil.NormalizePath(options.TargetFolder!);
                var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var source in sources.Values.OrderBy(s => s.Id, StringComparer.Ordinal))
                {
                    var baseLabel = PathUtil.MakeSourceLabel(source.Root);
                    var label = baseLabel;
                    var suffix = 2;
                    while (!usedLabels.Add(label)) label = $"{baseLabel}_{suffix++}";
                    alternateBases[source.Id] = Path.Combine(alternateRoot, label);
                }
                FileSystemUtil.EnsureDirectory(alternateRoot);
                targetSummary = alternateRoot;
            }
            else
            {
                targetSummary = "исходные папки";
            }

            foreach (var (entry, _) in state.Values)
            {
                if (!sources.ContainsKey(entry.SourceId))
                    throw new BackupDataException($"В цепочке отсутствует описание источника {entry.SourceId}, необходимого для восстановления.");
            }

            string MapTarget(ManifestEntry entry)
            {
                var baseDir = options.Mode == RestoreMode.OriginalLocations
                    ? sources[entry.SourceId].Root
                    : alternateBases[entry.SourceId];

                if (!Path.IsPathFullyQualified(baseDir))
                    throw new BackupDataException($"Некорректная исходная папка «{baseDir}». Восстановление в исходные папки невозможно; выберите отдельную папку.");

                var target = Path.GetFullPath(Path.Combine(baseDir, entry.RelativePath.Replace('\\', Path.DirectorySeparatorChar)));
                if (!PathUtil.IsSameOrInside(target, baseDir))
                    throw new BackupDataException($"Путь восстановления выходит за пределы целевой папки: «{entry.RelativePath}».");
                return target;
            }

            var directoryEntries = state.Values
                .Where(v => v.Entry.Kind == ManifestEntryKind.Directory)
                .OrderBy(v => v.Entry.RelativePath.Count(c => c == '\\'))
                .ThenBy(v => v.Entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var fileEntries = state.Values
                .Where(v => v.Entry.Kind == ManifestEntryKind.File)
                .OrderBy(v => v.Entry.SourceId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(v => v.Entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            progress?.Report(new BackupProgress { Phase = "Подготовка к восстановлению", Percent = 0, TotalItems = fileEntries.Count });

            // Сначала создаём папки, чтобы сохранить пустые каталоги.
            var directoriesRestored = 0;
            foreach (var (entry, _) in directoryEntries)
            {
                ct.ThrowIfCancellationRequested();
                var target = MapTarget(entry);
                try
                {
                    if (File.Exists(PathUtil.Ext(target)))
                        throw new BackupException($"Не удалось создать папку «{target}»: на её месте находится файл.");
                    Directory.CreateDirectory(PathUtil.Ext(target));
                    directoriesRestored++;
                }
                catch (BackupException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    throw new BackupException($"Не удалось создать папку «{target}»: {ex.Message}", ex);
                }
            }

            var totalFiles = fileEntries.Count;
            var totalBytes = fileEntries.Sum(v => Math.Max(0, v.Entry.Length));
            long processedBytes = 0;
            var processedFiles = 0;
            var progressGate = new object();
            var lastReportTicks = Stopwatch.GetTimestamp();

            void ReportRestoreProgress(string currentRelative, bool force)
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
                    progress?.Report(new BackupProgress
                    {
                        Phase = "Восстановление файлов",
                        CurrentItem = currentRelative,
                        Percent = percent,
                        ProcessedItems = filesDone,
                        TotalItems = totalFiles,
                        ProcessedBytes = Math.Min(bytesDone, totalBytes),
                        TotalBytes = totalBytes
                    });
                }
            }

            progress?.Report(new BackupProgress
            {
                Phase = "Восстановление файлов",
                Percent = totalFiles == 0 ? 1.0 : 0.0,
                ProcessedItems = 0,
                TotalItems = totalFiles,
                ProcessedBytes = 0,
                TotalBytes = totalBytes
            });

            // Файлы восстанавливаются параллельно: каждый пишется во временный файл, проверяется и атомарно заменяет цель.
            var restoreWorkers = ParallelFileWork.Run(fileEntries, job.CopyThreads, ct, (work, token) =>
            {
                var (entry, setDir) = work;
                var payloadPath = JobStorage.GetPayloadFile(setDir, entry.SourceId, entry.RelativePath);
                if (!File.Exists(PathUtil.Ext(payloadPath)))
                {
                    throw new BackupDataException(
                        $"Файл резервной копии отсутствует: «{entry.RelativePath}» (набор {Path.GetFileName(setDir)}). " +
                        "Цепочка резервных копий повреждена; восстановление остановлено.");
                }

                var target = MapTarget(entry);
                var targetDir = Path.GetDirectoryName(target);
                string? tempPath = null;
                try
                {
                    if (!string.IsNullOrEmpty(targetDir))
                        FileSystemUtil.EnsureDirectory(targetDir);
                    if (Directory.Exists(PathUtil.Ext(target)))
                        throw new BackupException($"Не удалось восстановить файл «{target}»: на его месте находится папка.");

                    tempPath = target + ".shadowbackup-restore-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                    var currentEntry = entry;
                    var (hash, bytes) = CopyPayloadAndHash(payloadPath, tempPath, token, delta =>
                    {
                        Interlocked.Add(ref processedBytes, delta);
                        ReportRestoreProgress(currentEntry.RelativePath, force: false);
                    });

                    if (!string.IsNullOrEmpty(entry.Sha256) && !hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new BackupDataException(
                            $"Проверка целостности не пройдена для файла «{entry.RelativePath}»: контрольная сумма не совпадает с записанной в манифесте. " +
                            "Файл в резервной копии повреждён; целевой файл не изменён.");
                    }

                    var extTarget = PathUtil.Ext(target);
                    if (File.Exists(extTarget))
                        File.SetAttributes(extTarget, FileAttributes.Normal);

                    File.Move(PathUtil.Ext(tempPath), extTarget, overwrite: true);
                    tempPath = null;

                    if (entry.LastWriteUtcTicks > 0)
                    {
                        try
                        {
                            File.SetLastWriteTimeUtc(extTarget, new DateTime(entry.LastWriteUtcTicks, DateTimeKind.Utc));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                        {
                            // Время изменения — не критичный атрибут; содержимое уже восстановлено и проверено.
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (BackupException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    throw new BackupException($"Не удалось восстановить файл «{target}»: {ex.Message}", ex);
                }
                finally
                {
                    if (tempPath != null)
                    {
                        try { if (File.Exists(PathUtil.Ext(tempPath))) File.Delete(PathUtil.Ext(tempPath)); }
                        catch { }
                    }
                }

                Interlocked.Increment(ref processedFiles);
                ReportRestoreProgress(entry.RelativePath, force: false);
            });

            ReportRestoreProgress(string.Empty, force: true);
            progress?.Report(new BackupProgress { Phase = "Готово", Percent = 1.0 });
            sw.Stop();

            var finalFiles = Volatile.Read(ref processedFiles);
            var finalBytes = Interlocked.Read(ref processedBytes);

            _logger?.Info(
                $"Задание «{job.Name}»: восстановление набора {setId} завершено (наборов в цепочке: {chain.Count}, " +
                $"файлов: {finalFiles}, папок: {directoriesRestored}, объём: {FileSystemUtil.FormatBytes(finalBytes)}, " +
                $"потоков восстановления: {restoreWorkers}, цель: {targetSummary}); длительность {sw.Elapsed.TotalSeconds:0.0} с.");

            return new RestoreResult
            {
                FilesRestored = finalFiles,
                DirectoriesRestored = directoriesRestored,
                BytesRestored = finalBytes,
                ChainLength = chain.Count,
                TargetSummary = targetSummary,
                Duration = sw.Elapsed
            };
        }
        catch (OperationCanceledException)
        {
            _logger?.Warn($"Задание «{job.Name}»: восстановление отменено. Уже восстановленные файлы остались на месте.");
            throw;
        }
        catch (JobBusyException)
        {
            throw;
        }
        catch (BackupException ex)
        {
            _logger?.Error($"Задание «{job.Name}»: ошибка восстановления — {ex.Message}");
            throw;
        }
        catch (ShadowBackupException ex)
        {
            _logger?.Error($"Задание «{job.Name}»: ошибка восстановления — {ex.Message}");
            throw new BackupException($"Не удалось восстановить резервную копию: {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            _logger?.Error($"Задание «{job.Name}»: непредвиденная ошибка восстановления — {ex.Message}");
            throw new BackupException($"Непредвиденная ошибка при восстановлении: {ex.Message}", ex);
        }
    }

    private static (string Sha256, long Bytes) CopyPayloadAndHash(string payloadPath, string tempPath, CancellationToken ct, Action<long>? onBytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = new FileStream(
            PathUtil.Ext(payloadPath), FileMode.Open, FileAccess.Read, FileShare.Read,
            131072, FileOptions.SequentialScan);
        using var output = new FileStream(
            PathUtil.Ext(tempPath), FileMode.CreateNew, FileAccess.Write, FileShare.None,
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
}
