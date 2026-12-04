using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Performance;
using PhotoTime.Application.Processing;
using PhotoTime.Core.DateRules;
using PhotoTime.Core.History;
using PhotoTime.Core.Metadata;
using PhotoTime.Core.Performance;
using PhotoTime.Infrastructure.Backups;
using PhotoTime.Infrastructure.Performance;

namespace PhotoTime.Core.Tests;

public sealed class StressRunnerTests:IDisposable
{
    private readonly string _root=Path.Combine(Path.GetTempPath(),"PhotoTimeStress",Guid.NewGuid().ToString("N"));
    private readonly Photos _photos=new();private readonly Operations _operations=new();
    private PhotoModificationService? _service;
    private sealed class Device:IDeviceMetricsProvider,IStressStorageInfo
    {
        public DeviceProfile Profile=>new("test","test","12",31,"test","test","test",true);
        public MemorySample Sample(double ms)=>new(ms,10,20);
        public long AvailableBytes=>long.MaxValue;public long BackupUsedBytes=>0;
    }
    private (StressTestRunner Runner,SqlitePerformanceRepository Reports) Create()
    {
        var reports=new SqlitePerformanceRepository(Path.Combine(_root,"performance.db"));var device=new Device();
        var backups=new LocalBackupStore(Path.Combine(_root,"backups"));
        var change=new PhotoModificationService(_photos,new Editor(),_photos,backups,_operations,
            new PhotoBackupService(_photos,_photos,backups,_operations),Path.Combine(_root,"stage"));
        _service=change;
        return (new(_photos,_photos,new FilenameDateParser(),change,_operations,reports,new PerformanceMonitor(reports,device),device),reports);
    }
    [Fact]
    public async Task WorkflowSeparatesScanReviewAndModifyAndRestoresEveryWrittenCopy()
    {
        var (runner,reports)=Create();var prepared=await runner.PrepareAsync(new("folder","copies"),Guid.NewGuid(),new(100,1),default);
        var ids=await runner.RunWorkflowAsync(prepared,null,default);
        var results=await Task.WhenAll(ids.Select(reports.GetAsync));
        Assert.Equal(new[]{RunKind.Scan,RunKind.Review,RunKind.Modify},results.Select(r=>r!.Run.Spec.Kind));
        Assert.All(results,r=>{Assert.Equal(RunState.Completed,r!.Run.State);Assert.False(r.Run.Incomplete);});
        Assert.Equal(1000,results[0]!.Run.Scanned);Assert.Equal(100,results[1]!.Run.Succeeded);
        Assert.Equal(100,results[2]!.Run.Succeeded);Assert.Equal(100,results[2]!.Run.Restored);
        Assert.Single(results[2]!.Stages,s=>s.Stage==PerfStage.BackupInventory);
        Assert.All(_photos.Bytes.Values,b=>Assert.Equal(Photos.Original,b));
        Assert.All(_photos.Modified.Values,t=>Assert.Equal(Photos.InitialTime,t));
    }
    [Fact]
    public async Task FullRoundUsesRealBackupMutationAndUndoAndLeavesOriginalBytesAndTimes()
    {
        var (runner,reports)=Create();var prepared=await runner.PrepareAsync(new("folder","copies"),Guid.NewGuid(),new(100,1,1,false),default);
        var ids=await runner.RunAsync(prepared,null,default);var report=(await reports.GetAsync(Assert.Single(ids)))!;
        Assert.Equal(RunState.Completed,report.Run.State);Assert.Equal(100,report.Run.Succeeded);
        Assert.Equal(200,_photos.Writes);Assert.All(_photos.Bytes.Values,b=>Assert.Equal(Photos.Original,b));
        Assert.Equal(100,report.Run.Restored);Assert.Equal(0,report.Run.RestoreFailed);
        Assert.All(_photos.Modified.Values,t=>Assert.Equal(Photos.InitialTime,t));
        Assert.Equal(100,(await reports.GetOperationsAsync(report.Run.Id)).Count);
        Assert.Equal(100,report.Stages.Count(s=>s.Stage==PerfStage.Restore));
        Assert.True(report.Run.WallElapsedMs>report.Run.ElapsedMs);Assert.Equal(100,report.Items.Count);
    }
    [Fact]
    public async Task MonitorOnAndOffProduceIdenticalWrittenBytesFieldsAndVerifiedUndo()
    {
        var (_,reports)=Create();var monitor=new PerformanceMonitor(reports,new Device());
        var file=new PhotoFile("0","IMG_20260101_000000.jpg","private-path",Photos.Original.Length,null);
        var target=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        byte[]? expected=null;
        foreach(var enabled in new[]{false,true})
        {
            monitor.Enabled=enabled;var run=monitor.Start(new(RunKind.Modify,Guid.NewGuid()));
            using(PerformanceContext.Activate(run))
            {
                var changed=await _service!.ChangeAsync(file,target,default);
                Assert.Equal(ItemOutcome.Success,StressTestRunner.CoreOutcome(changed));
                if(expected is null)expected=_photos.Bytes["0"].ToArray();else Assert.Equal(expected,_photos.Bytes["0"]);
                var undo=await _service.UndoAsync(changed.Id,default);
                Assert.Equal(OperationState.Restored,undo.State);Assert.Equal(Photos.Original,_photos.Bytes["0"]);
            }
            await run.DisposeAsync();
        }
    }
    [Fact]
    public async Task CancellationAfterCommitRestoresStartedItemWithoutStartingTheNext()
    {
        var (runner,reports)=Create();using var ct=new CancellationTokenSource();
        var prepared=await runner.PrepareAsync(new("folder","copies"),Guid.NewGuid(),new(100,1,1,false),default);
        _photos.OnWrite=ct.Cancel;var ids=await runner.RunAsync(prepared,null,ct.Token);
        var report=(await reports.GetAsync(Assert.Single(ids)))!;
        Assert.Equal(RunState.Cancelled,report.Run.State);Assert.Equal(1,report.Run.Attempted);Assert.Equal(99,report.Run.NotStarted);
        Assert.Equal(2,_photos.Writes);Assert.All(_photos.Bytes.Values,b=>Assert.Equal(Photos.Original,b));
    }
    [Fact]
    public async Task ReadOnlyThousandImagesDoesNotWriteOrCreateBackups()
    {
        var (runner,reports)=Create();var prepared=await runner.PrepareAsync(new("folder","copies"),Guid.NewGuid(),new(1000,1,4,true),default);
        var ids=await runner.RunAsync(prepared,null,default);var report=(await reports.GetAsync(Assert.Single(ids)))!;
        Assert.Equal(1000,report.Run.Succeeded);Assert.Equal(0,_photos.Writes);
        Assert.False(Directory.Exists(Path.Combine(_root,"backups")));Assert.Equal(4,report.Run.Spec.Configuration!.RequestedConcurrency);
    }
    [Fact]
    public async Task UnverifiedModificationStopsAndRestoresInsteadOfRepeatingFailedWrites()
    {
        var (runner,reports)=Create();var prepared=await runner.PrepareAsync(new("folder","copies"),Guid.NewGuid(),new(100,3,1,false),default);
        _photos.FailModifyTime=true;var ids=await runner.RunAsync(prepared,null,default);
        var report=(await reports.GetAsync(Assert.Single(ids)))!;
        Assert.Equal(RunState.Failed,report.Run.State);Assert.Equal(1,report.Run.Failed);Assert.Equal(99,report.Run.NotStarted);
        Assert.Equal(1,report.Run.Restored);Assert.Equal(2,_photos.Writes);
        Assert.All(_photos.Bytes.Values,b=>Assert.Equal(Photos.Original,b));
    }
    [Fact]
    public async Task RestorationFailureStopsFurtherRoundsAndRetainsBackups()
    {
        var (runner,reports)=Create();var prepared=await runner.PrepareAsync(new("folder","copies"),Guid.NewGuid(),new(100,3,1,false),default);
        _photos.FailRestoreTime=true;var ids=await runner.RunAsync(prepared,null,default);
        Assert.Single(ids);Assert.Equal(RunState.Failed,(await reports.GetAsync(ids[0]))!.Run.State);
        Assert.Equal(100,Directory.GetFiles(Path.Combine(_root,"backups"),"*.bin").Length);
    }
    private sealed class Editor:IMetadataFileEditor
    {public Task EditOriginalTimeAsync(string path,DateTimeOffset target,CancellationToken ct)=>JpegFileTimeEditor.PatchAsync(path,target,ct);}
    private sealed class Photos:IPhotoSource,IPhotoInspector,IPhotoMutator
    {
        internal static readonly byte[] Original=[255,216,255,224,0,4,11,22,255,218,0,8,1,1,0,0,63,0,17,34,255,217];
        internal const long InitialTime=1577836800000;
        public Dictionary<string,byte[]> Bytes=Enumerable.Range(0,1000).ToDictionary(i=>i.ToString(),_=>Original.ToArray());
        public Dictionary<string,long> Modified=Enumerable.Range(0,1000).ToDictionary(i=>i.ToString(),_=>InitialTime);
        public int Writes;public Action? OnWrite;public bool FailRestoreTime,FailModifyTime;
        public Task<PhotoFolder?> PickFolderAsync()=>Task.FromResult<PhotoFolder?>(new("folder","copies"));
        public Task<ScanSummary> ScanAsync(PhotoFolder folder,IProgress<ScanUpdate> progress,CancellationToken ct)
        {
            for(var i=0;i<1000;i++){var id=i.ToString();progress.Report(new(new(id,"IMG_"+new DateTime(2026,1,1).AddSeconds(i).ToString("yyyyMMdd_HHmmss")+".jpg",id,Bytes[id].Length,null),null));}
            return Task.FromResult(new ScanSummary(1000,0));
        }
        public Task<Stream> OpenOriginalAsync(string id,CancellationToken ct)=>Task.FromResult<Stream>(new MemoryStream(Bytes[id]));
        public Task<Stream> OpenThumbnailAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<PhotoMetadata> InspectAsync(string id,CancellationToken ct)
        {
            var field=new MetadataField(ReadState.Available,"not-exported");var ability=new FieldCapability(WriteCapability.RequiresVerification,"");
            return Task.FromResult(new PhotoMetadata(field,field,field,field,field,"private-media-uri",ability,ability,ability,InitialTime,Modified[id],Bytes[id].Length));
        }
        public async Task ReplaceContentAsync(string id,Stream content,CancellationToken ct)
        {using var copy=new MemoryStream();await content.CopyToAsync(copy,ct);Bytes[id]=copy.ToArray();Writes++;OnWrite?.Invoke();}
        public Task<FieldResult> SetModifiedAsync(string id,DateTimeOffset target,CancellationToken ct)
        {Modified[id]=target.ToUnixTimeMilliseconds();return Task.FromResult(new FieldResult("文件修改时间",FailRestoreTime&&Modified[id]==InitialTime||FailModifyTime&&Modified[id]!=InitialTime?FieldStatus.Unverified:FieldStatus.Verified,""));}
        public Task<FieldResult> RefreshAlbumAsync(string id,long? taken,long? modified,CancellationToken ct)=>Task.FromResult(new FieldResult("相册拍摄时间",FieldStatus.Verified,""));
    }
    private sealed class Operations:IOperationRepository
    {
        private readonly Dictionary<string,OperationRecord> _records=new();
        public Task SaveAsync(OperationRecord r,CancellationToken ct=default){_records[r.Id]=r;return Task.CompletedTask;}
        public Task<OperationRecord?> GetAsync(string id,CancellationToken ct=default)=>Task.FromResult(_records.GetValueOrDefault(id));
        public Task<IReadOnlyList<OperationRecord>> ListAsync(int limit=200,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<OperationRecord>>(_records.Values.ToArray());
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct=default)=>Task.FromResult(new AppSettings(4096));
        public Task SaveSettingsAsync(AppSettings settings,CancellationToken ct=default)=>Task.CompletedTask;
    }
    public void Dispose(){if(Directory.Exists(_root))Directory.Delete(_root,true);}
}
