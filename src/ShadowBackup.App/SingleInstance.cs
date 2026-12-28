using System.Diagnostics;

namespace ShadowBackup.App;

/// <summary>
/// Один экземпляр приложения на сеанс Windows. Повторный запуск не создаёт второй значок в трее,
/// а подаёт сигнал уже работающему экземпляру развернуть главное окно.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;

    public EventWaitHandle ShowEvent { get; }

    private SingleInstance(Mutex mutex, EventWaitHandle showEvent)
    {
        _mutex = mutex;
        ShowEvent = showEvent;
    }

    public static SingleInstance? TryAcquire(out bool signaledExisting)
    {
        signaledExisting = false;
        var sessionId = GetSessionId();
        var mutexName = $@"Local\ShadowBackup_Instance_{sessionId}";
        var eventName = $@"Local\ShadowBackup_Show_{sessionId}";

        try
        {
            var mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
            if (!createdNew)
            {
                signaledExisting = SignalExisting(eventName);
                mutex.Dispose();
                return null;
            }

            try
            {
                var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
                return new SingleInstance(mutex, showEvent);
            }
            catch
            {
                try { mutex.ReleaseMutex(); } catch { }
                mutex.Dispose();
                throw;
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Экземпляр запущен с другими правами и недоступен для управления из этого процесса.
            signaledExisting = SignalExisting(eventName);
            return null;
        }
    }

    private static int GetSessionId()
    {
        try { return Process.GetCurrentProcess().SessionId; }
        catch { return 0; }
    }

    private static bool SignalExisting(string eventName)
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(eventName);
            return existing.Set();
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try { ShowEvent.Dispose(); } catch { }
        try { _mutex.ReleaseMutex(); } catch { }
        try { _mutex.Dispose(); } catch { }
    }
}
