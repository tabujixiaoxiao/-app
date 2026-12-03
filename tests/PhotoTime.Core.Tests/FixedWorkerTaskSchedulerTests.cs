using PhotoTime.Application.Threading;

namespace PhotoTime.Core.Tests;

public sealed class FixedWorkerTaskSchedulerTests
{
    [Fact]
    public async Task ManyAsyncJobsUseOnlyTheFixedWorkers()
    {
        using var scheduler=new FixedWorkerTaskScheduler(2);
        var threads=new System.Collections.Concurrent.ConcurrentDictionary<int,bool>();
        var tasks=Enumerable.Range(0,1000).Select(i=>Task.Factory.StartNew(async ()=>
        {
            threads[Environment.CurrentManagedThreadId]=true;
            Assert.Same(scheduler,TaskScheduler.Current);
            await Task.Yield();
            threads[Environment.CurrentManagedThreadId]=true;
            Assert.Same(scheduler,TaskScheduler.Current);
            return i;
        },CancellationToken.None,TaskCreationOptions.DenyChildAttach,scheduler).Unwrap()).ToArray();
        var result=await Task.WhenAll(tasks);
        Assert.Equal(1000,result.Length);
        Assert.InRange(threads.Count,1,2);
    }

    [Fact]
    public async Task NestedAsyncJobsDoNotDeadlockWorkers()
    {
        var tasks=Enumerable.Range(0,300).Select(i=>PhotoWorkQueue.Run(async ()=>
            await PhotoWorkQueue.Run(()=>i))).ToArray();
        Assert.Equal(Enumerable.Range(0,300),await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task FailureAndCancellationDoNotBreakTheQueue()
    {
        using var scheduler=new FixedWorkerTaskScheduler(1);
        var failure=Task.Factory.StartNew<int>(()=>throw new IOException("test"),CancellationToken.None,TaskCreationOptions.None,scheduler);
        await Assert.ThrowsAsync<IOException>(()=>failure);
        var cancelled=Task.Factory.StartNew(()=>1,new CancellationToken(true),TaskCreationOptions.None,scheduler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>cancelled);
        Assert.Equal(7,await Task.Factory.StartNew(()=>7,CancellationToken.None,TaskCreationOptions.None,scheduler));
    }
}
