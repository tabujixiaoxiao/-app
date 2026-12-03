namespace PhotoTime.App.ViewModels;

public sealed class SettingsViewModel : ViewModelBase
{
    public string Title => "PhotoTime";
    public string Version => "版本 0.1.0 · 工程预览";
    public string Scope => "首版计划支持 Android 10 及以上系统的本地 JPG / JPEG 图片。";
    public string Privacy => "图片处理将在设备本地完成。";
    public string Availability => "日期规则、备份管理等设置将在对应功能完成后开放。";
}
