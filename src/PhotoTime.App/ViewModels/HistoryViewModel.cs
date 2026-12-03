using System.Collections.ObjectModel;
using System.Windows.Input;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;

namespace PhotoTime.App.ViewModels;

public sealed class HistoryItemViewModel(OperationRecord record, IBackupStore backups) : ViewModelBase
{
    private string _verification = "";
    public string Name => record.SourceName;
    public string Detail => record.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + " · " + StateText(record.State);
    public string Message => record.State == OperationState.BackingUp ? "上次任务可能中断，尚未确认备份完成；禁止作为可恢复成功记录。" : record.Message;
    public string Backup => record.Backup is { } b ? $"备份 {b.Length:N0} 字节 · SHA256 {b.Sha256}" : "无已登记的完整备份";
    public string Verification { get => _verification; private set => SetProperty(ref _verification, value); }
    public ICommand VerifyCommand => new Command(async () =>
    {
        if (record.Backup is not { } artifact) return;
        try
        {
            await using var stream = await backups.OpenVerifiedAsync(artifact, CancellationToken.None);
            Verification = "备份长度与 SHA-256 校验通过。";
        }
        catch (Exception error) { Verification = "备份不可用于恢复：" + error.Message; }
    }, () => record.Backup is not null);
    private static string StateText(OperationState state) => state switch
    {
        OperationState.BackedUp => "已备份", OperationState.BackingUp => "备份中/可能中断",
        OperationState.Cancelled => "已取消", _ => "失败"
    };
}

public sealed class HistoryViewModel(IOperationRepository repository, IBackupStore backups) : ViewModelBase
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
            foreach (var record in records) Items.Add(new(record, backups));
            Status = $"最近 {records.Count} 条记录。备份完成不代表已修改或已撤销。";
        }
        catch (Exception error) { Status = "读取历史失败：" + error.Message; }
        finally { _busy = false; }
    }
}
