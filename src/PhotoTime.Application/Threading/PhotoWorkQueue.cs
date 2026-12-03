using System.Collections.Concurrent;

namespace PhotoTime.Application.Threading;

/// <summary>Fixed workers; queueing a task never starts another thread or uses ThreadPool's unguarded Task dispatch.</summary>
public sealed class FixedWorkerTaskScheduler : TaskScheduler, IDisposable
{
    private readonly BlockingCollection<Task> _queue = new();
    private readonly Thread[] _threads;
    private int _disposed;
    public override int MaximumConcurrencyLevel => _threads.Length;

    public FixedWorkerTaskScheduler(int workers)
    {
        if (workers is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(workers));
        _threads = new Thread[workers];
        for (var i = 0; i < workers; i++)
        {
            _threads[i] = new Thread(() =>
            {
                foreach (var task in _queue.GetConsumingEnumerable())
                    TryExecuteTask(task);
            }) { IsBackground = true, Name = "PhotoTime-IO-" + i };
            _threads[i].Start();
        }
    }

    protected override void QueueTask(Task task) => _queue.Add(task);
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
    protected override IEnumerable<Task> GetScheduledTasks() => _queue.ToArray();

    /// <summary>Dispose after all users and asynchronous operations have completed.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _queue.CompleteAdding();
        foreach (var thread in _threads)
            if (thread != Thread.CurrentThread) thread.Join();
        _queue.Dispose();
    }
}

public static class PhotoWorkQueue
{
    private static readonly Lazy<FixedWorkerTaskScheduler> Workers = new(() => new(2));
    public static TaskScheduler Scheduler => Workers.Value;
    public static void Initialize() => _ = Workers.Value;
    public static Task<T> Run<T>(Func<T> work, CancellationToken ct = default) =>
        Task.Factory.StartNew(work, ct, TaskCreationOptions.DenyChildAttach, Scheduler);
    public static Task<T> Run<T>(Func<Task<T>> work, CancellationToken ct = default) =>
        Task.Factory.StartNew(work, ct, TaskCreationOptions.DenyChildAttach, Scheduler).Unwrap();
    public static Task Run(Func<Task> work, CancellationToken ct = default) =>
        Task.Factory.StartNew(work, ct, TaskCreationOptions.DenyChildAttach, Scheduler).Unwrap();
}
