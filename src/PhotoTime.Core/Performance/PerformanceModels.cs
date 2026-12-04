namespace PhotoTime.Core.Performance;

public enum RunKind { Scan, Review, Backup, Modify, FullPipeline, ReadOnly, Preflight }
public enum RunState { Running, Completed, Cancelled, Failed, Interrupted }
public enum RunDriver { Interactive, DebugAcceptance }
public enum PerfStage { Scan, DateParse, MetadataRead, ExifRead, ExifWrite, ExifVerify, Backup,
    Staging, SourceWrite, SourceVerify, FileTime, AlbumSync, DatabaseWrite, Restore, Precheck,
    BackupQuota, BackupInventory, BackupCopy, BackupVerify, BackupSourceVerify }
public enum ItemOutcome { Success, Failed, Cancelled }
public enum ErrorCode { Io, Permission, InvalidData, Cancelled, OutOfMemory, Timeout, Other }

// Deliberately no source identifiers, filenames, dates, paths, exception messages or content hashes.
public sealed record DeviceProfile(string Manufacturer, string Model, string SystemVersion, int ApiLevel,
    string AppVersion, string RuntimeVersion, string BuildFingerprint, bool DebugBuild);
public sealed record RunConfiguration(int RequestedConcurrency = 1, int WorkerLimit = 2, int WriteConcurrency = 1,
    int Round = 1, int Rounds = 1, bool CacheCleared = false);
public sealed record RunSpec(RunKind Kind, Guid WorkflowId, Guid? DatasetId = null, Guid? CampaignId = null,
    RunConfiguration? Configuration = null,RunDriver Driver=RunDriver.Interactive);
public sealed record RunRecord(Guid Id, RunSpec Spec, DeviceProfile Device, DateTimeOffset StartedUtc)
{
    public RunState State { get; init; } = RunState.Running;
    public double ElapsedMs { get; init; }
    public double WallElapsedMs { get; init; }
    public int Scanned { get; init; }
    public int Filtered { get; init; }
    public int Pending { get; init; }
    public int Attempted { get; init; }
    public int Succeeded { get; init; }
    public int Failed { get; init; }
    public int Cancelled { get; init; }
    public int NotStarted => Math.Max(0, Pending - Attempted);
    public long KnownBytes { get; init; }
    public int UnknownSizes { get; init; }
    public int ExceptionCount { get; init; }
    public int DroppedSamples { get; init; }
    public bool Incomplete { get; init; }
    public int ActualReadPeak { get; init; }
    public int Restored { get; init; }
    public int RestoreFailed { get; init; }
    public double? InterRoundWaitMs { get; init; }
    public int MemorySampleIntervalMs { get; init; } = 2000;
}
public sealed record StageSample(PerfStage Stage, int? Ordinal, double ElapsedMs, bool DuringRestore=false);
public sealed record ItemSample(int Ordinal, double ElapsedMs, ItemOutcome Outcome, bool? AlbumVerified);
public sealed record MemorySample(double OffsetMs, long ManagedBytes, long? PssBytes, bool DuringRestore=false);
public sealed record PerfEvent(StageSample? Stage = null, ItemSample? Item = null,
    MemorySample? Memory = null, ErrorCode? Error = null,Guid? RecoveryOperation = null);
public sealed record LatencyStatistics(int Count, double? MeanMs, double? P50Ms, double? P95Ms, double? P99Ms)
{
    public static LatencyStatistics Calculate(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return new(0, null, null, null, null);
        double Rank(double p) => sorted[Math.Max(0, (int)Math.Ceiling(p * sorted.Length) - 1)];
        return new(sorted.Length, sorted.Average(), Rank(.50), Rank(.95), Rank(.99));
    }
}
public sealed record PerformanceReport(RunRecord Run, IReadOnlyList<StageSample> Stages,
    IReadOnlyList<ItemSample> Items, IReadOnlyList<MemorySample> Memory, IReadOnlyList<ErrorCode> Errors)
{
    public int FormatVersion => 1;
    public LatencyStatistics Latency => LatencyStatistics.Calculate(Items.Select(i => i.ElapsedMs));
    public double? Throughput => Run.ElapsedMs > 0 ? (Run.Spec.Kind==RunKind.Scan?Run.Scanned:Run.Attempted) / (Run.ElapsedMs / 1000) : null;
    public double? EffectiveThroughput => Run.ElapsedMs > 0 ? Run.Succeeded / (Run.ElapsedMs / 1000) : null;
    public double? SuccessRate => Run.Attempted > 0 ? (double)Run.Succeeded / Run.Attempted : null;
    public long? PeakPssBytes => Memory.Where(m => !m.DuringRestore&&m.PssBytes.HasValue).Select(m => m.PssBytes).DefaultIfEmpty().Max();
    public long? PeakManagedBytes => Memory.Where(m=>!m.DuringRestore).Select(m=>(long?)m.ManagedBytes).DefaultIfEmpty().Max();
}
