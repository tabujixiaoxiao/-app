using System.Runtime.CompilerServices;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.Metadata;

namespace PhotoTime.Application.Planning;

public sealed record PhotoInspection(string Id, PhotoMetadata? Metadata, string? Error);

public sealed class PhotoPreviewService(IPhotoInspector inspector)
{
    public async IAsyncEnumerable<PhotoInspection> InspectAsync(IEnumerable<string> ids,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PhotoInspection result;
            try
            {
                var metadata = await inspector.InspectAsync(id, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                result = new(id, metadata, null);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (Exception error)
            {
                result = new(id, null, error.Message);
            }
            yield return result;
        }
    }
}
