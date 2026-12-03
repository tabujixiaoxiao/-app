using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Planning;
using PhotoTime.Core.Metadata;

namespace PhotoTime.Core.Tests;

public class PhotoPreviewTests
{
    private static PhotoMetadata Snapshot()
    {
        var missing = new MetadataField(ReadState.Missing, null, "missing");
        var denied = new MetadataField(ReadState.Unavailable, null, "permission denied");
        var unknown = new FieldCapability(WriteCapability.RequiresVerification, "not verified");
        return new(missing, missing, missing, missing, denied, null, unknown,
            new(WriteCapability.Unsupported, "SAF"), unknown);
    }

    [Fact]
    public async Task PreservesIndependentFieldStates()
    {
        var metadata = Snapshot();
        var service = new PhotoPreviewService(new FakeInspector((_, _) => Task.FromResult(metadata)));
        var results = await Collect(service.InspectAsync(new[] { "one" }));
        var result = Assert.Single(results);
        Assert.Same(metadata, result.Metadata);
        Assert.Null(result.Error);
        Assert.Equal(ReadState.Unavailable, result.Metadata!.AlbumTaken.State);
        Assert.Equal(ReadState.Missing, result.Metadata.ExifOriginal.State);
        Assert.Equal(WriteCapability.RequiresVerification, result.Metadata.ExifWrite.State);
    }

    [Fact]
    public async Task IndividualFailureDoesNotPreventNextImage()
    {
        var service = new PhotoPreviewService(new FakeInspector((id, _) =>
            id == "bad" ? Task.FromException<PhotoMetadata>(new IOException("damaged")) : Task.FromResult(Snapshot())));
        var results = await Collect(service.InspectAsync(new[] { "bad", "good" }));
        Assert.Equal("damaged", results[0].Error);
        Assert.Null(results[0].Metadata);
        Assert.NotNull(results[1].Metadata);
    }

    [Fact]
    public async Task CancellationStopsSchedulingNextImage()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var service = new PhotoPreviewService(new FakeInspector((_, _) =>
        {
            calls++;
            cancellation.Cancel();
            return Task.FromResult(Snapshot());
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Collect(service.InspectAsync(new[] { "first", "second" }, cancellation.Token)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AlreadyCancelledDoesNotRead()
    {
        var calls = 0;
        var service = new PhotoPreviewService(new FakeInspector((_, _) => { calls++; return Task.FromResult(Snapshot()); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Collect(service.InspectAsync(new[] { "one" }, new CancellationToken(true))));
        Assert.Equal(0, calls);
    }

    private static async Task<List<PhotoInspection>> Collect(IAsyncEnumerable<PhotoInspection> source)
    {
        var items = new List<PhotoInspection>();
        await foreach (var item in source) items.Add(item);
        return items;
    }

    private sealed class FakeInspector(Func<string, CancellationToken, Task<PhotoMetadata>> read) : IPhotoInspector
    {
        public Task<PhotoMetadata> InspectAsync(string id, CancellationToken cancellationToken) => read(id, cancellationToken);
    }
}
