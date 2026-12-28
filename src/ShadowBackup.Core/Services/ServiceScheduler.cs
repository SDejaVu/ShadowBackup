using System.Text.Json;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

public sealed class ServiceJobState
{
    public DateTime? LastBackupOccurrenceUtc { get; set; }
    public DateTime? LastCleanupOccurrenceUtc { get; set; }
    public DateTime? LastBackupAttemptUtc { get; set; }
    public DateTime? LastCleanupAttemptUtc { get; set; }
}

public sealed class ServiceState
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, ServiceJobState> Jobs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ServiceTickResult
{
    public int BackupsStarted { get; set; }
    public int CleanupsStarted { get; set; }
}

/// <summary>
/// Планировщик фоновой службы: периодически читает актуальную конфигурацию и запускает
/// задания копирования и очистки по расписанию без участия Планировщика Windows.
/// </summary>
public sealed class ServiceScheduler
{
    public const string StateFileName = "service-state.json";
    private const string ServiceLogPrefix = "Служба ShadowBackup";

    private readonly ConfigStore _configStore;
    private readonly IAppLogger? _logger;
    private readonly BackupEngine _backupEngine;
    private readonly CleanupService _cleanupService;
    private readonly string _statePath;
    private readonly object _stateGate = new();

    public string StatePath => _statePath;

    public ServiceScheduler(
        IAppLogger? logger = null,
        ConfigStore? configStore = null,
        BackupEngine? backupEngine = null,
        CleanupService? cleanupService = null,
        string? statePath = null)
    {
        _logger = logger;
        _configStore = configStore ?? new ConfigStore();
        _backupEngine = backupEngine ?? new BackupEngine(logger);
        _cleanupService = cleanupService ?? new CleanupService(logger);
        _statePath = statePath ?? Path.Combine(AppPaths.DataDir, StateFileName);
    }

    /// <summary>
    /// Один проход планировщика. При первом обнаружении задания запоминает текущее положение расписания
    /// (прошлые запуски не выполняются). Пропущенный запуск (служба была остановлена) выполняется один раз.
    /// </summary>
    public ServiceTickResult Tick(DateTime? nowLocal = null, CancellationToken cancellationToken = default)
    {
        var now = nowLocal ?? DateTime.Now;
        var config = _configStore.Load();
        var result = new ServiceTickResult();

        lock (_stateGate)
        {
            var state = LoadState();
            foreach (var job in config.Jobs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!job.Enabled) continue;

                var key = job.Id.ToString("D");
                var isNewJob = !state.Jobs.TryGetValue(key, out var jobState);
                if (jobState == null)
                {
                    jobState = new ServiceJobState();
                    state.Jobs[key] = jobState;
                    isNewJob = true;
                }

                var backupOccurrence = job.Schedule.Enabled ? ScheduleCalculator.GetPreviousOccurrence(job.Schedule, now) : null;
                var cleanupOccurrence = job.CleanupSchedule.Enabled ? ScheduleCalculator.GetPreviousOccurrence(job.CleanupSchedule, now) : null;
                var stateChanged = false;

                if (isNewJob)
                {
                    jobState.LastBackupOccurrenceUtc = backupOccurrence?.ToUniversalTime();
                    jobState.LastCleanupOccurrenceUtc = cleanupOccurrence?.ToUniversalTime();
                    stateChanged = true;
                    _logger?.Info($"{ServiceLogPrefix}: задание «{job.Name}» поставлено на учёт — плановые запуски начнутся с ближайшего расписания.");
                }
                else
                {
                    var backupDue = false;
                    var cleanupDue = false;

                    if (backupOccurrence.HasValue)
                    {
                        var occurrenceUtc = backupOccurrence.Value.ToUniversalTime();
                        if (!jobState.LastBackupOccurrenceUtc.HasValue)
                        {
                            jobState.LastBackupOccurrenceUtc = occurrenceUtc;
                            stateChanged = true;
                        }
                        else if (occurrenceUtc > jobState.LastBackupOccurrenceUtc.Value)
                        {
                            backupDue = true;
                        }
                    }

                    if (cleanupOccurrence.HasValue)
                    {
                        var occurrenceUtc = cleanupOccurrence.Value.ToUniversalTime();
                        if (!jobState.LastCleanupOccurrenceUtc.HasValue)
                        {
                            jobState.LastCleanupOccurrenceUtc = occurrenceUtc;
                            stateChanged = true;
                        }
                        else if (occurrenceUtc > jobState.LastCleanupOccurrenceUtc.Value)
                        {
                            cleanupDue = true;
                        }
                    }

                    if (cleanupDue)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _logger?.Info($"{ServiceLogPrefix}: плановая очистка задания «{job.Name}» (по расписанию от {cleanupOccurrence!.Value:dd.MM.yyyy HH:mm}).");
                        try
                        {
                            _cleanupService.Run(job);
                            result.CleanupsStarted++;
                        }
                        catch (JobBusyException)
                        {
                            _logger?.Warn($"{ServiceLogPrefix}: задание «{job.Name}» уже выполняется — плановая очистка пропущена.");
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _logger?.Error($"{ServiceLogPrefix}: ошибка плановой очистки задания «{job.Name}» — {ex.Message}");
                        }

                        jobState.LastCleanupOccurrenceUtc = cleanupOccurrence!.Value.ToUniversalTime();
                        jobState.LastCleanupAttemptUtc = DateTime.UtcNow;
                        SaveState(state);
                    }

                    if (backupDue)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _logger?.Info($"{ServiceLogPrefix}: плановое копирование задания «{job.Name}» (по расписанию от {backupOccurrence!.Value:dd.MM.yyyy HH:mm}).");
                        try
                        {
                            _backupEngine.RunAsync(job, null, cancellationToken).GetAwaiter().GetResult();
                            result.BackupsStarted++;
                        }
                        catch (JobBusyException)
                        {
                            _logger?.Warn($"{ServiceLogPrefix}: задание «{job.Name}» уже выполняется — плановый запуск пропущен.");
                        }
                        catch (OperationCanceledException)
                        {
                            // Остановка службы: запуск не отмечаем выполненным, чтобы после старта служба догнала расписание.
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _logger?.Error($"{ServiceLogPrefix}: ошибка планового копирования задания «{job.Name}» — {ex.Message}");
                        }

                        jobState.LastBackupOccurrenceUtc = backupOccurrence!.Value.ToUniversalTime();
                        jobState.LastBackupAttemptUtc = DateTime.UtcNow;
                        SaveState(state);
                    }

                    if (stateChanged) SaveState(state);
                }

