using PhotoTime.Core.Metadata;

namespace PhotoTime.Core.History;

public enum OperationState { BackingUp, BackedUp, Failed, Cancelled, Writing, Partial, Completed,
    RollingBack, RolledBack, Restoring, Restored, Conflict, RecoveryRequired, RestoredPartial }
public sealed record BackupArtifact(string Key, long Length, string Sha256);
public sealed record OperationRecord(string Id, string SourceId, string SourceName,
    DateTimeOffset CreatedUtc, OperationState State, BackupArtifact? Backup,
    PhotoMetadata? OriginalMetadata, string Message, DateTimeOffset? Target = null,
    string? WrittenSha256 = null, IReadOnlyList<FieldResult>? Fields = null);
public sealed record AppSettings(int BackupLimitMb = 1024);
