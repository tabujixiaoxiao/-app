using System.Globalization;
using System.Windows.Input;
using PhotoTime.Core.DateRules;

namespace PhotoTime.App.ViewModels;

public sealed class HomeViewModel : ViewModelBase
{
    private readonly FilenameDateParser _parser;
    private string _filename = "IMG_20260612_143025.jpg";
    private string _result = "输入文件名，查看识别日期。";
    public string Title => "让照片回到正确的时间";
    public string Description => "先试试从文件名识别日期。";
    public string Status => "开发进度 · 图片扫描与预览";
    public string Availability => "打开“图片”标签可选择文件夹，扫描 JPG/JPEG 并多选预览。请先读取时间预览，确认后可备份并修改。";
    public string Filename
    {
        get => _filename;
        set
        {
            if (SetProperty(ref _filename, value))
                Result = "文件名已更改，请重新识别。";
        }
    }
    public string Result { get => _result; private set => SetProperty(ref _result, value); }
    public ICommand RecognizeCommand { get; }

    public HomeViewModel(FilenameDateParser parser)
    {
        _parser = parser;
        RecognizeCommand = new Command(Recognize);
    }

    private void Recognize()
    {
        var result = _parser.Parse(Filename);
        Result = result.Status switch
        {
            RecognitionStatus.Success => Describe(result.Candidates[0]),
            RecognitionStatus.Invalid => "日期或时间不合法，请检查月份、天数及时间范围。",
            RecognitionStatus.Ambiguous => "发现多个日期，不能自动确定目标时间：\n" +
                string.Join("\n", result.Candidates.Select(c => c.RawText + (c.Value.HasValue ? "" : "（不合法）"))) +
                "\n请使用只含一个日期的文件名进行测试。后续支持规则选择。",
            RecognitionStatus.InputTooLong => "输入过长，请输入不超过 4096 个字符的文件名。",
            _ => "未识别到日期。可试：IMG_20260612.jpg 或 2026-06-12.jpg。"
        };
    }

    private static string Describe(DateCandidate candidate) =>
        "目标时间：" + candidate.Value!.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
        (candidate.Precision == DatePrecision.DateOnly ? "\n仅识别到日期，时分秒默认补 00:00:00。" : "\n已识别到秒。") +
        "\n文件名未提供时区；这里展示的是本地日期时间，尚未转换为具体时间点。";
}
