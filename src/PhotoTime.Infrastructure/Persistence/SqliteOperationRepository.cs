using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;

namespace PhotoTime.Infrastructure.Persistence;

public sealed class SqliteOperationRepository(string databasePath, bool usePooling = false) : IOperationRepository
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder {
        DataSource = Path.GetFullPath(databasePath), Pooling = usePooling
    }.ToString();
    private readonly SemaphoreSlim _gate = new(1);
    private bool _initialized;

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct);
            if (_initialized) return connection;
            using var version = connection.CreateCommand();
            version.CommandText = "PRAGMA user_version;";
            var schema = Convert.ToInt32(await version.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            if (schema > 1) throw new InvalidOperationException("数据库版本高于当前应用，不能降级打开。");
            if (schema == 0)
            {
                using var migration = connection.CreateCommand();
                migration.CommandText = """
                    BEGIN IMMEDIATE;
                    CREATE TABLE IF NOT EXISTS Operations (
                        Id TEXT PRIMARY KEY, CreatedUtc TEXT NOT NULL, State TEXT NOT NULL, Payload TEXT NOT NULL);
                    CREATE INDEX IF NOT EXISTS IX_Operations_Created ON Operations(CreatedUtc DESC);
                    CREATE TABLE IF NOT EXISTS OperationEvents (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT, OperationId TEXT NOT NULL,
                        AtUtc TEXT NOT NULL, State TEXT NOT NULL, Message TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
                    PRAGMA user_version=1;
                    COMMIT;
                    """;
                await migration.ExecuteNonQueryAsync(ct);
            }
            using var durability = connection.CreateCommand();
            durability.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;";
            await durability.ExecuteNonQueryAsync(ct);
            _initialized = true;
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    public async Task SaveAsync(OperationRecord operation, CancellationToken cancellationToken = default)
    {
        using var timing=PerformanceContext.Measure(PerfStage.DatabaseWrite);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            using var transaction = db.BeginTransaction();
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Operations(Id,CreatedUtc,State,Payload) VALUES($id,$created,$state,$json)
                ON CONFLICT(Id) DO UPDATE SET State=excluded.State,Payload=excluded.Payload;
                INSERT INTO OperationEvents(OperationId,AtUtc,State,Message) VALUES($id,$at,$state,$message);
                """;
            command.Parameters.AddWithValue("$id", operation.Id);
            command.Parameters.AddWithValue("$created", operation.CreatedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$state", operation.State.ToString());
            command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(operation));
            command.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$message", operation.Message);
            await command.ExecuteNonQueryAsync(cancellationToken);
            transaction.Commit();
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<OperationRecord>> ListAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT Payload FROM Operations ORDER BY CreatedUtc DESC,Id DESC LIMIT $limit;";
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var results = new List<OperationRecord>();
            while (await reader.ReadAsync(cancellationToken))
                results.Add(JsonSerializer.Deserialize<OperationRecord>(reader.GetString(0)) ?? throw new InvalidDataException("历史记录内容无效。"));
            return results;
        }
        finally { _gate.Release(); }
    }

    public async Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT Value FROM Settings WHERE Key='app';";
            var value = await command.ExecuteScalarAsync(cancellationToken) as string;
            return value is null ? new() : JsonSerializer.Deserialize<AppSettings>(value) ?? throw new InvalidDataException("配置无效。");
        }
        finally { _gate.Release(); }
    }

    public async Task<OperationRecord?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT Payload FROM Operations WHERE Id=$id;";
            command.Parameters.AddWithValue("$id", id);
            var value = await command.ExecuteScalarAsync(cancellationToken) as string;
            return value is null ? null : JsonSerializer.Deserialize<OperationRecord>(value);
        }
        finally { _gate.Release(); }
    }

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (settings.BackupLimitMb is < 64 or > 65536) throw new ArgumentOutOfRangeException(nameof(settings));
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO Settings(Key,Value) VALUES('app',$value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value;";
            command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(settings));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }
}
