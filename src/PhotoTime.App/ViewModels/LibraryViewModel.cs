using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Diagnostics;
using System.Collections.ObjectModel;
using System.Windows.Input;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Planning;
using PhotoTime.App.Services;
using PhotoTime.Core.DateRules;
using PhotoTime.Core.History;

namespace PhotoTime.App.ViewModels;

public sealed class LibraryViewModel : ViewModelBase
{
    private readonly IPhotoSource _source;
    private readonly FilenameDateParser _parser;
    private readonly IPhotoInspector _inspector;
    private readonly PhotoTime.Application.Processing.PhotoBackupService _backupService;
    private readonly PhotoTime.Application.Processing.PhotoModificationService _modifications;
    private readonly IUserConfirmation _confirmation;
    private readonly PerformanceMonitor _monitor;
    private readonly TestActivity _activity;
    private Guid _workflow=Guid.NewGuid();
    private CancellationTokenSource? _scan;
    private bool _busy,_bulkSelection,_filtered;
    private int _selectedCount,_hiddenCount,_unknownCount;
    private string _status="选择本地文件夹，再读取原始时间并筛选。",_selection="已选 0 张",_folderName="尚未选择文件夹";
    public ObservableCollection<PhotoItemViewModel> Photos { get; }=new();
    // Detach the native list during work so per-item changes do not resize recycled Android cells.
    public IEnumerable<PhotoItemViewModel>? PhotoList=>Busy?null:Photos;
    public ObservableCollection<string> Errors { get; }=new();
    public bool Busy { get=>_busy; private set { if(SetProperty(ref _busy,value)){Notify(nameof(PhotoList));RefreshCommands();} } }
    public string Status { get=>_status;private set=>SetProperty(ref _status,value); }
    public string Selection { get=>_selection;private set=>SetProperty(ref _selection,value); }
    public string FolderName { get=>_folderName;private set=>SetProperty(ref _folderName,value); }
    public string FilterSummary=>_filtered ? $"仅显示差异超过 24 小时的 {Photos.Count} 张；已隐藏正确图片 {_hiddenCount} 张，无法比较 {_unknownCount} 张。" : "读取后只保留文件名时间与文件修改时间相差超过 24 小时的图片。";
    public string Timezone=>"目标日期按设备当前时区解释："+TimeZoneInfo.Local.DisplayName;
    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand PreviewCommand { get; }
    public ICommand BackupCommand { get; }
    public ICommand ChangeCommand { get; }

    private Command AsyncCommand(Func<Task> run,Func<bool> canRun)=>new(async ()=>
    {
        using var lease=_activity.Enter();
        if(lease is null){Status="压力测试正在运行，请等待测试及恢复完成。";return;}
        await _monitor.InitializeAsync();
        try { await run(); }
        catch(Exception error){AppDiagnostics.Write("command-error",error.ToString());_scan=null;Busy=false;Status="任务未完成："+error.Message;}
    },()=>
    {
        try{return canRun();}
        catch(Exception error){AppDiagnostics.Write("command-state-error",error.ToString());return false;}
    });

