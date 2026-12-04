using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Performance;
using PhotoTime.App.Services;
using PhotoTime.Core.Performance;
using PhotoTime.Infrastructure.Performance;

namespace PhotoTime.App.ViewModels;

public sealed class PerformanceRow : ViewModelBase
{
    public RunRecord Record { get; }
    private bool _selected;
    public bool Selected {get=>_selected;set=>SetProperty(ref _selected,value);}
    public string Label=> $"{Record.StartedUtc.ToLocalTime():MM-dd HH:mm:ss} · {Record.Spec.Kind} · {Record.State}\n{Record.Device.AppVersion} · {Record.Attempted}/{Record.Pending} 张 · {Record.ElapsedMs/1000:F2}s";
    public ICommand OpenCommand {get;}
    public PerformanceRow(RunRecord record,Action<PerformanceRow> open){Record=record;OpenCommand=new Command(()=>open(this));}
}

public sealed class DeveloperViewModel(PerformanceMonitor monitor,IPerformanceRepository repository,
    IPhotoSource source,StressTestRunner runner,TestActivity activity,IUserConfirmation confirmation,
    IOperationRepository operations,IStressStorageInfo storage) : ViewModelBase
{
    private bool _enabled=true,_readOnly=true,_copies,_busy;
    private int _countIndex,_concurrencyIndex;
    private string _rounds="3",_dataset=Guid.NewGuid().ToString(),_status="测试仅使用单独准备的副本目录。",_detail="选择历史记录查看报告。";
    private CancellationTokenSource? _cancel;
    private PreparedTest? _prepared;
    private Guid? _current;
    public bool CanExport=>_current.HasValue;
    public event Action? ShowDetailRequested;
    public ObservableCollection<PerformanceRow> Reports {get;}=new();
    public string[] Counts {get;}=["100 张","1000 张"];
    public string[] Concurrencies {get;}=["1 个读取任务","2 个读取任务","4 个读取任务"];
    public bool Enabled {get=>_enabled;set {if(SetProperty(ref _enabled,value))monitor.Enabled=value;} }
    public bool ReadOnly {get=>_readOnly;set {if(SetProperty(ref _readOnly,value))_prepared=null;} }
    public bool CopiesConfirmed {get=>_copies;set=>SetProperty(ref _copies,value);}
    public int CountIndex {get=>_countIndex;set {if(SetProperty(ref _countIndex,value))_prepared=null;} }
    public int ConcurrencyIndex {get=>_concurrencyIndex;set {if(SetProperty(ref _concurrencyIndex,value))_prepared=null;} }
    public string Rounds {get=>_rounds;set {if(SetProperty(ref _rounds,value))_prepared=null;} }
    public string Dataset {get=>_dataset;set {if(SetProperty(ref _dataset,value))_prepared=null;} }
    public bool Busy {get=>_busy;private set {if(SetProperty(ref _busy,value))Notify(nameof(Idle));} }
    public bool Idle=>!Busy;
    public string Status {get=>_status;private set=>SetProperty(ref _status,value);}
    public string Detail {get=>_detail;private set=>SetProperty(ref _detail,value);}
    private ICommand Action(Func<Task> action)=>new Command(async()=>
    {
        if(Busy)return;Busy=true;
        try{await action();}catch(OperationCanceledException){Status="测试已取消；已开始写入的副本会先完成或恢复。";}
        catch(Exception e){Status="操作未完成："+e.Message;}finally{Busy=false;}
    });
    public ICommand SaveCommand=>Action(async()=>{await repository.SetEnabledAsync(Enabled);Status="自动监控设置已保存。";});
    public ICommand RefreshCommand=>Action(LoadAsync);
    public ICommand PrepareCommand=>Action(async()=>
    {
        using var lease=activity.Enter(testing:true);if(lease is null){Status="请先等待其他图片操作完成。";return;}
        if(!CopiesConfirmed){Status="请确认此目录仅含测试副本。";return;}
        if(!int.TryParse(Rounds,out var rounds)||rounds is <1 or >10||!Guid.TryParse(Dataset,out var dataset))
        {Status="轮数需为 1～10，测试集编号需为有效 GUID。";return;}
        var folder=await source.PickFolderAsync();if(folder is null)return;
        using var ct=new CancellationTokenSource();_cancel=ct;
        try
        {
            _prepared=await runner.PrepareAsync(folder,dataset,new(CountIndex==0?100:1000,rounds,new[]{1,2,4}[Math.Clamp(ConcurrencyIndex,0,2)],ReadOnly),ct.Token);
            var settings=await operations.LoadSettingsAsync();
            var temporary=ReadOnly?0:2*_prepared.Files.Max(f=>f.Size??0)+16*1024*1024;
            Status=$"预检查通过：{_prepared.Files.Count} 张，{_prepared.Bytes/1048576d:F1} MiB。\n备份配额 {settings.BackupLimitMb} MiB，已使用 {storage.BackupUsedBytes/1048576d:F1} MiB；设备可用 {storage.AvailableBytes/1048576d:F1} MiB。\n{rounds} 轮预计新增备份 {_prepared.RequiredBackupBytes/1048576d:F1} MiB，暂存/安全余量 {temporary/1048576d:F1} MiB。未清理系统缓存。";
            await Reload();
        }
        finally{_cancel=null;}
    });
    public ICommand StartCommand=>Action(async()=>
    {
        using var lease=activity.Enter(testing:true);if(lease is null){Status="请先等待其他图片操作完成。";return;}
        if(_prepared is null||!CopiesConfirmed){Status="请先选择测试副本目录并完成预检查。";return;}
        if(!await confirmation.ConfirmAsync("开始压力测试",$"{_prepared.Options.Count} 张 × {_prepared.Options.Rounds} 轮。"+
            (_prepared.Options.ReadOnly?"只读取，不修改。":"将修改此测试副本目录，每轮调用撤销恢复；失败会停止，备份不会自动删除。")))return;
        using var ct=new CancellationTokenSource();_cancel=ct;
        try
        {
            var ids=await runner.RunAsync(_prepared,new Progress<string>(s=>Status=s),ct.Token);
            var records=await Task.WhenAll(ids.Select(id=>repository.GetAsync(id)));
            Status=records.Any(r=>r is null||r.Run.Incomplete)?"测试已结束，性能报告不完整，请查看报告；图片操作结果以操作历史为准。":records.All(r=>r!.Run.State==RunState.Completed)?(_prepared.Options.ReadOnly?"只读测试完成，未修改图片；成功/失败统计见报告。":"完整流程测试完成，字节与可恢复时间已校验恢复，详情见报告。"):"测试已停止，请查看报告及操作历史；不得直接认定副本已全部恢复。";
            _prepared=null;await Reload();
        }
        finally{_cancel=null;}
    });
    public ICommand CancelCommand=>new Command(()=>_cancel?.Cancel());
    public ICommand CompareCommand=>Action(async()=>
    {
        _current=null;Notify(nameof(CanExport));
        var selected=Reports.Where(r=>r.Selected).ToArray();if(selected.Length!=2){Status="请勾选两份报告，以较早一份为基准。";return;}
        var ordered=selected.OrderBy(r=>r.Record.StartedUtc).ToArray();
        var a=(await repository.GetAsync(ordered[0].Record.Id))!;var b=(await repository.GetAsync(ordered[1].Record.Id))!;
        static string Change(double? x,double? y)=>x is null||y is null||x==0?"无可比数据":$"{(y/x-1)*100:+0.00;-0.00;0}%";
        var warnings=new List<string>();
        if(a.Run.Spec.Kind!=b.Run.Spec.Kind)warnings.Add("测试类型不同");
        if(a.Run.Spec.Driver!=b.Run.Spec.Driver)warnings.Add("交互界面与调试验收驱动不同");
        if(a.Run.Spec.DatasetId is null||a.Run.Spec.DatasetId!=b.Run.Spec.DatasetId)warnings.Add("未确认同一测试集");
        if(a.Run.Device.Model!=b.Run.Device.Model||a.Run.Device.SystemVersion!=b.Run.Device.SystemVersion)warnings.Add("设备或系统不同");
        if(a.Run.Pending!=b.Run.Pending||a.Run.Scanned!=b.Run.Scanned||a.Run.Filtered!=b.Run.Filtered||a.Run.KnownBytes!=b.Run.KnownBytes||a.Run.UnknownSizes!=b.Run.UnknownSizes)warnings.Add("数量或体积不同");
        if(a.Run.Incomplete||b.Run.Incomplete||a.Run.State!=RunState.Completed||b.Run.State!=RunState.Completed)warnings.Add("存在未完成或不完整报告");
        Detail=$"基准 {a.Run.Id}\n候选 {b.Run.Id}\n"+(warnings.Count>0?"可比性限制："+string.Join("；",warnings):"同类型、同测试集、同设备与数量；仍需控制供电和温度。")+
            $"\n吞吐量变化 {Change(a.Throughput,b.Throughput)}\n有效修正吞吐量变化 {Change(a.EffectiveThroughput,b.EffectiveThroughput)}\nP50/P95/P99 变化 {Change(a.Latency.P50Ms,b.Latency.P50Ms)} / {Change(a.Latency.P95Ms,b.Latency.P95Ms)} / {Change(a.Latency.P99Ms,b.Latency.P99Ms)}\n平均耗时变化 {Change(a.Latency.MeanMs,b.Latency.MeanMs)}\nPSS 采样峰值变化 {Change(a.PeakPssBytes,b.PeakPssBytes)}\n托管采样峰值变化 {Change(a.PeakManagedBytes,b.PeakManagedBytes)}\n异常 {a.Run.ExceptionCount} → {b.Run.ExceptionCount}\n成功率 {a.SuccessRate:P2} → {b.SuccessRate:P2}\n请求并发 {a.Run.Spec.Configuration?.RequestedConcurrency} → {b.Run.Spec.Configuration?.RequestedConcurrency}，实际读取峰值 {a.Run.ActualReadPeak} → {b.Run.ActualReadPeak}";
        ShowDetailRequested?.Invoke();
    });
    public ICommand JsonCommand=>Action(()=>Export(true));
    public ICommand CsvCommand=>Action(()=>Export(false));
    private async Task Export(bool json)
    {
        if(_current is not {} id){Status="请先查看一份报告。";return;}
        var report=await repository.GetAsync(id);if(report is null)return;
        var files=await PerformanceExport.WriteAsync(report,Path.Combine(FileSystem.CacheDirectory,"performance-export",id.ToString()),json);
        await Share.Default.RequestAsync(new ShareMultipleFilesRequest("PhotoTime 性能报告",files.Select(p=>new ShareFile(p)).ToList()));
    }
    public async Task LoadAsync(){await monitor.InitializeAsync();Enabled=monitor.Enabled;await Reload();}
    private async Task Reload()
    {
        Reports.Clear();foreach(var record in await repository.ListAsync())Reports.Add(new(record,row=>_ = Open(row)));
    }
    private async Task Open(PerformanceRow row)
    {
        try{var report=await repository.GetAsync(row.Record.Id);if(report is not null){_current=row.Record.Id;Notify(nameof(CanExport));Detail=Describe(report);ShowDetailRequested?.Invoke();}}
        catch{Status="报告读取失败。";}
    }
    public static string Describe(PerformanceReport p)
    {
        static string N(double? v)=>v?.ToString("F3",CultureInfo.InvariantCulture)??"无数据";
        var r=p.Run;var l=p.Latency;
        var stages=string.Join("\n",p.Stages.GroupBy(s=>new{s.Stage,s.DuringRestore}).Select(g=>
        {var s=LatencyStatistics.Calculate(g.Select(v=>v.ElapsedMs));return $"{g.Key.Stage}{(g.Key.DuringRestore?"（恢复）":"")}: {g.Count()} 次，累计 {g.Sum(v=>v.ElapsedMs):F2}ms，均值 {N(s.MeanMs)}，P50/P95/P99 {N(s.P50Ms)}/{N(s.P95Ms)}/{N(s.P99Ms)}ms";}));
        return $"{r.Spec.Kind} · {r.State} · {r.Spec.Driver}\n报告 {r.Id}\n测试集 {r.Spec.DatasetId}\n{r.Device.Manufacturer} {r.Device.Model} · Android {r.Device.SystemVersion} / API {r.Device.ApiLevel}\nApp {r.Device.AppVersion} · {r.Device.RuntimeVersion} · Debug={r.Device.DebugBuild}\n构建指纹 {r.Device.BuildFingerprint}\n第 {r.Spec.Configuration?.Round}/{r.Spec.Configuration?.Rounds} 轮；请求读取并发 {r.Spec.Configuration?.RequestedConcurrency}，工作线程上限 {r.Spec.Configuration?.WorkerLimit}，实际读取峰值 {r.ActualReadPeak}，写入并发 {r.Spec.Configuration?.WriteConcurrency}\n处理耗时 {r.ElapsedMs/1000:F3}s；含恢复墙钟 {r.WallElapsedMs/1000:F3}s\n扫描 {r.Scanned}，筛除 {r.Filtered}，待处理 {r.Pending}，尝试 {r.Attempted}，成功 {r.Succeeded}，失败 {r.Failed}，取消 {r.Cancelled}，未开始 {r.NotStarted}\n已知体积 {r.KnownBytes/1048576d:F2}MiB，大小未知 {r.UnknownSizes}\n吞吐 {N(p.Throughput)} 张/s，有效成功吞吐 {N(p.EffectiveThroughput)} 张/s；成功率 {(p.SuccessRate.HasValue?p.SuccessRate.Value.ToString("P2"):"无数据")}\n单张均值 {N(l.MeanMs)}ms，P50/P95/P99 {N(l.P50Ms)}/{N(l.P95Ms)}/{N(l.P99Ms)}ms\nPSS / 托管采样峰值 {N(p.PeakPssBytes/1048576d)}/{N(p.PeakManagedBytes/1048576d)}MiB；间隔 {r.MemorySampleIntervalMs}ms（非瞬时绝对峰值）\n相册已验证 {p.Items.Count(i=>i.AlbumVerified==true)}，未验证 {p.Items.Count(i=>i.AlbumVerified==false)}；创建时间不支持不算修正失败\n轮间等待 {r.InterRoundWaitMs?.ToString("F1")??"无/未记录"}ms（不计入处理及恢复墙钟）\n恢复已验证 {r.Restored}，恢复失败 {r.RestoreFailed}\n异常 {r.ExceptionCount}；丢失样本 {r.DroppedSamples}；数据不完整 {r.Incomplete}\n未清理系统缓存。阶段为累计调用时间，嵌套/并行阶段不可相加视为总耗时。\n{stages}\n异常类别：{string.Join(", ",p.Errors.GroupBy(e=>e).Select(g=>$"{g.Key}={g.Count()}"))}";
    }
}