                if (isNewJob && stateChanged) SaveState(state);
            }
        }

        return result;
    }

    /// <summary>Цикл службы: проход раз в interval (по умолчанию 10 секунд) до отмены токена.</summary>
    public void Run(CancellationToken cancellationToken, TimeSpan? interval = null)
    {
        var wait = interval ?? TimeSpan.FromSeconds(10);
        _logger?.Info($"{ServiceLogPrefix}: планировщик запущен (проверка расписаний каждые {Math.Max(1, (int)Math.Round(wait.TotalSeconds))} с).");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                Tick(null, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.Error($"{ServiceLogPrefix}: ошибка цикла планировщика — {ex.Message}");
            }

            try
            {
                if (cancellationToken.WaitHandle.WaitOne(wait)) break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }

        _logger?.Info($"{ServiceLogPrefix}: планировщик остановлен.");
    }

    private ServiceState LoadState()
    {
        try
        {
            var path = PathUtil.Ext(_statePath);
            if (!File.Exists(path)) return new ServiceState();
            var json = File.ReadAllText(path);
            var state = JsonSerializer.Deserialize<ServiceState>(json, JsonDefaults.Config) ?? new ServiceState();
            // Приводим словарь к регистронезависимому сравнению ключей.
            var normalized = new Dictionary<string, ServiceJobState>(StringComparer.OrdinalIgnoreCase);
            if (state.Jobs != null)
            {
                foreach (var pair in state.Jobs) normalized[pair.Key] = pair.Value ?? new ServiceJobState();
            }
            state.Jobs = normalized;
            return state;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger?.Warn($"{ServiceLogPrefix}: не удалось прочитать файл состояния расписаний ({ex.Message}); используется пустое состояние.");
            return new ServiceState();
        }
    }

    private void SaveState(ServiceState state)
    {
        try
        {
            var json = JsonSerializer.Serialize(state, JsonDefaults.Config);
            FileSystemUtil.WriteAllTextAtomic(_statePath, json, keepBackup: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger?.Error($"{ServiceLogPrefix}: не удалось сохранить состояние расписаний — {ex.Message}");
        }
    }
}
