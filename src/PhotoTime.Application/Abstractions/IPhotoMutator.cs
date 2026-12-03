using PhotoTime.Core.History;

namespace PhotoTime.Application.Abstractions;

public interface IPhotoMutator
{
    Task ReplaceContentAsync(string id, Stream content, CancellationToken cancellationToken);
    Task<FieldResult> SetModifiedAsync(string id, DateTimeOffset target, CancellationToken cancellationToken);
    Task<FieldResult> RefreshAlbumAsync(string id, long? expectedTakenMs, long? expectedModifiedMs, CancellationToken cancellationToken);
}
