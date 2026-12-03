using Microsoft.Data.Sqlite;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Processing;
using PhotoTime.Core.History;
using PhotoTime.Core.Metadata;
using PhotoTime.Infrastructure.Backups;
using PhotoTime.Infrastructure.Persistence;

namespace PhotoTime.Core.Tests;

public class PersistenceAndBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PhotoTimeTests", Guid.NewGuid().ToString("N"));
    private string Backups => Path.Combine(_root, "backups");
    private SqliteOperationRepository Repository() => new(Path.Combine(_root, "history.db"));
    private static string Key() => Guid.NewGuid().ToString("N");

    [Fact]
    public async Task HistoryAndSettingsSurviveReopeningAndUpdateWithoutDuplicates()
    {
        var repository = Repository();
        var record = new OperationRecord(Key(), "content://source", "图片'20260612.jpg", DateTimeOffset.UtcNow,
            OperationState.BackingUp, null, null, "start");
        await repository.SaveAsync(record);
        await repository.SaveAsync(record with { State = OperationState.Failed, Message = "disk full" });
        await repository.SaveSettingsAsync(new(512));
        var reopened = Repository();
        var saved = Assert.Single(await reopened.ListAsync());
        Assert.Equal(OperationState.Failed, saved.State);
        Assert.Equal(record.SourceName, saved.SourceName);
        Assert.Equal("disk full", saved.Message);
        Assert.Equal(512, (await reopened.LoadSettingsAsync()).BackupLimitMb);
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_root, "history.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM OperationEvents;";
        Assert.Equal(2L, command.ExecuteScalar());
    }

    [Fact]
    public async Task PooledWalHistorySurvivesPoolClosureAndPreservesEveryEvent()
    {
        var path = Path.Combine(_root, "pooled.db");
        var repository = new SqliteOperationRepository(path, usePooling: true);
        var record = new OperationRecord(Key(), "source", "20260612.jpg", DateTimeOffset.UtcNow,
            OperationState.BackingUp, null, null, "start");
        try
        {
            await repository.SaveAsync(record);
            await repository.SaveAsync(record with { State = OperationState.BackedUp });
            using var db = new SqliteConnection($"Data Source={path};Pooling=True");
            await db.OpenAsync();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", await command.ExecuteScalarAsync());
            command.CommandText = "PRAGMA synchronous;";
            Assert.Equal(2L, await command.ExecuteScalarAsync());
            command.CommandText = "SELECT COUNT(*) FROM OperationEvents;";
            Assert.Equal(2L, await command.ExecuteScalarAsync());
        }
        finally
        {
            using var pool = new SqliteConnection($"Data Source={path};Pooling=True");
            SqliteConnection.ClearPool(pool);
        }
        Assert.Equal(OperationState.BackedUp, Assert.Single(await new SqliteOperationRepository(path).ListAsync()).State);
    }

    [Fact]
    public async Task RejectsNewerDatabaseSchema()
    {
        Directory.CreateDirectory(_root);
        using (var db = new SqliteConnection($"Data Source={Path.Combine(_root, "history.db")};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA user_version=99;";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => Repository().ListAsync());
    }

    [Fact]
    public async Task BackupRoundtripAndTamperingDetection()
    {
        var bytes = new byte[] { 255, 216, 1, 2, 3, 255, 217 };
        var store = new LocalBackupStore(Backups);
        var artifact = await store.CreateAsync(Key(), new MemoryStream(bytes), bytes.Length, 1024, default);
        await using (var restored = await store.OpenVerifiedAsync(artifact, default))
        {
            using var copy = new MemoryStream();
            await restored.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        var changed = bytes.ToArray();
        changed[2]++;
        await File.WriteAllBytesAsync(Path.Combine(Backups, artifact.Key + ".bin"), changed);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.OpenVerifiedAsync(artifact, default));
    }

    [Theory]
    [InlineData(4, 100L, 5L)]
    [InlineData(5, 4L, null)]
    public async Task RejectsChangedSizeOrExceededQuota(int inputLength, long quota, long? expected)
    {
        var store = new LocalBackupStore(Backups);
        await Assert.ThrowsAsync<IOException>(() => store.CreateAsync(Key(), new MemoryStream(new byte[inputLength]), expected, quota, default));
        Assert.Empty(Directory.GetFiles(Backups));
    }

    [Fact]
    public async Task InsufficientDiskPreventsBackup()
    {
        var store = new LocalBackupStore(Backups, () => 1);
        await Assert.ThrowsAsync<IOException>(() => store.CreateAsync(Key(), new MemoryStream(new byte[4]), 4, 100, default));
        Assert.Empty(Directory.GetFiles(Backups));
    }

    [Fact]
    public async Task CancellationLeavesNoCompletedBackup()
    {
        var store = new LocalBackupStore(Backups);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.CreateAsync(Key(), new MemoryStream(new byte[4]), 4, 100, new CancellationToken(true)));
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task RejectsBackupKeyTraversal()
    {
        var store = new LocalBackupStore(Backups);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.OpenVerifiedAsync(new("../outside", 0, ""), default));
    }

    [Fact]
    public async Task BackupServicePersistsVerifiedSnapshot()
    {
        var source = new FakeSource(false);
        var service = new PhotoBackupService(source, new FakeInspector(), new LocalBackupStore(Backups), Repository());
        var result = await service.BackupAsync(new("source", "20260612.jpg", "", 4, null), default);
        Assert.Equal(OperationState.BackedUp, result.State);
        Assert.NotNull(result.Backup);
        Assert.Equal(2, source.Opens);
        Assert.Equal(result, Assert.Single(await Repository().ListAsync()));
    }

    [Fact]
    public async Task BackupServiceDetectsSourceChangingWithoutSizeChange()
    {
        var source = new FakeSource(true);
        var service = new PhotoBackupService(source, new FakeInspector(), new LocalBackupStore(Backups), Repository());
        var result = await service.BackupAsync(new("source", "20260612.jpg", "", 4, null), default);
        Assert.Equal(OperationState.Failed, result.State);
        Assert.Contains("发生变化", result.Message);
        Assert.Equal(OperationState.Failed, Assert.Single(await Repository().ListAsync()).State);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private sealed class FakeSource(bool change) : IPhotoSource
    {
        public int Opens;
        public Task<Stream> OpenOriginalAsync(string id, CancellationToken ct)
        {
            Opens++;
            return Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3, change && Opens > 1 ? (byte)9 : (byte)4 }));
        }
        public Task<PhotoFolder?> PickFolderAsync() => throw new NotSupportedException();
        public Task<ScanSummary> ScanAsync(PhotoFolder folder, IProgress<ScanUpdate> progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream> OpenThumbnailAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeInspector : IPhotoInspector
    {
        public Task<PhotoMetadata> InspectAsync(string id, CancellationToken ct)
        {
            var field = new MetadataField(ReadState.Missing, null);
            var ability = new FieldCapability(WriteCapability.Unsupported, "test");
            return Task.FromResult(new PhotoMetadata(field, field, field, field, field, null, ability, ability, ability));
        }
    }
}
