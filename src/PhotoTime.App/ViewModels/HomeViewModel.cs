namespace PhotoTime.App.ViewModels;

public sealed class HomeViewModel : ViewModelBase
{
    public string Title => "让照片回到正确的时间";
    public string Description => "从文件名识别日期，预览后再批量调整图片时间。";
    public string Status => "开发进度 · 工程初始化";
    public string Availability => "文件夹扫描将在后续阶段开放。当前版本不会读取或修改你的图片。";
}
