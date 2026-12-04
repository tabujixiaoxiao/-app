using System.Globalization;
using System.Windows.Input;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;

namespace PhotoTime.App.ViewModels;

public sealed class SettingsViewModel(IOperationRepository repository) : ViewModelBase
{
    private string _limit = "1024";
    private string _status = "";
    private bool _busy;
    public string Title => "PhotoTime";
    public string Version => $"版本 {AppInfo.VersionString} · 开发测试";
    public string Scope => "Android 10+ · 本地 JPG / JPEG";
    public string Privacy => "图片与备份保存在设备本地。卸载应用会删除私有备份，请保留原始图片。";
    public string Availability => "修改前自动备份；EXIF、文件修改时间及相册索引分别验证。可从历史撤销。";
    public string BackupLimit { get => _limit; set => SetProperty(ref _limit, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public ICommand SaveCommand => new Command(async () => await SaveAsync());
    public ICommand DeveloperCommand => new Command(async () =>
    {
        try
        {
            var page=IPlatformApplication.Current!.Services.GetRequiredService<PhotoTime.App.Views.DeveloperPage>();
            await Shell.Current.Navigation.PushAsync(page);
        }
        catch { Status="开发者工具暂时无法打开。"; }
    });
    public ICommand ExportDiagnosticsCommand => new Command(async () =>
    {
        if (_busy) return;
        _busy=true;
        try
        {
            var path=PhotoTime.App.Services.AppDiagnostics.Export();
            await Share.Default.RequestAsync(new ShareFileRequest("PhotoTime 诊断日志",new ShareFile(path)));
        }
        catch(Exception error) { Status="导出诊断失败："+error.Message; }
        finally { _busy=false; }
    });
    public async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try { BackupLimit = (await repository.LoadSettingsAsync()).BackupLimitMb.ToString(CultureInfo.InvariantCulture); }
        catch (Exception error) { Status = "读取配置失败：" + error.Message; }
        finally { _busy = false; }
    }
    private async Task SaveAsync()
    {
        if (_busy) return;
        if (!int.TryParse(BackupLimit, out var limit) || limit is < 64 or > 65536)
        { Status = "请输入 64～65536 之间的整数，单位 MiB。"; return; }
        _busy = true;
        try { await repository.SaveSettingsAsync(new AppSettings(limit)); Status = "已保存到本地 SQLite。降低配额不会删除已有备份。"; }
        catch (Exception error) { Status = "保存失败：" + error.Message; }
        finally { _busy = false; }
    }
}
