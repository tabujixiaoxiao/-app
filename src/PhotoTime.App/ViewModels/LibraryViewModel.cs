using System.Collections.ObjectModel;
using System.Windows.Input;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.DateRules;

namespace PhotoTime.App.ViewModels;

public sealed class LibraryViewModel : ViewModelBase
{
    private readonly IPhotoSource _source;
    private readonly FilenameDateParser _parser;
    private readonly IPhotoInspector _inspector;
    private readonly PhotoTime.Application.Processing.PhotoBackupService _backupService;
    private CancellationTokenSource? _scan;
    private bool _busy;
    private string _status = "选择一个文件夹，递归扫描本地 JPG/JPEG。";
    private string _selection = "已选 0 张";
    private string _folderName = "尚未选择文件夹";
    private int _selectedCount;
    public ObservableCollection<PhotoItemViewModel> Photos { get; } = new();
    public ObservableCollection<string> Errors { get; } = new();
    public bool Busy { get => _busy; private set { if (SetProperty(ref _busy, value)) RefreshCommands(); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Selection { get => _selection; private set => SetProperty(ref _selection, value); }
    public string FolderName { get => _folderName; private set => SetProperty(ref _folderName, value); }
    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand PreviewCommand { get; }
    public ICommand BackupCommand { get; }

    public LibraryViewModel(IPhotoSource source, FilenameDateParser parser, IPhotoInspector inspector,
        PhotoTime.Application.Processing.PhotoBackupService backupService)
    {
        _source = source;
        _parser = parser;
        _inspector = inspector;
        _backupService = backupService;
        BackupCommand = new Command(async () => await BackupAsync(), () => !Busy && _selectedCount > 0);
        PreviewCommand = new Command(async () => await PreviewAsync(), () => !Busy && _selectedCount > 0);
        ScanCommand = new Command(async () => await ScanAsync(), () => !Busy);
        CancelCommand = new Command(() => { _scan?.Cancel(); Status = "正在取消，等待文件提供方结束当前查询…"; }, () => Busy && _scan is not null);
        SelectAllCommand = new Command(() => { foreach (var photo in Photos) photo.IsSelected = true; }, () => !Busy && Photos.Count > 0);
        ClearSelectionCommand = new Command(() => { foreach (var photo in Photos) photo.IsSelected = false; }, () => !Busy && Photos.Count > 0);
    }

    private void RefreshCommands()
    {
        foreach (var command in new[] { ScanCommand, CancelCommand, SelectAllCommand, ClearSelectionCommand, PreviewCommand, BackupCommand })
            (command as Command)?.ChangeCanExecute();
    }

    private async Task BackupAsync()
    {
        if (Busy) return;
        var selected = Photos.Where(p => p.IsSelected).Select(p => p.File).ToArray();
        if (selected.Length == 0) return;
        Busy = true;
        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        RefreshCommands();
        var succeeded = 0;
        var failed = 0;
        try
        {
            for (var i = 0; i < selected.Length; i++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                Status = $"备份 {i + 1}/{selected.Length}：{selected[i].Name}";
                var result = await _backupService.BackupAsync(selected[i], cancellation.Token);
                if (result.State == PhotoTime.Core.History.OperationState.BackedUp) succeeded++;
                else if (result.State == PhotoTime.Core.History.OperationState.Cancelled) break;
                else
                {
                    failed++;
                    if (Errors.Count < 100) Errors.Add(result.SourceName + "：" + result.Message);
                }
            }
            Status = $"备份{(cancellation.IsCancellationRequested ? "已取消" : "结束")}：成功 {succeeded}，失败 {failed}。原图未修改，详见操作记录。";
        }
        catch (OperationCanceledException) { Status = $"备份已取消，已完成 {succeeded} 张；原图未修改。"; }
        catch (Exception error) { Status = "备份任务未完成：" + error.Message; }
        finally { _scan = null; Busy = false; }
    }

    private async Task PreviewAsync()
    {
        if (Busy) return;
        var selected = Photos.Where(p => p.IsSelected).ToArray();
        if (selected.Length == 0) return;
        Busy = true;
        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        RefreshCommands();
        try
        {
            var items = selected.ToDictionary(p => p.File.Id);
            var completed = 0;
            var failed = 0;
            var previews = new PhotoTime.Application.Planning.PhotoPreviewService(_inspector);
            await foreach (var result in previews.InspectAsync(items.Keys, cancellation.Token))
            {
                completed++;
                if (result.Metadata is { } metadata) items[result.Id].SetMetadata(metadata);
                else
                {
                    failed++;
                    if (Errors.Count < 100) Errors.Add(items[result.Id].Name + "：" + result.Error);
                }
                Status = $"原始时间读取 {completed}/{selected.Length}，读取失败 {failed} 张。";
            }
            Status = $"预览读取结束：{completed} 张，整项失败 {failed} 张。字段不可用原因见各图片。";
        }
        catch (OperationCanceledException) { Status = "已取消读取，已读取的预览保留。"; }
        catch (Exception error) { Status = "读取未完成：" + error.Message; }
        finally { _scan = null; Busy = false; }
    }

    private async Task ScanAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var folder = await _source.PickFolderAsync();
            if (folder is null) { Status = "已取消选择文件夹。"; return; }
            foreach (var old in Photos) old.PropertyChanged -= OnSelectionChanged;
            Photos.Clear();
            Errors.Clear();
            _selectedCount = 0;
            UpdateSelection();
            FolderName = folder.Name;
            using var cancellation = new CancellationTokenSource();
            _scan = cancellation;
            RefreshCommands();
            Status = "正在扫描…";
            var progress = new Progress<ScanUpdate>(update =>
            {
                if (update.Photo is { } file)
                {
                    var item = new PhotoItemViewModel(file, _parser, _source);
                    item.PropertyChanged += OnSelectionChanged;
                    Photos.Add(item);
                    UpdateSelection();
                    Status = $"已发现 {Photos.Count} 张 JPG/JPEG，扫描仍在进行…";
                }
                if (update.Error is { } error)
                {
                    if (Errors.Count < 100) Errors.Add(error);
                }
            });
            var summary = await _source.ScanAsync(folder, progress, cancellation.Token);
            Status = $"扫描完成：{summary.Images} 张图片，{summary.Errors} 个目录错误。";
        }
        catch (OperationCanceledException) { Status = $"扫描已取消，保留已发现的 {Photos.Count} 张图片。"; }
        catch (Exception error) { Status = "扫描未完成：" + error.Message; }
        finally { _scan = null; Busy = false; }
    }

    private void OnSelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PhotoItemViewModel.IsSelected) && sender is PhotoItemViewModel item)
        {
            _selectedCount += item.IsSelected ? 1 : -1;
            UpdateSelection();
        }
    }
    private void UpdateSelection()
    {
        Selection = $"已选 {_selectedCount} 张 / 共 {Photos.Count} 张";
        (PreviewCommand as Command)?.ChangeCanExecute();
        (BackupCommand as Command)?.ChangeCanExecute();
    }
}
