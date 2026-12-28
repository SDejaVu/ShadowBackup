namespace ShadowBackup.Core.Infrastructure;

/// <summary>Межпроцессная блокировка задания (UUID-файл с монопольным доступом).</summary>
public sealed class JobLock : IDisposable
{
    private FileStream? _stream;

    private JobLock(FileStream stream) => _stream = stream;

    public static JobLock Acquire(string root)
    {
        try
        {
            Directory.CreateDirectory(PathUtil.Ext(root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new BackupException($"Не удалось открыть папку хранения «{root}»: {ex.Message}", ex);
        }

        var lockPath = PathUtil.Ext(JobStorage.GetLockPath(root));
        try
        {
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            return new JobLock(stream);
        }
        catch (IOException ex)
        {
            throw new JobBusyException("Задание уже выполняется в другом окне или процессе.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new BackupException($"Нет доступа к папке хранения «{root}»: {ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        var stream = Interlocked.Exchange(ref _stream, null);
        if (stream == null) return;
        try { stream.Dispose(); } catch { }
    }
}
