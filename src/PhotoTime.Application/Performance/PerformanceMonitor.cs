using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using PhotoTime.Core.Performance;

namespace PhotoTime.Application.Performance;

public sealed class PerformanceMonitor(IPerformanceRepository repository, IDeviceMetricsProvider device) : IPerformanceMonitor
{
    public bool Enabled { get; set; } = true;
    private Task? _initialization;
    private bool _initializationFailed;
    public Task InitializeAsync() => _initialization ??= InitializeCoreAsync();
    private async Task InitializeCoreAsync()
    {
        try { await repository.MarkInterruptedAsync(); Enabled=await repository.GetEnabledAsync(); }
        catch { _initializationFailed=true; }
    }
    public PerformanceRun Start(RunSpec spec, bool force = false)
    {
        var run=new PerformanceRun(repository, device, spec with{Driver=PerformanceContext.Driver==RunDriver.DebugAcceptance?RunDriver.DebugAcceptance:spec.Driver}, Enabled || force);
        if(_initializationFailed)run.MarkIncomplete();return run;
    }
}

public static class PerformanceContext
{
    private static readonly AsyncLocal<PerformanceRun?> Run = new();
    private static readonly AsyncLocal<int?> Item = new();
    private static readonly AsyncLocal<RunDriver> DriverValue=new();
    public static RunDriver Driver=>DriverValue.Value;
    public static IDisposable ForDriver(RunDriver driver)
    {var previous=DriverValue.Value;DriverValue.Value=driver;return new Lease(()=>DriverValue.Value=previous);}
    public static PerformanceRun? Current => Run.Value;
    public static IDisposable Activate(PerformanceRun run)
    {
        var previous = Run.Value;
        Run.Value = run.IsEnabled ? run : null;
        return new Lease(() => Run.Value = previous);
    }
    public static IDisposable ForItem(int ordinal)
    {
        var previous = Item.Value; Item.Value = ordinal;
        return new Lease(() => Item.Value = previous);
    }
    public static StageTimer Measure(PerfStage stage) => new(Current, stage, Item.Value);
    public static void Exception(Exception error) => Current?.Capture(error);
    internal sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}

public readonly struct StageTimer(PerformanceRun? run, PerfStage stage, int? ordinal) : IDisposable
{
    private readonly long _start = run is null ? 0 : Stopwatch.GetTimestamp();
    public void Dispose()
    {
        if (run is not null) run.Record(new(Stage: new(stage, ordinal, Stopwatch.GetElapsedTime(_start).TotalMilliseconds,run.IsRestoring)));
    }
}

