using PhotoTime.Core.History;

namespace PhotoTime.Application.Abstractions;

public interface IBackupStore
{
    // A scope may reuse private-directory usage within a batch. Older stores can keep per-item accounting.
    ValueTask<IAsyncDisposable?> BeginBatchAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IAsyncDisposable?>(null);
    Task<BackupArtifact> CreateAsync(string key, Stream source, long? expectedLength, long quotaBytes, CancellationToken cancellationToken);
    Task<Stream> OpenVerifiedAsync(BackupArtifact artifact, CancellationToken cancellationToken);
}
