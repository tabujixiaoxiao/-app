#if DEBUG
using System.Diagnostics;
using System.Text.Json;
using Android.Provider;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Performance;
using PhotoTime.Application.Threading;
using PhotoTime.Core.DateRules;
using PhotoTime.Core.History;
using PhotoTime.Core.Performance;
using PhotoTime.Infrastructure.Performance;

namespace PhotoTime.App.Platforms.Android;

/// <summary>Reproducible device acceptance harness. Debug only, explicit intent only,
/// restricted to the synthetic fixture trees already granted by the system picker.</summary>
public static class PerformanceDeviceValidator
{
    public sealed record Case(string Mode,int Count,int Rounds=3,int Concurrency=1,bool ReadOnly=false);
    private static int _running;
    private static CancellationTokenSource? _cancel;
    public static void Cancel()=>_cancel?.Cancel();
    public static async Task RunAsync()
    {
        if(Interlocked.CompareExchange(ref _running,1,0)!=0)return;
        var root=Path.Combine(FileSystem.AppDataDirectory,"performance-validation");Directory.CreateDirectory(root);
        var results=new List<object>();
        var acceptanceId=Guid.NewGuid();
        var services=IPlatformApplication.Current!.Services;
        var monitor=services.GetRequiredService<PerformanceMonitor>();var savedEnabled=monitor.Enabled;
        using var ct=new CancellationTokenSource();_cancel=ct;
        using var activity=services.GetRequiredService<TestActivity>().Enter(testing:true);
        using var driver=PerformanceContext.ForDriver(RunDriver.DebugAcceptance);
        try
        {
            await Save("Running");
            if(activity is null)throw new InvalidOperationException("Other operation active");
            await monitor.InitializeAsync();savedEnabled=monitor.Enabled;
            var cases=JsonSerializer.Deserialize<Case[]>(await File.ReadAllTextAsync(Path.Combine(root,"cases.json")))??[];
            if(cases.Length is <1 or >12||cases.Any(c=>c.Mode is not("stress" or "ab" or "workflow")||c.Count is not(100 or 1000)||c.Rounds is <1 or >3||c.Concurrency is not(1 or 2 or 4)))
                throw new InvalidDataException("Unsupported acceptance configuration");
            var source=services.GetRequiredService<IPhotoSource>();var runner=services.GetRequiredService<StressTestRunner>();
            var repository=services.GetRequiredService<IPerformanceRepository>();
            var modifications=services.GetRequiredService<PhotoTime.Application.Processing.PhotoModificationService>();
            foreach(var entry in cases)
            {
                ct.Token.ThrowIfCancellationRequested();
                var expected="primary:Pictures/PhotoTime_Performance_20261203/Batch"+entry.Count;
                var resolver=global::Android.App.Application.Context.ContentResolver!;
                var grant=resolver.PersistedUriPermissions?.FirstOrDefault(p=>p.IsReadPermission&&p.IsWritePermission&&
                    p.Uri is not null&&DocumentsContract.GetTreeDocumentId(p.Uri)==expected)
                    ??throw new UnauthorizedAccessException("Grant the synthetic fixture folder using the picker first");
                var folder=new PhotoFolder(grant.Uri!.ToString()!,"Synthetic acceptance fixture");
                var dataset=entry.Count==100?Guid.Parse("db350a48-e544-4140-a8ac-2b194f06f100"):Guid.Parse("db350a48-e544-4140-a8ac-2b194f06f000");
                var prepared=await runner.PrepareAsync(folder,dataset,new(entry.Count,entry.Rounds,entry.Concurrency,entry.ReadOnly),ct.Token);
                if(entry.Mode is "stress" or "workflow")
                {
                    var ids=entry.Mode=="workflow"?await runner.RunWorkflowAsync(prepared,null,ct.Token):await runner.RunAsync(prepared,null,ct.Token);
                    foreach(var id in ids)await Export(id);
                    var completed=await Task.WhenAll(ids.Select(repository.GetAsync));
                    var ok=ids.Count==entry.Rounds*(entry.Mode=="workflow"?3:1)&&completed.All(r=>r?.Run.State==RunState.Completed&&!r.Run.Incomplete&&
                        (r.Run.Spec.Kind==RunKind.Scan?r.Run.Scanned==entry.Count:r.Run.Succeeded==entry.Count));
                    results.Add(new{entry.Mode,entry.Count,entry.Rounds,entry.Concurrency,entry.ReadOnly,Ids=ids,Success=ok});
                    await Save("Running");if(!ok)throw new IOException("Stress acceptance failed; inspect report and recovery history");
                }
                else
                {
                    // AB / BA / AB controls order effects; both arms use identical services and restore flow.
                    foreach(var enabled in new[]{false,true,true,false,false,true})
                    {
                        ct.Token.ThrowIfCancellationRequested();monitor.Enabled=enabled;
                        var started=Stopwatch.GetTimestamp();
                        var run=monitor.Start(new(RunKind.Modify,prepared.CampaignId,dataset,prepared.CampaignId));
                        using var active=PerformanceContext.Activate(run);
                        var written=new List<OperationRecord>();var restored=0;double elapsed=0;
                        try
                        {
                            await using var backupBatch=await modifications.BeginBackupBatchAsync(ct.Token);
                            run.ConfigureCounts(entry.Count,0,entry.Count,prepared.Bytes,0);
                            foreach(var file in prepared.Files)
                            {
                                ct.Token.ThrowIfCancellationRequested();var n=written.Count+1;using var item=PerformanceContext.ForItem(n);
                                var parsed=new FilenameDateParser().Parse(file.Name);var value=parsed.Candidates[0].Value!.Value;
                                var target=new DateTimeOffset(value,TimeZoneInfo.Local.GetUtcOffset(value));
                                var itemStart=Stopwatch.GetTimestamp();
                                var record=await PhotoWorkQueue.Run(()=>modifications.ChangeAsync(file,target,ct.Token));
                                if(record.State is OperationState.Completed or OperationState.Partial)written.Add(record);
                                run.Item(n,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,StressTestRunner.CoreOutcome(record),StressTestRunner.AlbumVerified(record));
                                if(StressTestRunner.CoreOutcome(record)!=ItemOutcome.Success)throw new IOException("AB modification verification failed");
                            }
                            elapsed=Stopwatch.GetElapsedTime(started).TotalMilliseconds;run.StopProcessing();
                        }
                        catch(OperationCanceledException){run.Cancel();throw;}
                        catch(Exception e){run.Fail(e);throw;}
                        finally
                        {
                            run.BeginRestore();
                            foreach(var record in written.AsEnumerable().Reverse())
                            {
                                using var timing=PerformanceContext.Measure(PerfStage.Restore);
                                try
                                {
                                    var undo=await PhotoWorkQueue.Run(()=>modifications.UndoAsync(record.Id,default));
                                    var ok=undo.Fields?.All(f=>f.Status==FieldStatus.Verified)==true;
                                    run.RestorationResult(ok);if(!ok)run.Fail();else restored++;
                                }
                                catch(Exception e){run.RestorationResult(false);run.Fail(e);}
                            }
                            await run.DisposeAsync();
                        }
                        if(enabled)await Export(run.Id);
                        var success=written.Count==entry.Count&&restored==entry.Count;
                        results.Add(new{Mode="ab",entry.Count,Monitoring=enabled,ElapsedMs=elapsed,Restored=restored,Success=success,ReportId=enabled?(Guid?)run.Id:null});
                        await Save("Running");if(!success)throw new IOException("AB restore verification failed");
                        await Task.Delay(10000,ct.Token);
                    }
                }
            }
            await Save("Completed");
            async Task Export(Guid id)
            {
                var report=await repository.GetAsync(id)??throw new IOException("Missing report");
                await PerformanceExport.WriteAsync(report,Path.Combine(root,"exports"),true);
                await PerformanceExport.WriteAsync(report,Path.Combine(root,"exports",id.ToString()),false);
            }
        }
        catch(OperationCanceledException){await Save("Cancelled");}
        catch(Exception e){results.Add(new{FailureCategory=e.GetType().Name});await Save("Failed");}
        finally{monitor.Enabled=savedEnabled;_cancel=null;Interlocked.Exchange(ref _running,0);}
        async Task Save(string state)
        {
            var json=JsonSerializer.Serialize(new{FormatVersion=1,AcceptanceId=acceptanceId,State=state,Results=results},new JsonSerializerOptions{WriteIndented=true});
            var temporary=Path.Combine(root,"summary.tmp");await File.WriteAllTextAsync(temporary,json);
            File.Move(temporary,Path.Combine(root,"summary.json"),true);
        }
    }
}
#endif
