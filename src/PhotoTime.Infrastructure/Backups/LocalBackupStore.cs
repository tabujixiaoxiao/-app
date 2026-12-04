using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Security.Cryptography;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;

namespace PhotoTime.Infrastructure.Backups;

/// <summary>Private local byte backups. Never derives filenames from untrusted source names.</summary>
public sealed class LocalBackupStore(string directory, Func<long?>? availableBytes = null) : IBackupStore
{
    private readonly string _root = Path.GetFullPath(directory);
    private readonly SemaphoreSlim _gate = new(1);
    private const long ReserveBytes = 16 * 1024 * 1024;
    private int _usageBatches;
    private long? _usedBytes;
#if PHOTOTIME_BACKUP_PER_IMAGE
    private static bool ReuseBatchUsage => false;
#else
    private static bool ReuseBatchUsage => true;
#endif

    // This private directory has one application-owned writer (the registered singleton).
    // Never reuse accounting across batches or after a failed/cancelled create.
    public async ValueTask<IAsyncDisposable?> BeginBatchAsync(CancellationToken cancellationToken)
    {
        if (!ReuseBatchUsage) { cancellationToken.ThrowIfCancellationRequested(); return null; }
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_usageBatches++ == 0) _usedBytes = null;
            return new UsageBatch(this);
        }
        finally { _gate.Release(); }
    }

    private sealed class UsageBatch(LocalBackupStore owner) : IAsyncDisposable
    {
        private LocalBackupStore? _owner = owner;
        public async ValueTask DisposeAsync()
        {
            var store = Interlocked.Exchange(ref _owner, null);
            if (store is null) return;
            await store._gate.WaitAsync();
            try { if (--store._usageBatches == 0) store._usedBytes = null; }
            finally { store._gate.Release(); }
        }
    }

    private long UsedBytes(CancellationToken cancellationToken)
    {
        if (_usageBatches > 0 && _usedBytes is { } cached) return cached;
        using var timing = PerformanceContext.Measure(PerfStage.BackupInventory);
        long used = 0;
        // Include orphan .partial files and unknown entries; never assume only .bin files occupy quota.
        foreach (var path in Directory.EnumerateFiles(_root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            used = checked(used + new FileInfo(path).Length);
        }
        if (_usageBatches > 0) _usedBytes = used;
        return used;
    }

    public async Task<BackupArtifact> CreateAsync(string key, Stream source, long? expectedLength, long quotaBytes, CancellationToken cancellationToken)
    {
        using var timing=PerformanceContext.Measure(PerfStage.Backup);
        if (!Guid.TryParseExact(key, "N", out _)) throw new ArgumentException("备份标识无效。", nameof(key));
        if (expectedLength < 0 || quotaBytes <= 0) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        await _gate.WaitAsync(cancellationToken);
        var temporary = Path.Combine(_root, key + ".partial");
        try
        {
            long used, remaining;
            using (PerformanceContext.Measure(PerfStage.BackupQuota))
            {
                Directory.CreateDirectory(_root);
                used = UsedBytes(cancellationToken);
                remaining = Math.Max(0, quotaBytes - used);
                var free = availableBytes?.Invoke();
                if (free is { } space) remaining = Math.Min(remaining, Math.Max(0, space - ReserveBytes));
                if (expectedLength is { } expected && expected > remaining) throw new IOException("备份配额或可用空间不足。");
            }
            long length = 0;
            string hash;
            using (PerformanceContext.Measure(PerfStage.BackupCopy))
            using (var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
                var buffer = new byte[131072];
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken);
                    if (read == 0) break;
                    if (read > remaining - length) throw new IOException("图片超过剩余备份配额或可用空间。");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    digest.AppendData(buffer, 0, read);
                    length += read;
                }
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
                hash = Convert.ToHexString(digest.GetHashAndReset());
            }
            if (expectedLength is { } size && length != size) throw new IOException("读取字节数与原始文件大小不一致，备份不可信。");
            using (PerformanceContext.Measure(PerfStage.BackupVerify))
            await using (var check = File.OpenRead(temporary))
            {
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(check, cancellationToken));
                if (!hash.Equals(actual, StringComparison.Ordinal)) throw new IOException("备份回读校验失败。");
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, Path.Combine(_root, key + ".bin"));
            if (_usageBatches > 0) _usedBytes = checked(used + length);
            return new(key, length, hash);
        }
        catch
        {
            _usedBytes = null;
            throw;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { _usedBytes = null; throw; }
            finally { _gate.Release(); }
        }
    }

    public async Task<Stream> OpenVerifiedAsync(BackupArtifact artifact, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(artifact.Key, "N", out _)) throw new InvalidDataException("备份标识无效。");
        var stream = new FileStream(Path.Combine(_root, artifact.Key + ".bin"), FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
        try
        {
            if (stream.Length != artifact.Length) throw new InvalidDataException("备份长度不一致。");
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!hash.Equals(artifact.Sha256, StringComparison.Ordinal)) throw new InvalidDataException("备份校验值不一致。");
            stream.Position = 0;
            return stream;
        }
        catch { await stream.DisposeAsync(); throw; }
    }
}
