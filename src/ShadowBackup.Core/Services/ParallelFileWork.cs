using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace ShadowBackup.Core.Services;

/// <summary>
/// Параллельное выполнение независимых файловых операций (копирование вложений, восстановление файлов).
/// Используются выделенные фоновые потоки, чтобы не зависеть от насыщения пула потоков .NET.
/// </summary>
public static class ParallelFileWork
{
    public const int MaxWorkers = 32;

    /// <summary>Количество потоков при значении «авто»: от 2 до 8 по числу логических ядер.</summary>
    public static int AutoWorkerCount => Math.Clamp(Environment.ProcessorCount, 2, 8);

    public static int ResolveWorkerCount(int configured, int itemCount)
    {
        if (itemCount <= 1) return 1;
        var requested = configured > 0 ? configured : AutoWorkerCount;
        return Math.Clamp(requested, 1, Math.Min(MaxWorkers, itemCount));
    }

    /// <summary>
    /// Выполняет work для каждого элемента. При ошибке одного потока остальные получают отмену,
    /// после остановки всех потоков пробрасывается первая ошибка (или OperationCanceledException при отмене пользователем).
    /// </summary>
    public static int Run<T>(IReadOnlyList<T> items, int configuredWorkers, CancellationToken cancellationToken, Action<T, CancellationToken> work)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);

        if (items.Count == 0) return 1;
        var workers = ResolveWorkerCount(configuredWorkers, items.Count);

        if (workers == 1)
        {
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                work(item, cancellationToken);
            }
            return 1;
        }

        var queue = new ConcurrentQueue<T>(items);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Exception? firstError = null;
        var threads = new Thread[workers];

        for (var i = 0; i < workers; i++)
        {
            threads[i] = new Thread(() =>
            {
                try
                {
                    while (queue.TryDequeue(out var item))
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        work(item, linked.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Отмена пользователем или остановка из-за ошибки в другом потоке.
                }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref firstError, ex, null) == null)
                    {
                        try { linked.Cancel(); } catch { }
                    }
                }
            })
            {
                IsBackground = true,
                Name = $"ShadowBackup-Worker-{i + 1}"
            };
        }

        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();

        cancellationToken.ThrowIfCancellationRequested();
        if (firstError != null) ExceptionDispatchInfo.Capture(firstError).Throw();
        return workers;
    }
}
