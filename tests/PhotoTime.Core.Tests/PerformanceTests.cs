using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using PhotoTime.Infrastructure.Performance;

namespace PhotoTime.Core.Tests;

public sealed class PerformanceTests:IDisposable
{
    private readonly string _root=Path.Combine(Path.GetTempPath(),"PhotoTimePerfTests",Guid.NewGuid().ToString("N"));
    private SqlitePerformanceRepository Repository()=>new(Path.Combine(_root,"performance.db"));
    private sealed class Device:IDeviceMetricsProvider
    {
        public DeviceProfile Profile=>new("测试设备","型号\"A\",中文","12",31,"0.1.4","test","build-guid",true);
        public MemorySample Sample(double ms)=>new(ms,12345,23456);
    }
    [Fact]
    public void NearestRankPercentilesIncludeSlowTailAndEmptyIsNotZero()
    {
        var s=LatencyStatistics.Calculate(Enumerable.Range(1,100).Select(i=>(double)i));
        Assert.Equal(50,s.P50Ms);Assert.Equal(95,s.P95Ms);Assert.Equal(99,s.P99Ms);Assert.Equal(50.5,s.MeanMs);
        Assert.Null(LatencyStatistics.Calculate([]).P99Ms);
        Assert.Equal(7,LatencyStatistics.Calculate([7]).P95Ms);
    }
    [Fact]
    public async Task ConcurrentSamplesKeepOrdinalsAndExceptionPropagationIsDeduplicated()
    {
        var repo=Repository();var monitor=new PerformanceMonitor(repo,new Device());await monitor.InitializeAsync();
        var run=monitor.Start(new(RunKind.Modify,Guid.NewGuid()));
        using(PerformanceContext.Activate(run))
        {
            run.ConfigureCounts(1000,0,1000,860304000,0);
            await Task.WhenAll(Enumerable.Range(1,1000).Select(async i=>
            {
                using var item=PerformanceContext.ForItem(i);using var timer=PerformanceContext.Measure(PerfStage.ExifWrite);
                await Task.Yield();run.Item(i,i,i==1000?ItemOutcome.Failed:ItemOutcome.Success,i!=1000);
            }));
            var error=new IOException("PRIVATE content://secret/real.jpg");run.Capture(error);run.Capture(error);
        }
        await run.DisposeAsync();var report=(await repo.GetAsync(run.Id))!;
        Assert.Equal(RunState.Completed,report.Run.State);Assert.Equal(1000,report.Run.Attempted);
        Assert.Equal(999,report.Run.Succeeded);Assert.Equal(1,report.Run.Failed);Assert.Equal(.999,report.SuccessRate);
        Assert.Equal(1000,report.Items.Count);Assert.Equal(1000,report.Stages.Count);Assert.Single(report.Errors);
        Assert.Equal(1000,report.Stages.Select(s=>s.Ordinal).Distinct().Count());
        Assert.False(report.Run.Incomplete);Assert.True(report.Memory.Count>=2);
        var json=PerformanceExport.Json(report);Assert.DoesNotContain("PRIVATE",json);Assert.DoesNotContain("content://",json);
        Assert.DoesNotContain("real.jpg",json);Assert.Contains("P99Ms",json);
        var csv=PerformanceExport.CsvFiles(report);Assert.Equal(5,csv.Count);Assert.Contains("\"\"A\"\"",csv["summary.csv"]);
        Assert.All(csv.Values,text=>Assert.DoesNotContain("secret",text));
    }
    [Fact]
    public async Task DisabledMonitorDoesNotPersistOrSample()
    {
        var repo=Repository();var monitor=new PerformanceMonitor(repo,new Device()){Enabled=false};
        var run=monitor.Start(new(RunKind.Backup,Guid.NewGuid()));
        using(PerformanceContext.Activate(run)){Assert.Null(PerformanceContext.Current);run.Item(1,1,ItemOutcome.Success);}
        await run.DisposeAsync();Assert.Null(await repo.GetAsync(run.Id));
    }
    [Fact]
    public async Task RestartMarksOnlyRunningRecordsInterruptedWithoutInventingResults()
    {
        var repo=Repository();var running=new RunRecord(Guid.NewGuid(),new(RunKind.Modify,Guid.NewGuid()),new Device().Profile,DateTimeOffset.UtcNow){Attempted=3,Pending=100,ElapsedMs=400};
        await repo.AppendAsync(running,[]);await repo.AppendAsync(running with{Id=Guid.NewGuid(),State=RunState.Completed},[]);
        await new SqlitePerformanceRepository(Path.Combine(_root,"performance.db")).MarkInterruptedAsync();
        var report=(await repo.GetAsync(running.Id))!;
        Assert.Equal(RunState.Interrupted,report.Run.State);Assert.True(report.Run.Incomplete);
        Assert.Equal(3,report.Run.Attempted);Assert.Equal(97,report.Run.NotStarted);Assert.Equal(400,report.Run.ElapsedMs);
        Assert.Contains(await repo.ListAsync(),r=>r.State==RunState.Completed);
        await repo.SetEnabledAsync(false);Assert.False(await Repository().GetEnabledAsync());
    }
    [Fact]
    public async Task RestoreIsExcludedFromProcessingClockAndMemoryPeak()
    {
        var repo=Repository();var run=new PerformanceMonitor(repo,new Device()).Start(new(RunKind.FullPipeline,Guid.NewGuid()));
        using(PerformanceContext.Activate(run))
        {
            run.Item(1,1,ItemOutcome.Success);run.BeginRestore();
            using(PerformanceContext.Measure(PerfStage.Restore))await Task.Delay(25);
        }
        await run.DisposeAsync();var report=(await repo.GetAsync(run.Id))!;
        Assert.True(report.Run.WallElapsedMs-report.Run.ElapsedMs>=20);
        Assert.True(Assert.Single(report.Stages).DuringRestore);
        Assert.Contains(report.Memory,m=>m.DuringRestore);
        Assert.Equal(23456,report.PeakPssBytes);
    }
    [Fact]
    public async Task FullBufferDropsTelemetryInsteadOfBlockingBusinessAndMarksReportIncomplete()
    {
        var inner=Repository();var blocked=new ControlledRepository(inner);var monitor=new PerformanceMonitor(blocked,new Device());
        var run=monitor.Start(new(RunKind.Modify,Guid.NewGuid()));
        await blocked.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using(PerformanceContext.Activate(run))
            for(var i=0;i<10000;i++){using var timing=PerformanceContext.Measure(PerfStage.SourceWrite);}
        blocked.Release.TrySetResult();await run.DisposeAsync();
        var report=(await inner.GetAsync(run.Id))!;
        Assert.True(report.Run.Incomplete);Assert.True(report.Run.DroppedSamples>0);Assert.True(report.Stages.Count<10000);
    }
    [Fact]
    public async Task TelemetryStorageFailureDoesNotEscapeAndLaterCheckpointReportsLostSamples()
    {
        var inner=Repository();var broken=new ControlledRepository(inner){FailFirst=true};
        var run=new PerformanceMonitor(broken,new Device()).Start(new(RunKind.Modify,Guid.NewGuid()));
        await broken.Entered.Task;broken.Release.TrySetResult();run.Item(1,1,ItemOutcome.Success);
        await run.DisposeAsync();var report=(await inner.GetAsync(run.Id))!;
        Assert.True(report.Run.Incomplete);Assert.Equal(1,report.Run.Attempted);
    }
    private sealed class ControlledRepository(IPerformanceRepository inner):IPerformanceRepository
    {
        public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailFirst;private int _calls;
        public async Task AppendAsync(RunRecord run,IReadOnlyList<PerfEvent> events)
        {
            if(Interlocked.Increment(ref _calls)==1){Entered.TrySetResult();await Release.Task;if(FailFirst)throw new IOException("private-path-must-not-export");}
            await inner.AppendAsync(run,events);
        }
        public Task<IReadOnlyList<RunRecord>> ListAsync(int limit=100)=>inner.ListAsync(limit);
        public Task<PerformanceReport?> GetAsync(Guid id)=>inner.GetAsync(id);
        public Task MarkInterruptedAsync()=>inner.MarkInterruptedAsync();
        public Task<bool> GetEnabledAsync()=>inner.GetEnabledAsync();
        public Task SetEnabledAsync(bool enabled)=>inner.SetEnabledAsync(enabled);
        public Task UpdateWaitAsync(Guid id,double ms)=>inner.UpdateWaitAsync(id,ms);
        public Task LinkOperationAsync(Guid id,string operation)=>inner.LinkOperationAsync(id,operation);
        public Task<IReadOnlyList<string>> GetOperationsAsync(Guid id)=>inner.GetOperationsAsync(id);
    }
    [Fact]
    public void TestActivityPreventsTestAndNormalOperationOverlap()
    {
        var activity=new TestActivity();using(var normal=activity.Enter()){Assert.NotNull(normal);Assert.Null(activity.Enter(true));}
        using(var test=activity.Enter(true)){Assert.NotNull(test);Assert.Null(activity.Enter());Assert.Null(activity.Enter(true));}
        Assert.NotNull(activity.Enter());
    }
    public void Dispose(){if(Directory.Exists(_root))Directory.Delete(_root,true);}
}
