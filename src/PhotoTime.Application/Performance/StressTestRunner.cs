using System.Diagnostics;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Processing;
using PhotoTime.Application.Threading;
using PhotoTime.Core.DateRules;
using PhotoTime.Core.History;
using PhotoTime.Core.Metadata;
using PhotoTime.Core.Performance;

namespace PhotoTime.Application.Performance;

public sealed record StressOptions(int Count=100,int Rounds=3,int ReadConcurrency=1,bool ReadOnly=false);
public sealed record PreparedTest(PhotoFolder Folder,Guid DatasetId,Guid CampaignId,StressOptions Options,
    IReadOnlyList<PhotoFile> Files,int Scanned,int Filtered,long Bytes,long RequiredBackupBytes);

public sealed class StressTestRunner(IPhotoSource source,IPhotoInspector inspector,FilenameDateParser parser,
    PhotoModificationService modifications,IOperationRepository operations,IPerformanceRepository reports,
    IPerformanceMonitor monitor,IStressStorageInfo storage)
{
    private sealed class InlineProgress<T>(Action<T> action):IProgress<T>{public void Report(T value)=>action(value);}
    private async Task<List<PhotoFile>> Scan(PhotoFolder folder,CancellationToken ct)
    {
        var files=new List<PhotoFile>();
        var summary=await source.ScanAsync(folder,new InlineProgress<ScanUpdate>(u=>
        {if(u.Photo is {} file)files.Add(file);if(u.Error is not null)throw new IOException("测试目录扫描不完整。");}),ct);
        if(summary.Errors>0)throw new IOException("测试目录扫描不完整。");
        return files.OrderBy(f=>f.RelativePath,StringComparer.Ordinal).ToList();
    }
    private DateTimeOffset? Target(PhotoFile file)
    {
        using var timer=PerformanceContext.Measure(PerfStage.DateParse);
        var result=parser.Parse(file.Name);
        if(result.Status!=RecognitionStatus.Success)return null;
        var value=result.Candidates[0].Value!.Value;var zone=TimeZoneInfo.Local;
        return zone.IsInvalidTime(value)||zone.IsAmbiguousTime(value)?null:new(value,zone.GetUtcOffset(value));
    }
    public async Task<PreparedTest> PrepareAsync(PhotoFolder folder,Guid dataset,StressOptions options,CancellationToken ct)
    {
        if(options.Count is not (100 or 1000)||options.Rounds is <1 or >10||options.ReadConcurrency is not(1 or 2 or 4))
            throw new ArgumentException("测试配置无效。");
        var campaign=Guid.NewGuid();
        await using var run=monitor.Start(new(RunKind.Preflight,campaign,dataset,campaign),force:true);
        using var active=PerformanceContext.Activate(run);using var timer=PerformanceContext.Measure(PerfStage.Precheck);
        try
        {
            var all=await Scan(folder,ct);var selected=new List<PhotoFile>();
            foreach(var file in all)
            {
                ct.ThrowIfCancellationRequested();var target=Target(file);
                if(!options.ReadOnly)
                {
                    if(target is null)continue;
                    var original=await inspector.InspectAsync(file.Id,ct);
                    if(PhotoTimeDifference.Compare(target.Value.DateTime,original.FileModifiedMilliseconds,TimeZoneInfo.Local)!=TimeDifference.NeedsCorrection)continue;
                    if(original.ExifWrite.State!=WriteCapability.RequiresVerification||original.FileModifiedMilliseconds is null)
                        throw new InvalidOperationException("测试副本不具备可写及可恢复的修改时间。");
                    selected.Add(file with {Size=original.FileSize??file.Size});
                }
                else selected.Add(file);
                if(selected.Count==options.Count)break;
            }
            if(selected.Count!=options.Count)throw new InvalidOperationException("测试副本数量不足；完整测试需要足量日期有效且修改时间差异超过一天的图片。");
            if(selected.Any(f=>f.Size is null))throw new InvalidOperationException("测试集存在大小未知的图片，无法建立可复现的体积及空间基准。");
            var bytes=selected.Sum(f=>f.Size!.Value);var required=options.ReadOnly?0:checked(bytes*options.Rounds);
            if(!options.ReadOnly)
            {
                var settings=await operations.LoadSettingsAsync(ct);
                if(storage.BackupUsedBytes+required>(long)settings.BackupLimitMb*1024*1024)
                    throw new InvalidOperationException($"备份配额不足：本轮组新增备份约 {required/1048576d:F1} MiB，请在设置中调整；不会删除已有备份。");
                if(storage.AvailableBytes<required+2*selected.Max(f=>f.Size!.Value)+16*1024*1024)
                    throw new IOException("设备空间不足，未开始修改。");
            }
            run.ConfigureCounts(all.Count,all.Count-selected.Count,selected.Count,bytes,0);
            return new(folder,dataset,campaign,options,selected,all.Count,all.Count-selected.Count,bytes,required);
        }
        catch(OperationCanceledException){run.Cancel();throw;}
        catch(Exception e){run.Fail(e);throw;}
    }
    public async Task<IReadOnlyList<Guid>> RunAsync(PreparedTest prepared,IProgress<string>? progress,CancellationToken ct)
    {
        var result=new List<Guid>();var o=prepared.Options;
        for(var round=1;round<=o.Rounds;round++)
        {
            ct.ThrowIfCancellationRequested();
            var config=new RunConfiguration(o.ReadOnly?o.ReadConcurrency:1,2,o.ReadOnly?0:1,round,o.Rounds);
            await using var run=monitor.Start(new(o.ReadOnly?RunKind.ReadOnly:RunKind.FullPipeline,
                prepared.CampaignId,prepared.DatasetId,prepared.CampaignId,config),force:true);
            using var active=PerformanceContext.Activate(run);
            result.Add(run.Id);var written=new List<(OperationRecord Record,int Ordinal)>();
            var abort=false;
            try
            {
                var all=await Scan(prepared.Folder,ct);
                if(all.Count!=prepared.Scanned)throw new InvalidOperationException("测试集图片数量变化，停止本轮。");
                var map=all.ToDictionary(f=>f.Id);
                if(prepared.Files.Any(f=>!map.TryGetValue(f.Id,out var now)||now.Size!=f.Size))
                    throw new InvalidOperationException("测试集文件或体积变化，停止本轮。");
                run.ConfigureCounts(all.Count,prepared.Filtered,o.Count,prepared.Bytes,0);
                if(o.ReadOnly)
                {
                    var next=-1;
                    async Task Worker()
                    {
                        while(true)
                        {
                            var index=Interlocked.Increment(ref next);if(index>=o.Count)return;
                            ct.ThrowIfCancellationRequested();using var item=PerformanceContext.ForItem(index+1);
                            var started=Stopwatch.GetTimestamp();
                            try
                            {
                                _=Target(prepared.Files[index]);
                                var metadata=await inspector.InspectAsync(prepared.Files[index].Id,ct);
                                run.Item(index+1,Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                                    metadata.ExifOriginal.State==ReadState.Unavailable?ItemOutcome.Failed:ItemOutcome.Success);
                            }
                            catch(OperationCanceledException){run.Item(index+1,Stopwatch.GetElapsedTime(started).TotalMilliseconds,ItemOutcome.Cancelled);throw;}
                            catch(Exception e){run.Capture(e);run.Item(index+1,Stopwatch.GetElapsedTime(started).TotalMilliseconds,ItemOutcome.Failed);}
                            progress?.Report($"只读第 {round}/{o.Rounds} 轮，已完成 {Math.Min(next+1,o.Count)}/{o.Count}");
                        }
                    }
                    await Task.WhenAll(Enumerable.Range(0,o.ReadConcurrency).Select(_=>PhotoWorkQueue.Run(Worker,ct)));
                }
                else
                {
                    await using var backupBatch=await modifications.BeginBackupBatchAsync(ct);
                    // Reuse the same two-step preview and >24h eligibility policy, without bypassing filters.
                    var plans=new List<(PhotoFile File,DateTimeOffset Target)>();
                    foreach(var file in prepared.Files)
                    {
                        var target=Target(file)??throw new InvalidOperationException("测试集日期识别结果变化。");
                        var cheap=await inspector.InspectFileTimeAsync(file.Id,ct);
                        if(PhotoTimeDifference.Compare(target.DateTime,cheap.FileModifiedMilliseconds,TimeZoneInfo.Local)!=TimeDifference.NeedsCorrection)
                            throw new InvalidOperationException("测试副本未恢复至待修正状态，停止重复测试。");
                        var details=await inspector.InspectAsync(file.Id,ct);
                        if(PhotoTimeDifference.Compare(target.DateTime,details.FileModifiedMilliseconds,TimeZoneInfo.Local)!=TimeDifference.NeedsCorrection)
                            throw new InvalidOperationException("预览期间测试集发生变化。");
                        plans.Add((file,target));
                    }
                    for(var index=0;index<plans.Count;index++)
                    {
                        ct.ThrowIfCancellationRequested();using var item=PerformanceContext.ForItem(index+1);
                        progress?.Report($"修改第 {round}/{o.Rounds} 轮，处理 {index+1}/{o.Count}");
                        var started=Stopwatch.GetTimestamp();var plan=plans[index];
                        OperationRecord record;
                        try{record=await PhotoWorkQueue.Run(()=>modifications.ChangeAsync(plan.File,plan.Target,ct));}
                        catch(OperationCanceledException){run.Item(index+1,Stopwatch.GetElapsedTime(started).TotalMilliseconds,ItemOutcome.Cancelled);throw;}
                        catch(Exception){run.Item(index+1,Stopwatch.GetElapsedTime(started).TotalMilliseconds,ItemOutcome.Failed);throw;}
                        run.Item(index+1,Stopwatch.GetElapsedTime(started).TotalMilliseconds,CoreOutcome(record),AlbumVerified(record));
                        if(record.State is OperationState.Partial or OperationState.Completed)written.Add((record,index+1));
                        run.LinkOperation(record.Id);
                        if(record.State==OperationState.Cancelled)throw new OperationCanceledException(ct);
                        if(CoreOutcome(record)!=ItemOutcome.Success)
                            throw new InvalidOperationException("测试图片修改未验证成功，停止后续处理并恢复已写入的副本。");
                        if(record.State is OperationState.RecoveryRequired or OperationState.Conflict or OperationState.Writing)
                            throw new InvalidOperationException("测试修改未安全完成，保留备份并停止。");
                    }
                }
            }
            catch(OperationCanceledException){run.Cancel();abort=true;}
            catch(Exception e){run.Fail(e);abort=true;}
            finally
            {
                run.StopProcessing();
                if(written.Count>0)run.BeginRestore();
                foreach(var entry in written.AsEnumerable().Reverse())
                {
                    var operation=entry.Record;using var item=PerformanceContext.ForItem(entry.Ordinal);
                    using var restore=PerformanceContext.Measure(PerfStage.Restore);
                    progress?.Report($"恢复第 {round} 轮测试副本（取消不打断恢复）…");
                    try
                    {
                        var restored=await PhotoWorkQueue.Run(()=>modifications.UndoAsync(operation.Id,CancellationToken.None));
                        var fields=restored.Fields??Array.Empty<FieldResult>();
                        var byteAndTime=fields.Count>=2&&fields[0].Status==FieldStatus.Verified&&fields[1].Status==FieldStatus.Verified;
                        var needsAlbum=operation.OriginalMetadata?.AlbumTakenMilliseconds is not null;
                        if(!byteAndTime||needsAlbum&&(fields.Count<3||fields[2].Status!=FieldStatus.Verified))
                            throw new IOException("恢复校验未通过。");
                        run.RestorationResult(true);
                    }
                    catch(Exception e){run.RestorationResult(false);run.Fail(e);abort=true;}
                }
            }
            await run.DisposeAsync();
            if(abort||ct.IsCancellationRequested)break;
            if(round<o.Rounds)
            {
                progress?.Report("轮间等待 10 秒，不计入处理耗时…");var wait=Stopwatch.GetTimestamp();
                try{await Task.Delay(10000,ct);}
                finally{try{await reports.UpdateWaitAsync(run.Id,Stopwatch.GetElapsedTime(wait).TotalMilliseconds);}catch{/* Missing wait stays null, never invent a duration. */}}
            }
        }
        return result;
    }
    /// <summary>Same business phases as the library page, measured separately without picker,
    /// confirmation, thumbnail loading or UI layout. Every round restores the test copies.</summary>
    public async Task<IReadOnlyList<Guid>> RunWorkflowAsync(PreparedTest prepared,IProgress<string>? progress,CancellationToken ct)
    {
        if(prepared.Options.ReadOnly)throw new ArgumentException("三阶段对照需要完整修改测试副本。");
        var ids=new List<Guid>();var o=prepared.Options;
        for(var round=1;round<=o.Rounds;round++)
        {
            ct.ThrowIfCancellationRequested();
            var workflow=Guid.NewGuid();
            PerformanceRun Start(RunKind kind,int read,int write)=>monitor.Start(new(kind,workflow,prepared.DatasetId,
                prepared.CampaignId,new(read,2,write,round,o.Rounds)),force:true);
            var files=new List<PhotoFile>();var candidates=new List<PhotoTime.Application.Planning.PhotoReviewCandidate>();
            var abort=false;
            await using(var scan=Start(RunKind.Scan,1,0))
            {
                ids.Add(scan.Id);using var active=PerformanceContext.Activate(scan);
                try
                {
                    progress?.Report($"第 {round}/{o.Rounds} 轮：加载图片");
                    files=await Scan(prepared.Folder,ct);
                    if(files.Count!=prepared.Scanned)throw new IOException("测试集图片数量变化。");
                    var map=files.ToDictionary(f=>f.Id);
                    if(prepared.Files.Any(f=>!map.TryGetValue(f.Id,out var now)||now.Size!=f.Size))
                        throw new IOException("测试集文件或体积变化。");
                    foreach(var file in prepared.Files)
                        candidates.Add(new(map[file.Id],(Target(file)??throw new IOException("测试集日期识别变化。")).DateTime));
                    scan.ConfigureCounts(files.Count,0,0,prepared.Bytes,0);
                }
                catch(OperationCanceledException){scan.Cancel();abort=true;}
                catch(Exception e){scan.Fail(e);abort=true;}
                finally{scan.StopProcessing();}
            }
            if(abort)break;
            IReadOnlyList<PhotoTime.Application.Planning.PhotoReviewResult> reviews=[];
            await using(var review=Start(RunKind.Review,2,0))
            {
                ids.Add(review.Id);using var active=PerformanceContext.Activate(review);
                review.ConfigureCounts(files.Count,0,candidates.Count,prepared.Bytes,0);
                try
                {
                    progress?.Report($"第 {round}/{o.Rounds} 轮：读取并筛选有效时间");
                    reviews=await new PhotoTime.Application.Planning.PhotoReviewService(inspector).ReviewAsync(candidates,TimeZoneInfo.Local,null,ct);
                    var selected=reviews.Count(r=>r.Difference==TimeDifference.NeedsCorrection&&r.Metadata is not null);
                    review.ConfigureCounts(files.Count,reviews.Count(r=>r.Difference==TimeDifference.WithinOneDay),candidates.Count,prepared.Bytes,0);
                    if(selected!=o.Count)throw new IOException("测试副本未完全恢复为待修正状态。");
                }
                catch(OperationCanceledException){review.Cancel();abort=true;}
                catch(Exception e){review.Fail(e);abort=true;}
                finally{review.StopProcessing();}
            }
            if(abort)break;
            await using(var modify=Start(RunKind.Modify,1,1))
            {
                ids.Add(modify.Id);using var active=PerformanceContext.Activate(modify);
                modify.ConfigureCounts(files.Count,0,o.Count,prepared.Bytes,0);
                var written=new List<(OperationRecord Record,int Ordinal)>();
                try
                {
                    await using var backupBatch=await modifications.BeginBackupBatchAsync(ct);
                    for(var i=0;i<candidates.Count;i++)
                    {
                        ct.ThrowIfCancellationRequested();using var item=PerformanceContext.ForItem(i+1);
                        progress?.Report($"第 {round}/{o.Rounds} 轮：处理图片 {i+1}/{o.Count}");
                        var start=Stopwatch.GetTimestamp();var candidate=candidates[i];
                        var target=new DateTimeOffset(candidate.Target,TimeZoneInfo.Local.GetUtcOffset(candidate.Target));
                        OperationRecord record;
                        try{record=await PhotoWorkQueue.Run(()=>modifications.ChangeAsync(candidate.File,target,ct));}
                        catch(OperationCanceledException){modify.Item(i+1,Stopwatch.GetElapsedTime(start).TotalMilliseconds,ItemOutcome.Cancelled);throw;}
                        catch{modify.Item(i+1,Stopwatch.GetElapsedTime(start).TotalMilliseconds,ItemOutcome.Failed);throw;}
                        modify.Item(i+1,Stopwatch.GetElapsedTime(start).TotalMilliseconds,CoreOutcome(record),AlbumVerified(record));
                        modify.LinkOperation(record.Id);
                        if(record.State is OperationState.Partial or OperationState.Completed)written.Add((record,i+1));
                        if(record.State==OperationState.Cancelled)throw new OperationCanceledException(ct);
                        if(CoreOutcome(record)!=ItemOutcome.Success)throw new IOException("修改未通过验证，停止并恢复已写入副本。");
                    }
                }
                catch(OperationCanceledException){modify.Cancel();abort=true;}
                catch(Exception e){modify.Fail(e);abort=true;}
                finally
                {
                    modify.StopProcessing();if(written.Count>0)modify.BeginRestore();
                    foreach(var entry in written.AsEnumerable().Reverse())
                    {
                        using var item=PerformanceContext.ForItem(entry.Ordinal);using var timing=PerformanceContext.Measure(PerfStage.Restore);
                        try
                        {
                            var restored=await PhotoWorkQueue.Run(()=>modifications.UndoAsync(entry.Record.Id,default));
                            var fields=restored.Fields??[];
                            if(fields.Count<2||fields[0].Status!=FieldStatus.Verified||fields[1].Status!=FieldStatus.Verified||
                                entry.Record.OriginalMetadata?.AlbumTakenMilliseconds is not null&&(fields.Count<3||fields[2].Status!=FieldStatus.Verified))
                                throw new IOException("恢复校验未通过。");
                            modify.RestorationResult(true);
                        }
                        catch(Exception e){modify.RestorationResult(false);modify.Fail(e);abort=true;}
                    }
                }
            }
            if(abort||ct.IsCancellationRequested)break;
            if(round<o.Rounds)await Task.Delay(10000,ct);
        }
        return ids;
    }
    public static ItemOutcome CoreOutcome(OperationRecord record)
    {
        if(record.State==OperationState.Cancelled)return ItemOutcome.Cancelled;
        var fields=record.Fields;
        return record.State is OperationState.Completed or OperationState.Partial && fields?.Any(f=>f.Name=="EXIF 拍摄时间"&&f.Status==FieldStatus.Verified)==true
            &&fields.Any(f=>f.Name=="文件修改时间"&&f.Status==FieldStatus.Verified)?ItemOutcome.Success:ItemOutcome.Failed;
    }
    public static bool? AlbumVerified(OperationRecord record)=>record.Fields?.FirstOrDefault(f=>f.Name=="相册拍摄时间") is {} f?f.Status==FieldStatus.Verified:null;
}