public sealed class PerformanceRun : IAsyncDisposable
{
    private static readonly Lazy<Threading.FixedWorkerTaskScheduler> Scheduler=new(()=>new(1));
    private readonly object _gate = new();
    private readonly IPerformanceRepository _repository;
    private readonly IDeviceMetricsProvider _device;
    private readonly Channel<PerfEvent>? _events;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConditionalWeakTable<Exception, object> _seen = new();
    private readonly Task _writer = Task.CompletedTask, _sampler = Task.CompletedTask;
    private readonly long _start = Stopwatch.GetTimestamp();
    private RunRecord _record;
    private int _dropped, _incomplete, _finished;
    private int _activeReads, _readPeak;
    private double? _processingMs;
    public bool IsEnabled { get; }
    private int _restoring;
    public bool IsRestoring => Volatile.Read(ref _restoring)!=0;
    public void BeginRestore(){StopProcessing();Volatile.Write(ref _restoring,1);}
    public Guid Id => _record.Id;
    public RunState CompletionState { get; private set; } = RunState.Completed;
    public PerformanceRun(IPerformanceRepository repository, IDeviceMetricsProvider device, RunSpec spec, bool enabled)
    {
        _repository = repository; _device = device; IsEnabled = enabled;
        DeviceProfile profile;
        try { profile=device.Profile; }
        catch { profile=new("unknown","unknown","unknown",0,"unknown","unknown","unknown",false);_incomplete=1; }
        var configuration=spec.Configuration??new RunConfiguration(WorkerLimit:Threading.PhotoWorkQueue.Scheduler.MaximumConcurrencyLevel,
            WriteConcurrency:spec.Kind is RunKind.Modify or RunKind.FullPipeline?1:0);
        if(spec.Kind is not (RunKind.Modify or RunKind.FullPipeline))configuration=configuration with{WriteConcurrency=0};
        _record = new(Guid.NewGuid(), spec with{Configuration=configuration}, profile, DateTimeOffset.UtcNow);
        if (!enabled) return;
        _events = Channel.CreateBounded<PerfEvent>(new BoundedChannelOptions(4096) {
            SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        _writer = Task.Factory.StartNew(WriteAsync,CancellationToken.None,TaskCreationOptions.DenyChildAttach,Scheduler.Value).Unwrap();
        Sample();
        _sampler = Task.Factory.StartNew(SampleAsync,CancellationToken.None,TaskCreationOptions.DenyChildAttach,Scheduler.Value).Unwrap();
    }
    public void ConfigureCounts(int scanned, int filtered, int pending, long bytes, int unknownSizes)
    {
        lock (_gate) _record = _record with { Scanned = scanned, Filtered = filtered, Pending = pending,
            KnownBytes = bytes, UnknownSizes = unknownSizes };
    }
    public void Item(int ordinal, double elapsedMs, ItemOutcome outcome, bool? albumVerified = null)
    {
        if (!IsEnabled) return;
        lock (_gate) _record = _record with { Attempted = _record.Attempted + 1,
            Succeeded = _record.Succeeded + (outcome == ItemOutcome.Success ? 1 : 0),
            Failed = _record.Failed + (outcome == ItemOutcome.Failed ? 1 : 0),
            Cancelled = _record.Cancelled + (outcome == ItemOutcome.Cancelled ? 1 : 0) };
        Record(new(Item: new(ordinal, elapsedMs, outcome, albumVerified)));
    }
    public IDisposable ReadExecution()
    {
        var count = Interlocked.Increment(ref _activeReads);
        int before;
        do { before = _readPeak; if (count <= before) break; }
        while (Interlocked.CompareExchange(ref _readPeak, count, before) != before);
        return new PerformanceContext.Lease(() => Interlocked.Decrement(ref _activeReads));
    }
    public void Capture(Exception error)
    {
        if (!IsEnabled) return;
        lock (_seen)
        {
            if (_seen.TryGetValue(error, out _)) return;
            _seen.Add(error, new());
        }
        var code = error switch { OperationCanceledException => ErrorCode.Cancelled,
            InvalidDataException => ErrorCode.InvalidData, UnauthorizedAccessException => ErrorCode.Permission,
            IOException => ErrorCode.Io, OutOfMemoryException => ErrorCode.OutOfMemory,
            TimeoutException => ErrorCode.Timeout, _ => ErrorCode.Other };
        lock (_gate) _record = _record with { ExceptionCount = _record.ExceptionCount + 1 };
        Record(new(Error: code));
    }
    public void Cancel() => CompletionState = RunState.Cancelled;
    public void LinkOperation(string operationId)
    {
        if(Guid.TryParseExact(operationId,"N",out var id))Record(new(RecoveryOperation:id));
        else MarkIncomplete();
    }
    public void RestorationResult(bool success)
    {
        lock(_gate)_record=_record with{Restored=_record.Restored+(success?1:0),RestoreFailed=_record.RestoreFailed+(success?0:1)};
    }
    public void Fail(Exception? error = null) { CompletionState = RunState.Failed; if (error is not null) Capture(error); }
    public void StopProcessing() { lock(_gate)_processingMs ??= Stopwatch.GetElapsedTime(_start).TotalMilliseconds; }
    public void MarkIncomplete() => Interlocked.Exchange(ref _incomplete, 1);
    internal void Record(PerfEvent value)
    {
        if (IsEnabled && _events?.Writer.TryWrite(value) != true) Interlocked.Increment(ref _dropped);
    }
    private RunRecord Snapshot(RunState state)
    {
        lock (_gate) return _record with { State = state,
            ElapsedMs = _processingMs ?? Stopwatch.GetElapsedTime(_start).TotalMilliseconds,
            WallElapsedMs = Stopwatch.GetElapsedTime(_start).TotalMilliseconds,
            DroppedSamples = Volatile.Read(ref _dropped), Incomplete = Volatile.Read(ref _dropped) > 0 || Volatile.Read(ref _incomplete) != 0, ActualReadPeak = Volatile.Read(ref _readPeak) };
    }
    private void Sample()
    {
        try { Record(new(Memory: _device.Sample(Stopwatch.GetElapsedTime(_start).TotalMilliseconds) with {DuringRestore=IsRestoring})); }
        catch { MarkIncomplete(); Record(new()); }
    }
    private async Task SampleAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try { while (await timer.WaitForNextTickAsync(_stop.Token)) Sample(); }
        catch (OperationCanceledException) { }
    }
    private async Task WriteAsync()
    {
        var buffer = new List<PerfEvent>(128);
        async Task Flush(RunState state)
        {
            try { await _repository.AppendAsync(Snapshot(state), buffer); }
            catch { MarkIncomplete(); Interlocked.Add(ref _dropped, buffer.Count); }
            buffer.Clear();
        }
        await Flush(RunState.Running);
        await foreach (var value in _events!.Reader.ReadAllAsync())
        {
            buffer.Add(value);
            if (buffer.Count >= 128 || value.Memory is not null || value is { Stage:null,Item:null,Error:null,RecoveryOperation:null })
                await Flush(RunState.Running);
        }
        await Flush(CompletionState);
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        if (!IsEnabled) { _stop.Dispose(); return; }
        StopProcessing();
        _stop.Cancel(); await _sampler; Sample();
        _events!.Writer.TryComplete(); await _writer;
        _stop.Dispose();
    }
}
