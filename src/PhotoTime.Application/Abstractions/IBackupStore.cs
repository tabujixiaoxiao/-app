using PhotoTime.Core.History;

namespace PhotoTime.Application.Abstractions;

public interface IBackupStore
{
    Task<BackupArtifact> CreateAsync(string key, Stream source, long? expectedLength, long quotaBytes, CancellationToken cancellationToken);
    Task<Stream> OpenVerifiedAsync(BackupArtifact artifact, CancellationToken cancellationToken);
}
