using System.Globalization;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.DateRules;

namespace PhotoTime.App.ViewModels;

public sealed class PhotoItemViewModel : ViewModelBase
{
    private bool _isSelected;
    private ImageSource? _thumbnail;
    private readonly IPhotoSource _source;
    public PhotoFile File { get; }
    public string Name => File.Name;
    public string RelativePath => File.RelativePath;
    public string Original => File.Modified is { } date
        ? "文件修改时间：" + date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : "文件修改时间：提供方未返回";
    public string Target { get; }
    public bool CanSelect { get; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value && CanSelect); }
    public ImageSource Thumbnail => _thumbnail ??= ImageSource.FromStream(async ct =>
    {
        try { return await _source.OpenThumbnailAsync(File.Id, ct); }
        catch (Exception) { return Stream.Null; } // Text remains usable when a thumbnail cannot be loaded.
    });

    public PhotoItemViewModel(PhotoFile file, FilenameDateParser parser, IPhotoSource source)
    {
        File = file;
        _source = source;
        var result = parser.Parse(file.Name);
        CanSelect = result.Status == RecognitionStatus.Success;
        Target = result.Status switch
        {
            RecognitionStatus.Success => "目标：" + result.Candidates[0].Value!.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                (result.Candidates[0].Precision == DatePrecision.DateOnly ? "（补午夜）" : ""),
            RecognitionStatus.Ambiguous => "多个日期，待消歧",
            RecognitionStatus.Invalid => "日期或时间不合法",
            _ => "未识别到日期"
        };
    }
}
