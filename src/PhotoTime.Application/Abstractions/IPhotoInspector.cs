using PhotoTime.Core.Metadata;

namespace PhotoTime.Application.Abstractions;

public interface IPhotoInspector
{
    Task<PhotoMetadata> InspectAsync(string id, CancellationToken cancellationToken);
}
