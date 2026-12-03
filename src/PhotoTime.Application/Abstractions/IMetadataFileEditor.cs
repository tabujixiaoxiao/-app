namespace PhotoTime.Application.Abstractions;

/// <summary>Edits a private staging copy only. The caller owns backup and source commit/rollback.</summary>
public interface IMetadataFileEditor
{
    Task EditOriginalTimeAsync(string stagingPath, DateTimeOffset target, CancellationToken cancellationToken);
}
