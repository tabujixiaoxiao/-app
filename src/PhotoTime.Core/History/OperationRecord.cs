using PhotoTime.Core.Metadata;

namespace PhotoTime.Core.History;

public enum OperationState { BackingUp, BackedUp, Failed, Cancelled }
public sealed record BackupArtifact(string Key, long Length, string Sha256);
public sealed record OperationRecord(string Id, string SourceId, string SourceName,
    DateTimeOffset CreatedUtc, OperationState State, BackupArtifact? Backup,
    PhotoMetadata? OriginalMetadata, string Message);
public sealed record AppSettings(int BackupLimitMb = 1024);
