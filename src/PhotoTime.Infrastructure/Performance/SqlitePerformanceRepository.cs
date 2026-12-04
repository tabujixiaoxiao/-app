using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;

namespace PhotoTime.Infrastructure.Performance;

public sealed class SqlitePerformanceRepository(string path) : IPerformanceRepository
{
    private readonly SemaphoreSlim _gate = new(1);
    private async Task<T> Access<T>(Func<SqliteConnection,Task<T>> action)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=path, Pooling=false }.ToString());
            await db.OpenAsync();
            using var schema=db.CreateCommand();
            schema.CommandText="PRAGMA user_version;";
            if(Convert.ToInt64(await schema.ExecuteScalarAsync())>1)throw new InvalidDataException("性能数据库版本不兼容。");
            schema.CommandText="""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS Runs(Id TEXT PRIMARY KEY,Started TEXT NOT NULL,Payload TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Samples(Id INTEGER PRIMARY KEY,RunId TEXT NOT NULL,Payload TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS IX_Samples_Run ON Samples(RunId,Id);
                CREATE TABLE IF NOT EXISTS Config(Id INTEGER PRIMARY KEY,Enabled INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS RecoveryLinks(RunId TEXT NOT NULL,OperationId TEXT NOT NULL,PRIMARY KEY(RunId,OperationId));
                PRAGMA user_version=1;
                """;
            await schema.ExecuteNonQueryAsync();
            return await action(db);
        }
        finally { _gate.Release(); }
    }
    public Task AppendAsync(RunRecord run,IReadOnlyList<PerfEvent> events)=>Access(async db=>
    {
        using var tx=db.BeginTransaction();
        using var command=db.CreateCommand(); command.Transaction=tx;
        command.CommandText="INSERT INTO Runs VALUES($id,$at,$json) ON CONFLICT(Id) DO UPDATE SET Payload=excluded.Payload;";
        command.Parameters.AddWithValue("$id",run.Id.ToString());
        command.Parameters.AddWithValue("$at",run.StartedUtc.ToString("O"));
        command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(run));
        await command.ExecuteNonQueryAsync(); command.Parameters.Clear();
        command.CommandText="INSERT INTO Samples(RunId,Payload) VALUES($id,$json);";
        command.Parameters.AddWithValue("$id",run.Id.ToString());
        var value=command.Parameters.Add("$json",SqliteType.Text);
        using var link=db.CreateCommand();link.Transaction=tx;
        link.CommandText="INSERT OR IGNORE INTO RecoveryLinks VALUES($run,$operation);";
        link.Parameters.AddWithValue("$run",run.Id.ToString());var operation=link.Parameters.Add("$operation",SqliteType.Text);
        foreach(var item in events)
        {
            if(item.RecoveryOperation is {} id){operation.Value=id.ToString("N");await link.ExecuteNonQueryAsync();}
            else {value.Value=JsonSerializer.Serialize(item);await command.ExecuteNonQueryAsync();}
        }
        tx.Commit();return true;
    });
    public Task<IReadOnlyList<RunRecord>> ListAsync(int limit=100)=>Access<IReadOnlyList<RunRecord>>(async db=>
    {
        using var command=db.CreateCommand();command.CommandText="SELECT Payload FROM Runs ORDER BY Started DESC LIMIT $n;";
        command.Parameters.AddWithValue("$n",Math.Clamp(limit,1,1000));
        using var reader=await command.ExecuteReaderAsync();var result=new List<RunRecord>();
        while(await reader.ReadAsync())result.Add(JsonSerializer.Deserialize<RunRecord>(reader.GetString(0))!);
        return result;
    });
    public Task<PerformanceReport?> GetAsync(Guid id)=>Access<PerformanceReport?>(async db=>
    {
        using var command=db.CreateCommand();command.CommandText="SELECT Payload FROM Runs WHERE Id=$id;";
        command.Parameters.AddWithValue("$id",id.ToString());
        var json=await command.ExecuteScalarAsync() as string;if(json is null)return null;
        var run=JsonSerializer.Deserialize<RunRecord>(json)!;
        command.CommandText="SELECT Payload FROM Samples WHERE RunId=$id ORDER BY Id;";
        using var reader=await command.ExecuteReaderAsync();var events=new List<PerfEvent>();
        while(await reader.ReadAsync())events.Add(JsonSerializer.Deserialize<PerfEvent>(reader.GetString(0))!);
        return new(run,events.Where(e=>e.Stage is not null).Select(e=>e.Stage!).ToArray(),
            events.Where(e=>e.Item is not null).Select(e=>e.Item!).ToArray(),
            events.Where(e=>e.Memory is not null).Select(e=>e.Memory!).ToArray(),
            events.Where(e=>e.Error.HasValue).Select(e=>e.Error!.Value).ToArray());
    });
    public Task MarkInterruptedAsync()=>Access(async db=>
    {
        using var command=db.CreateCommand();command.CommandText="UPDATE Runs SET Payload=json_set(Payload,'$.State',$state,'$.Incomplete',json('true')) WHERE json_extract(Payload,'$.State')=$running;";
        command.Parameters.AddWithValue("$state",(int)RunState.Interrupted);command.Parameters.AddWithValue("$running",(int)RunState.Running);
        await command.ExecuteNonQueryAsync();return true;
    });
    public Task<bool> GetEnabledAsync()=>Access(async db=>
    {using var c=db.CreateCommand();c.CommandText="SELECT Enabled FROM Config WHERE Id=1;";return await c.ExecuteScalarAsync() is not long n||n!=0;});
    public Task SetEnabledAsync(bool enabled)=>Access(async db=>
    {using var c=db.CreateCommand();c.CommandText="INSERT INTO Config VALUES(1,$e) ON CONFLICT(Id) DO UPDATE SET Enabled=excluded.Enabled;";c.Parameters.AddWithValue("$e",enabled?1:0);await c.ExecuteNonQueryAsync();return true;});
    public Task UpdateWaitAsync(Guid runId,double elapsedMs)=>Access(async db=>
    {using var c=db.CreateCommand();c.CommandText="UPDATE Runs SET Payload=json_set(Payload,'$.InterRoundWaitMs',$ms) WHERE Id=$id;";c.Parameters.AddWithValue("$ms",elapsedMs);c.Parameters.AddWithValue("$id",runId.ToString());await c.ExecuteNonQueryAsync();return true;});
    public Task LinkOperationAsync(Guid runId,string operationId)=>Access(async db=>
    {if(!Guid.TryParseExact(operationId,"N",out _))throw new ArgumentException("恢复关联必须为操作 GUID。");using var c=db.CreateCommand();c.CommandText="INSERT OR IGNORE INTO RecoveryLinks VALUES($r,$o);";c.Parameters.AddWithValue("$r",runId.ToString());c.Parameters.AddWithValue("$o",operationId);await c.ExecuteNonQueryAsync();return true;});
    public Task<IReadOnlyList<string>> GetOperationsAsync(Guid runId)=>Access<IReadOnlyList<string>>(async db=>
    {using var c=db.CreateCommand();c.CommandText="SELECT OperationId FROM RecoveryLinks WHERE RunId=$r;";c.Parameters.AddWithValue("$r",runId.ToString());using var reader=await c.ExecuteReaderAsync();var result=new List<string>();while(await reader.ReadAsync())result.Add(reader.GetString(0));return result;});
}
