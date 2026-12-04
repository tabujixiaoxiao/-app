using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PhotoTime.Core.Performance;

namespace PhotoTime.Infrastructure.Performance;

public static class PerformanceExport
{
    private static readonly JsonSerializerOptions Options=new(){WriteIndented=true,Converters={new JsonStringEnumConverter()}};
    public static string Json(PerformanceReport report)=>JsonSerializer.Serialize(report,Options);
    private static string Cell(object? value)
    {
        var text=value is IFormattable f?f.ToString(null,CultureInfo.InvariantCulture):value?.ToString()??"";
        if(text.StartsWith('=')||text.StartsWith('+')||text.StartsWith('-')||text.StartsWith('@'))text="'"+text;
        return "\""+text.Replace("\"","\"\"")+"\"";
    }
    private static string Csv(params object?[][] rows)=>string.Join("\r\n",rows.Select(row=>string.Join(',',row.Select(Cell))))+"\r\n";
    public static IReadOnlyDictionary<string,string> CsvFiles(PerformanceReport report)
    {
        var r=report.Run;var l=report.Latency;
        var summary=Csv(new object?[]{"formatVersion","runId","kind","state","workflowId","datasetId","campaignId","round","rounds","manufacturer","model","system","api","appVersion","runtime","buildFingerprint","debug","requestedConcurrency","workerLimit","writeConcurrency","actualReadPeak","cacheCleared","startedUtc","processingMs","wallMs","scanned","filtered","pending","attempted","success","failed","cancelled","notStarted","knownBytes","unknownSizes","throughput","effectiveThroughput","successRate","meanMs","p50Ms","p95Ms","p99Ms","sampledPeakPssBytes","sampledPeakManagedBytes","memorySampleIntervalMs","exceptions","dropped","incomplete","restored","restoreFailed","interRoundWaitMs","driver"},
            new object?[]{1,r.Id,r.Spec.Kind,r.State,r.Spec.WorkflowId,r.Spec.DatasetId,r.Spec.CampaignId,r.Spec.Configuration?.Round,r.Spec.Configuration?.Rounds,r.Device.Manufacturer,r.Device.Model,r.Device.SystemVersion,r.Device.ApiLevel,r.Device.AppVersion,r.Device.RuntimeVersion,r.Device.BuildFingerprint,r.Device.DebugBuild,r.Spec.Configuration?.RequestedConcurrency,r.Spec.Configuration?.WorkerLimit,r.Spec.Configuration?.WriteConcurrency,r.ActualReadPeak,r.Spec.Configuration?.CacheCleared,r.StartedUtc.ToString("O"),r.ElapsedMs,r.WallElapsedMs,r.Scanned,r.Filtered,r.Pending,r.Attempted,r.Succeeded,r.Failed,r.Cancelled,r.NotStarted,r.KnownBytes,r.UnknownSizes,report.Throughput,report.EffectiveThroughput,report.SuccessRate,l.MeanMs,l.P50Ms,l.P95Ms,l.P99Ms,report.PeakPssBytes,report.PeakManagedBytes,r.MemorySampleIntervalMs,r.ExceptionCount,r.DroppedSamples,r.Incomplete,r.Restored,r.RestoreFailed,r.InterRoundWaitMs,r.Spec.Driver});
        var stages=new List<object?[]>{new object?[]{"stage","ordinal","elapsedMs","duringRestore"}};
        stages.AddRange(report.Stages.Select(s=>new object?[]{s.Stage,s.Ordinal,s.ElapsedMs,s.DuringRestore}));
        var items=new List<object?[]>{new object?[]{"ordinal","elapsedMs","outcome","albumVerified"}};
        items.AddRange(report.Items.Select(i=>new object?[]{i.Ordinal,i.ElapsedMs,i.Outcome,i.AlbumVerified}));
        var memory=new List<object?[]>{new object?[]{"offsetMs","managedBytes","pssBytes","duringRestore"}};
        memory.AddRange(report.Memory.Select(m=>new object?[]{m.OffsetMs,m.ManagedBytes,m.PssBytes,m.DuringRestore}));
        var errors=new List<object?[]>{new object?[]{"errorCategory","count"}};
        errors.AddRange(report.Errors.GroupBy(e=>e).Select(g=>new object?[]{g.Key,g.Count()}));
        return new Dictionary<string,string>{{"summary.csv",summary},{"stages.csv",Csv(stages.ToArray())},{"items.csv",Csv(items.ToArray())},{"memory.csv",Csv(memory.ToArray())},{"errors.csv",Csv(errors.ToArray())}};
    }
    public static async Task<IReadOnlyList<string>> WriteAsync(PerformanceReport report,string directory,bool json)
    {
        Directory.CreateDirectory(directory);var paths=new List<string>();
        if(json){var path=Path.Combine(directory,"PhotoTime-performance-"+report.Run.Id+".json");await File.WriteAllTextAsync(path,Json(report));paths.Add(path);}
        else foreach(var file in CsvFiles(report)){var path=Path.Combine(directory,file.Key);await File.WriteAllTextAsync(path,file.Value,new UTF8Encoding(true));paths.Add(path);}
        return paths;
    }
}