    public LibraryViewModel(IPhotoSource source,FilenameDateParser parser,IPhotoInspector inspector,
        PhotoTime.Application.Processing.PhotoBackupService backupService,
        PhotoTime.Application.Processing.PhotoModificationService modifications,IUserConfirmation confirmation,PerformanceMonitor monitor,TestActivity activity)
    {
        _source=source;_parser=parser;_inspector=inspector;_backupService=backupService;_modifications=modifications;_confirmation=confirmation;_monitor=monitor;_activity=activity;
        ChangeCommand=AsyncCommand(ChangeAsync,()=>!Busy&&_selectedCount>0&&Photos.Where(p=>p.IsSelected).All(p=>p.Metadata is not null));
        BackupCommand=AsyncCommand(BackupAsync,()=>!Busy&&_selectedCount>0);
        PreviewCommand=AsyncCommand(PreviewAsync,()=>!Busy&&Photos.Count>0);
        ScanCommand=AsyncCommand(ScanAsync,()=>!Busy);
        CancelCommand=new Command(()=>{_scan?.Cancel();Status="正在取消，当前已开始写回的图片将先完成或恢复…";},()=>Busy&&_scan is not null);
        SelectAllCommand=new Command(()=>SelectAll(true),()=>!Busy&&Photos.Count>0);
        ClearSelectionCommand=new Command(()=>SelectAll(false),()=>!Busy&&Photos.Count>0);
    }
    private void RefreshCommands()
    {
        foreach(var command in new[]{ScanCommand,CancelCommand,SelectAllCommand,ClearSelectionCommand,PreviewCommand,BackupCommand,ChangeCommand})
            (command as Command)?.ChangeCanExecute();
    }
    private void SelectAll(bool selected)
    {
        _bulkSelection=true;
        try {foreach(var photo in Photos)photo.IsSelected=selected;}
        finally {_bulkSelection=false;Recount();}
    }
    private void Recount()
    {
        _selectedCount=Photos.Count(p=>p.IsSelected);
        Selection=$"已选 {_selectedCount} 张 / 共 {Photos.Count} 张";
        Notify(nameof(FilterSummary));
        RefreshCommands();
    }
    private void OnSelectionChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(!_bulkSelection&&e.PropertyName==nameof(PhotoItemViewModel.IsSelected))Recount();
    }
    private void ReplacePhotos(IEnumerable<PhotoItemViewModel> items)
    {
        var snapshot=items.ToArray();
        foreach(var old in Photos)old.PropertyChanged-=OnSelectionChanged;
        Photos.Clear();
        foreach(var item in snapshot){item.PropertyChanged+=OnSelectionChanged;Photos.Add(item);}
        Recount();
    }
    private async Task ScanAsync()
    {
        if(Busy)return;
        Busy=true;
        PerformanceRun? capture=null;IDisposable? perfScope=null;
        try
        {
            var folder=await _source.PickFolderAsync();
            if(folder is null){Status="已取消选择。";return;}
            _workflow=Guid.NewGuid();capture=_monitor.Start(new(RunKind.Scan,_workflow));perfScope=PerformanceContext.Activate(capture);
            ReplacePhotos(Array.Empty<PhotoItemViewModel>());Errors.Clear();_filtered=false;_hiddenCount=_unknownCount=0;
            FolderName=folder.Name;
            using var ct=new CancellationTokenSource();_scan=ct;RefreshCommands();
            var progress=new Progress<ScanUpdate>(update=>
            {
                if(update.Photo is {} file)
                {
                    using var callbackScope=PerformanceContext.Activate(capture);
                    var item=new PhotoItemViewModel(file,_parser,_source);
                    item.PropertyChanged+=OnSelectionChanged;Photos.Add(item);
                    if(Photos.Count%16==0)Status=$"已发现 {Photos.Count} 张 JPG/JPEG…";
                }
                if(update.Error is {} error&&Errors.Count<100)Errors.Add(error);
            });
            var summary=await _source.ScanAsync(folder,progress,ct.Token);
            capture.ConfigureCounts(summary.Images,0,0,Photos.Sum(p=>p.File.Size??0),summary.Images-Photos.Count(p=>p.File.Size.HasValue));
            Status=$"扫描完成：{summary.Images} 张，{summary.Errors} 个目录错误。点击读取并筛选。";
        }
        catch(OperationCanceledException){capture?.Cancel();Status=$"扫描已取消，保留已发现的 {Photos.Count} 张。";}
        catch(Exception error){capture?.Fail(error);AppDiagnostics.Write("scan-error",error.ToString());Status="扫描未完成："+error.Message;}
        finally{perfScope?.Dispose();if(capture is not null)await capture.DisposeAsync();_scan=null;Recount();Busy=false;}
    }
    private async Task PreviewAsync()
    {
        if(Busy)return;
        var snapshot=Photos.ToArray();if(snapshot.Length==0)return;
        Busy=true;
        using var ct=new CancellationTokenSource();_scan=ct;RefreshCommands();
        PerformanceRun? capture=null;IDisposable? perfScope=null;
        try
        {
            capture=_monitor.Start(new(RunKind.Review,_workflow,Configuration:new(2)));perfScope=PerformanceContext.Activate(capture);
            var candidates=snapshot.Where(p=>p.TargetValue.HasValue).Select(p=>new PhotoReviewCandidate(p.File,p.TargetValue!.Value)).ToArray();
            capture.ConfigureCounts(snapshot.Length,0,candidates.Length,snapshot.Sum(p=>p.File.Size??0),snapshot.Count(p=>p.File.Size is null));
            var progress=new Progress<int>(done=>Status=$"读取与筛选 {done}/{candidates.Length}…");
            var results=await new PhotoReviewService(_inspector).ReviewAsync(candidates,TimeZoneInfo.Local,progress,ct.Token);
            var map=snapshot.ToDictionary(p=>p.File.Id);
            var kept=new List<PhotoItemViewModel>();
            _unknownCount=snapshot.Length-candidates.Length;_hiddenCount=0;
            foreach(var result in results)
            {
                if(result.Difference==TimeDifference.NeedsCorrection&&result.Metadata is {} metadata)
                {var item=map[result.Id];item.SetMetadata(metadata);kept.Add(item);}
                else if(result.Difference==TimeDifference.WithinOneDay)_hiddenCount++;
                else {_unknownCount++;if(Errors.Count<100)Errors.Add(map[result.Id].Name+"："+result.Error);}
            }
            capture.ConfigureCounts(snapshot.Length,_hiddenCount,candidates.Length,snapshot.Sum(p=>p.File.Size??0),snapshot.Count(p=>p.File.Size is null));
            _filtered=true;ReplacePhotos(kept);
            Status=$"筛选完成，待修正 {kept.Count} 张。差异不超过一天的图片已隐藏。";
            AppDiagnostics.Sample("review-complete",$"total={snapshot.Length}, kept={kept.Count}, hidden={_hiddenCount}, unknown={_unknownCount}");
        }
        catch(OperationCanceledException){capture?.Cancel();Status="读取已取消，未应用未完成的筛选结果。";}
        catch(Exception error){capture?.Fail(error);AppDiagnostics.Write("review-error",error.ToString());Status="读取未完成："+error.Message;}
        finally{perfScope?.Dispose();if(capture is not null)await capture.DisposeAsync();_scan=null;Busy=false;}
    }
    private async Task ChangeAsync()
    {
        if(Busy)return;
        var selected=Photos.Where(p=>p.IsSelected).ToArray();
        if(selected.Length==0||selected.Any(p=>p.Metadata is null))return;
        Busy=true;
        using var ct=new CancellationTokenSource();
        PerformanceRun? capture=null;IDisposable? perfScope=null;
        try
        {
            var zone=TimeZoneInfo.Local;
            var plans=selected.Select(p=>
            {
                var time=p.TargetValue??throw new InvalidOperationException("日期未识别");
                if(zone.IsAmbiguousTime(time)||zone.IsInvalidTime(time))throw new InvalidOperationException("目标时区存在歧义");
                return (Item:p,Target:new DateTimeOffset(time,zone.GetUtcOffset(time)));
            }).ToArray();
            var detail=string.Join("\n",plans.Take(5).Select(p=>p.Item.Name+" → "+p.Target.ToString("yyyy-MM-dd HH:mm:ss zzz")));
            if(!await _confirmation.ConfirmAsync("确认修改 "+plans.Length+" 张图片",detail+"\n\n将逐张备份、写回并验证。文件创建时间不支持，可从历史撤销。"))
            {Status="已取消修改，未写入。";return;}
            _scan=ct;RefreshCommands();
            capture=_monitor.Start(new(RunKind.Modify,_workflow));perfScope=PerformanceContext.Activate(capture);
            capture.ConfigureCounts(selected.Length,0,plans.Length,selected.Sum(p=>p.File.Size??0),selected.Count(p=>p.File.Size is null));
            AppDiagnostics.Sample("batch-start",$"count={plans.Length}");
            var done=0;var corrected=0;var failures=0;
            await using var backupBatch=await _modifications.BeginBackupBatchAsync(ct.Token);
            foreach(var plan in plans)
            {
                ct.Token.ThrowIfCancellationRequested();
                Status=$"正在处理 {done+1}/{plans.Length}：{plan.Item.Name}";
                using var itemScope=PerformanceContext.ForItem(done+1);var itemStart=Stopwatch.GetTimestamp();
                OperationRecord result;
                try { result=await PhotoTime.Application.Threading.PhotoWorkQueue.Run(()=>_modifications.ChangeAsync(plan.Item.File,plan.Target,ct.Token)); }
                catch(OperationCanceledException) { capture.Item(done+1,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,ItemOutcome.Cancelled);throw; }
                catch(Exception) { capture.Item(done+1,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,ItemOutcome.Failed);throw; }
                capture.Item(done+1,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,StressTestRunner.CoreOutcome(result),StressTestRunner.AlbumVerified(result));
                done++;
                if(result.State is OperationState.Partial or OperationState.Completed)
                {
                    if(result.Fields?.Any(f=>f.Name=="文件修改时间"&&f.Status==FieldStatus.Verified)==true)
                    {Photos.Remove(plan.Item);plan.Item.PropertyChanged-=OnSelectionChanged;_hiddenCount++;corrected++;}
                }
                else {failures++;if(Errors.Count<100)Errors.Add(plan.Item.Name+"："+result.Message);}
                if(done%10==0||done==plans.Length)AppDiagnostics.Sample("batch-progress",$"done={done}/{plans.Length}, failed={failures}");
            }
            _filtered=true;
            Status=$"已处理 {done} 张，时间已校验并隐藏 {corrected} 张，失败 {failures} 张。字段详情和撤销见历史。";
        }
        catch(OperationCanceledException){capture?.Cancel();Status="任务已取消；已开始写回的图片会完成或恢复，记录保留。";AppDiagnostics.Write("batch-cancel","cancelled");}
        catch(Exception error){capture?.Fail(error);AppDiagnostics.Write("batch-error",error.ToString());Status="修改任务未完成："+error.Message;}
        finally{perfScope?.Dispose();if(capture is not null)await capture.DisposeAsync();_scan=null;Recount();Busy=false;}
    }
    private async Task BackupAsync()
    {
        if(Busy)return;
        var selected=Photos.Where(p=>p.IsSelected).Select(p=>p.File).ToArray();if(selected.Length==0)return;
        Busy=true;using var ct=new CancellationTokenSource();_scan=ct;RefreshCommands();
        var succeeded=0;var failed=0;
        PerformanceRun? capture=null;IDisposable? perfScope=null;
        try
        {
            capture=_monitor.Start(new(RunKind.Backup,_workflow));perfScope=PerformanceContext.Activate(capture);
            capture.ConfigureCounts(selected.Length,0,selected.Length,selected.Sum(f=>f.Size??0),selected.Count(f=>f.Size is null));
            await using var backupBatch=await _backupService.BeginBatchAsync(ct.Token);
            foreach(var file in selected)
            {
                ct.Token.ThrowIfCancellationRequested();Status=$"备份 {succeeded+failed+1}/{selected.Length}：{file.Name}";
                using var itemScope=PerformanceContext.ForItem(succeeded+failed+1);var itemStart=Stopwatch.GetTimestamp();
                OperationRecord result;
                try { result=await PhotoTime.Application.Threading.PhotoWorkQueue.Run(()=>_backupService.BackupAsync(file,ct.Token)); }
                catch(OperationCanceledException) { capture.Item(succeeded+failed+1,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,ItemOutcome.Cancelled);throw; }
                catch(Exception) { capture.Item(succeeded+failed+1,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,ItemOutcome.Failed);throw; }
                capture.Item(succeeded+failed+1,Stopwatch.GetElapsedTime(itemStart).TotalMilliseconds,result.State==OperationState.BackedUp?ItemOutcome.Success:result.State==OperationState.Cancelled?ItemOutcome.Cancelled:ItemOutcome.Failed);
                if(result.State==OperationState.BackedUp)succeeded++;
                else if(result.State==OperationState.Cancelled)break;
                else {failed++;if(Errors.Count<100)Errors.Add(file.Name+"："+result.Message);}
            }
            Status=$"备份结束：成功 {succeeded}，失败 {failed}；原图未修改。";
        }
        catch(OperationCanceledException){capture?.Cancel();Status=$"备份已取消，已完成 {succeeded} 张。";}
        catch(Exception error){capture?.Fail(error);AppDiagnostics.Write("backup-error",error.ToString());Status="备份任务未完成："+error.Message;}
        finally{perfScope?.Dispose();if(capture is not null)await capture.DisposeAsync();_scan=null;Busy=false;}
    }
}
