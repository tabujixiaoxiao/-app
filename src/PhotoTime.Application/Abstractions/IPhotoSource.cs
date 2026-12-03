namespace PhotoTime.Application.Abstractions;

public sealed record PhotoFolder(string Id, string Name);
public sealed record PhotoFile(string Id, string Name, string RelativePath, long? Size, DateTimeOffset? Modified);
public sealed record ScanUpdate(PhotoFile? Photo, string? Error);
public sealed record ScanSummary(int Images, int Errors);

public interface IPhotoSource
{
    Task<PhotoFolder?> PickFolderAsync();
    Task<ScanSummary> ScanAsync(PhotoFolder folder, IProgress<ScanUpdate> progress, CancellationToken cancellationToken);
    Task<Stream> OpenThumbnailAsync(string id, CancellationToken cancellationToken);
    Task<Stream> OpenOriginalAsync(string id, CancellationToken cancellationToken);
}
