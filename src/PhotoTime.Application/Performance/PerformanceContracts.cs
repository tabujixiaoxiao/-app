using PhotoTime.Core.Performance;

namespace PhotoTime.Application.Performance;

public interface IPerformanceRepository
{
    Task AppendAsync(RunRecord run, IReadOnlyList<PerfEvent> events);
    Task<IReadOnlyList<RunRecord>> ListAsync(int limit = 100);
    Task<PerformanceReport?> GetAsync(Guid id);
    Task MarkInterruptedAsync();
    Task<bool> GetEnabledAsync();
    Task SetEnabledAsync(bool enabled);
    Task UpdateWaitAsync(Guid runId,double elapsedMs);
    // Internal recovery links contain only operation GUIDs and are never exported.
    Task LinkOperationAsync(Guid runId, string operationId);
    Task<IReadOnlyList<string>> GetOperationsAsync(Guid runId);
}
public interface IDeviceMetricsProvider
{
    DeviceProfile Profile { get; }
    MemorySample Sample(double elapsedMs);
}
public interface IPerformanceMonitor
{
    bool Enabled { get; set; }
    PerformanceRun Start(RunSpec spec, bool force = false);
}
public interface IStressStorageInfo
{
    long AvailableBytes { get; }
    long BackupUsedBytes { get; }
}
