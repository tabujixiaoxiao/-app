using PhotoTime.Core.Metadata;

namespace PhotoTime.Application.Abstractions;

public interface IPhotoInspector
{
    Task<PhotoMetadata> InspectAsync(string id, CancellationToken cancellationToken);
    Task<PhotoMetadata> InspectFileTimeAsync(string id, CancellationToken cancellationToken) => InspectAsync(id, cancellationToken);
}
