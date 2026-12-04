using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using PhotoTime.Infrastructure.Backups;
using PhotoTime.Infrastructure.Performance;

namespace PhotoTime.Core.Tests;

public sealed class BackupBatchTests : IDisposable
{
    private readonly string _root=Path.Combine(Path.GetTempPath(),"PhotoTimeBackupBatch",Guid.NewGuid().ToString("N"));
    private string Folder=>Path.Combine(_root,"backups");
    private static string Key()=>Guid.NewGuid().ToString("N");
    private sealed class Device:IDeviceMetricsProvider
    {
        public DeviceProfile Profile=>new("test","test","test",0,"test","test","test",true);
        public MemorySample Sample(double ms)=>new(ms,0,null);
    }
    [Fact]
    public async Task BatchAndPerImagePreserveBytesAndVerificationButOnlyBatchReusesInventory()
    {
        var repo=new SqlitePerformanceRepository(Path.Combine(_root,"performance.db"));
        var monitor=new PerformanceMonitor(repo,new Device());var store=new LocalBackupStore(Folder);
        byte[] original=[1,2,3,4,5];
        foreach(var batching in new[]{false,true})
        {
            var run=monitor.Start(new(RunKind.Backup,Guid.NewGuid()));
            using(PerformanceContext.Activate(run))
            {
                await using var batch=batching?await store.BeginBatchAsync(default):null;
                for(var i=0;i<5;i++)
                {
                    var artifact=await store.CreateAsync(Key(),new MemoryStream(original),5,1000,default);
                    await using var verified=await store.OpenVerifiedAsync(artifact,default);
                    using var copy=new MemoryStream();await verified.CopyToAsync(copy);Assert.Equal(original,copy.ToArray());
                }
            }
            await run.DisposeAsync();var report=(await repo.GetAsync(run.Id))!;
            Assert.Equal(batching?1:5,report.Stages.Count(s=>s.Stage==PerfStage.BackupInventory));
            Assert.Equal(5,report.Stages.Count(s=>s.Stage==PerfStage.BackupQuota));
            Assert.Equal(5,report.Stages.Count(s=>s.Stage==PerfStage.BackupCopy));
            Assert.Equal(5,report.Stages.Count(s=>s.Stage==PerfStage.BackupVerify));
        }
    }
    [Fact]
    public async Task SuccessfulCreatesAccumulateQuotaAndConcurrentUnknownLengthsCannotOverbook()
    {
        var store=new LocalBackupStore(Folder);await using var batch=await store.BeginBatchAsync(default);
        var succeeded=0;
        await Task.WhenAll(Enumerable.Range(0,12).Select(async _=>
        {
            try{await store.CreateAsync(Key(),new MemoryStream(new byte[4]),null,32,default);Interlocked.Increment(ref succeeded);}
            catch(IOException){}
        }));
        Assert.Equal(8,succeeded);Assert.Equal(32,Directory.EnumerateFiles(Folder).Sum(p=>new FileInfo(p).Length));
        Assert.Empty(Directory.GetFiles(Folder,"*.partial"));
    }
    [Fact]
    public async Task NextBatchReconcilesChangedFilesOrphansAndChangedQuota()
    {
        var store=new LocalBackupStore(Folder);
        await using(var batch=await store.BeginBatchAsync(default))
            await store.CreateAsync(Key(),new MemoryStream(new byte[4]),4,100,default);
        // Simulate maintenance/recovery between batches, including files without a history row.
        await File.WriteAllBytesAsync(Path.Combine(Folder,"orphan.partial"),new byte[7]);
        await using(var batch=await store.BeginBatchAsync(default))
            await Assert.ThrowsAsync<IOException>(()=>store.CreateAsync(Key(),new MemoryStream(new byte[1]),1,11,default));
        Assert.Equal(11,Directory.EnumerateFiles(Folder).Sum(p=>new FileInfo(p).Length));
        var reopened=new LocalBackupStore(Folder);
        await using(var batch=await reopened.BeginBatchAsync(default))
            await Assert.ThrowsAsync<IOException>(()=>reopened.CreateAsync(Key(),new MemoryStream(new byte[1]),1,10,default));
    }
    [Fact]
    public async Task FailedOrCancelledCopyInvalidatesAccountingAndCleansPartialFile()
    {
        var store=new LocalBackupStore(Folder);await using var batch=await store.BeginBatchAsync(default);
        await store.CreateAsync(Key(),new MemoryStream(new byte[4]),4,100,default);
        await Assert.ThrowsAsync<IOException>(()=>store.CreateAsync(Key(),new MemoryStream(new byte[5]),6,100,default));
        Assert.Empty(Directory.GetFiles(Folder,"*.partial"));
        await File.WriteAllBytesAsync(Path.Combine(Folder,"interrupted.partial"),new byte[5]);
        await Assert.ThrowsAsync<IOException>(()=>store.CreateAsync(Key(),new MemoryStream(new byte[2]),2,10,default));
        using var cancel=new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>store.CreateAsync(Key(),new CancelOnRead(cancel),null,100,cancel.Token));
        Assert.Single(Directory.GetFiles(Folder,"*.partial")); // only the pre-existing orphan
        var saved=await store.CreateAsync(Key(),new MemoryStream(new byte[1]),1,10,default);
        Assert.Equal(1,saved.Length);
        Assert.Equal(10,Directory.EnumerateFiles(Folder).Sum(p=>new FileInfo(p).Length));
    }
    [Fact]
    public async Task FreeSpaceIsCheckedForEveryImageEvenWhenInventoryIsCached()
    {
        long available=16*1024*1024+4;var calls=0;
        var store=new LocalBackupStore(Folder,()=>{calls++;return available;});
        await using var batch=await store.BeginBatchAsync(default);
        await store.CreateAsync(Key(),new MemoryStream(new byte[4]),4,1000,default);
        available=16*1024*1024;
        await Assert.ThrowsAsync<IOException>(()=>store.CreateAsync(Key(),new MemoryStream(new byte[1]),1,1000,default));
        Assert.Equal(2,calls);Assert.Single(Directory.GetFiles(Folder));
    }
    private sealed class CancelOnRead(CancellationTokenSource cancel):MemoryStream(new byte[4])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {cancel.Cancel();return ValueTask.FromCanceled<int>(ct);}
    }
    public void Dispose(){if(Directory.Exists(_root))Directory.Delete(_root,true);}
}
