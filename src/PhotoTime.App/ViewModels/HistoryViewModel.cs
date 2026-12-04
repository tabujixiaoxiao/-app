using PhotoTime.Application.Performance;
using System.Collections.ObjectModel;
using System.Windows.Input;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Processing;
using PhotoTime.App.Services;
using PhotoTime.Core.History;

namespace PhotoTime.App.ViewModels;

public sealed class HistoryItemViewModel : ViewModelBase
{
    private OperationRecord _record;
    private readonly IBackupStore _backups;
    private readonly PhotoModificationService _modifications;
    private readonly IUserConfirmation _confirmation;
    private readonly TestActivity _activity;
    private bool _busy;
    private string _verification = "";
    public string Name => _record.SourceName;
    public string Detail => _record.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " · " + StateText(_record.State);
    public string Message => _record.State is OperationState.BackingUp or OperationState.Writing or OperationState.Restoring or OperationState.RollingBack
        ? "上次任务可能中断，不能认定完成，需恢复检查。" : _record.Message;
    public string Fields => string.Join("\n", (_record.Fields ?? Array.Empty<FieldResult>()).Select(f => f.Name + "：" + StatusText(f.Status) + " · " + f.Message));
    public string Backup => _record.Backup is { } b ? $"备份 {b.Length:N0} 字节 · SHA256 {b.Sha256}" : "无已登记的完整备份";
    public string Verification { get => _verification; private set => SetProperty(ref _verification, value); }
    public ICommand VerifyCommand { get; }
    public ICommand UndoCommand { get; }

    public HistoryItemViewModel(OperationRecord record, IBackupStore backups, PhotoModificationService modifications, IUserConfirmation confirmation,TestActivity activity)
    {
        _record = record; _backups = backups; _modifications = modifications; _confirmation = confirmation;_activity=activity;
        VerifyCommand = new Command(async () => await VerifyAsync(), () => !_busy && _record.Backup is not null);
        UndoCommand = new Command(async () => await UndoAsync(), () => !_busy && _record.State is OperationState.Completed or OperationState.Partial);
    }

    private void Busy(bool value)
    {
        _busy = value;
        ((Command)VerifyCommand).ChangeCanExecute();
        ((Command)UndoCommand).ChangeCanExecute();
    }

    private async Task VerifyAsync()
    {
        if (_busy || _record.Backup is not { } artifact) return;
        using var lease=_activity.Enter();if(lease is null){Verification="压力测试进行中，请等待恢复完成。";return;}
        Busy(true);
        try
        {
            await using var stream = await _backups.OpenVerifiedAsync(artifact, CancellationToken.None);
            Verification = "备份长度与 SHA-256 校验通过。";
        }
        catch (Exception error) { Verification = "备份不可用于恢复：" + error.Message; }
        finally { Busy(false); }
    }

    private async Task UndoAsync()
    {
        if (_busy) return;
        using var lease=_activity.Enter();if(lease is null){Verification="压力测试进行中，请等待恢复完成。";return;}
        Busy(true);
        try
        {
            if (!await _confirmation.ConfirmAsync("确认撤销", Name + "\n将恢复备份中的原始字节和可恢复的时间；当前图片若被其他操作改变，会拒绝覆盖。")) return;
            _record = await _modifications.UndoAsync(_record.Id, CancellationToken.None);
            foreach (var property in new[] { nameof(Detail), nameof(Message), nameof(Fields) }) Notify(property);
            Verification = _record.Message;
        }
        catch (Exception error) { Verification = "撤销未完成：" + error.Message; }
        finally { Busy(false); }
    }

    public static string StatusText(FieldStatus status) => status switch
    {
        FieldStatus.Verified => "已验证", FieldStatus.Unsupported => "不支持", FieldStatus.NotAuthorized => "未授权",
        FieldStatus.Unverified => "未验证一致", _ => "失败"
    };
    private static string StateText(OperationState state) => state switch
    {
        OperationState.BackedUp => "已备份", OperationState.BackingUp => "备份中/可能中断",
        OperationState.Cancelled => "已取消", OperationState.Completed => "已完成", OperationState.Partial => "部分完成",
        OperationState.Restored => "已撤销", OperationState.RestoredPartial => "字节已撤销/时间部分完成",
        OperationState.RolledBack => "修改失败/字节已恢复", OperationState.Conflict => "资源冲突",
        OperationState.RecoveryRequired => "需要恢复处理", OperationState.Writing => "写回中/可能中断",
        OperationState.Restoring => "撤销中/可能中断", OperationState.RollingBack => "恢复中/可能中断", _ => "失败"
    };
}

public sealed class HistoryViewModel(IOperationRepository repository, IBackupStore backups,
    PhotoModificationService modifications, IUserConfirmation confirmation,TestActivity activity) : ViewModelBase
{
    private bool _busy;
    private string _status = "尚未加载记录";
    public ObservableCollection<HistoryItemViewModel> Items { get; } = new();
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public ICommand RefreshCommand => new Command(async () => await LoadAsync());
    public async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var records = await repository.ListAsync();
            Items.Clear();
            foreach (var record in records) Items.Add(new(record, backups, modifications, confirmation,activity));
            Status = $"最近 {records.Count} 条记录。字段分别验证；备份完成不代表已修改。";
        }
        catch (Exception error) { Status = "读取历史失败：" + error.Message; }
        finally { _busy = false; }
    }
}
