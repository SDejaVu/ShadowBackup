using System.Diagnostics;
using System.Text.Json;
using ShadowBackup.Core.Infrastructure;
using ShadowBackup.Core.Models;

namespace ShadowBackup.Core.Services;

/// <summary>
/// Файл текущего прогресса задания в папке хранения (run-status.json).
/// Пишется работающим заданием (в том числе фоновым процессом Планировщика) и читается интерфейсом.
/// </summary>
public static class RunStatusFile
{
    public const string FileName = "run-status.json";
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(15);

    public static string GetPath(string root) => Path.Combine(root, FileName);

    public static void Write(string root, RunStatusSnapshot snapshot)
    {
        try
        {
            snapshot.UpdatedUtc = DateTime.UtcNow;
            var json = JsonSerializer.Serialize(snapshot, JsonDefaults.Manifest);
            FileSystemUtil.WriteAllTextAtomic(GetPath(root), json, keepBackup: false);
        }
        catch
        {
            // Индикатор прогресса не должен влиять на выполнение резервного копирования.
        }
    }

    public static RunStatusSnapshot? Read(string root)
    {
        try
        {
            var path = PathUtil.Ext(GetPath(root));
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            var snapshot = JsonSerializer.Deserialize<RunStatusSnapshot>(json, JsonDefaults.Manifest);
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.Operation)) return null;
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsFresh(RunStatusSnapshot? snapshot, TimeSpan? maxAge = null)
    {
        if (snapshot == null) return false;
        var now = DateTime.UtcNow;
        var age = now - snapshot.UpdatedUtc;
        return age >= TimeSpan.FromSeconds(-5) && age <= (maxAge ?? Freshness);
    }

    public static void Delete(string root)
    {
        try
        {
            var path = PathUtil.Ext(GetPath(root));
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Устаревший файл будет проигнорирован по времени обновления.
        }
    }
}

/// <summary>
/// Пишет прогресс операции в RunStatusFile (с троттлингом) и поддерживает его свежим с помощью heartbeat,
/// даже если текущий этап (например, создание теневой копии VSS) не присылает обновлений.
/// </summary>
public sealed class RunStatusWriter : IProgress<BackupProgress>
{
    private sealed class HeartbeatState
    {
        public Timer? Timer;
    }

    private readonly object _gate = new();
    private readonly string _root;
    private readonly RunStatusSnapshot _snapshot;
    private readonly IProgress<BackupProgress>? _inner;
    private readonly TimeSpan _minInterval;
    private readonly HeartbeatState _heartbeatState = new();
    private long _lastWriteTicks;
    private bool _completed;

    public RunStatusWriter(string root, BackupJob job, string operation, IProgress<BackupProgress>? inner, int minIntervalMs = 400)
    {
        _root = root;
        _inner = inner;
        _minInterval = TimeSpan.FromMilliseconds(Math.Max(50, minIntervalMs));
        _snapshot = new RunStatusSnapshot
        {
            Operation = operation,
            JobId = job.Id,
            JobName = job.Name,
            Phase = "Подготовка",
            StartedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            ProcessId = Environment.ProcessId
        };

        lock (_gate)
        {
            WriteNow();
        }

        _heartbeatState.Timer = new Timer(_ => Heartbeat(), _heartbeatState, 5000, 5000);
    }

    public void Report(BackupProgress value)
    {
        if (value == null) return;
        _inner?.Report(value);

        lock (_gate)
        {
            if (_completed) return;
            _snapshot.Phase = value.Phase;
            _snapshot.CurrentItem = value.CurrentItem;
            _snapshot.Percent = value.Percent;
            _snapshot.ProcessedItems = value.ProcessedItems;
            _snapshot.TotalItems = value.TotalItems;
            _snapshot.ProcessedBytes = value.ProcessedBytes;
            _snapshot.TotalBytes = value.TotalBytes;

            var now = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(_lastWriteTicks, now);
            if (elapsed >= _minInterval || value.Percent is >= 1.0)
                WriteNow();
        }
    }

    public void Complete()
    {
        lock (_gate)
        {
            if (_completed) return;
            _completed = true;
            var timer = _heartbeatState.Timer;
            _heartbeatState.Timer = null;
            try { timer?.Dispose(); } catch { }
            RunStatusFile.Delete(_root);
        }
    }

    private void Heartbeat()
    {
        lock (_gate)
        {
            if (_completed) return;
            WriteNow();
        }
    }

    private void WriteNow()
    {
        RunStatusFile.Write(_root, _snapshot);
        _lastWriteTicks = Stopwatch.GetTimestamp();
    }
}
