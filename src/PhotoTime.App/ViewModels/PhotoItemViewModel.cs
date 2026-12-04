using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Globalization;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.DateRules;

namespace PhotoTime.App.ViewModels;

public sealed class PhotoItemViewModel : ViewModelBase
{
    private bool _isSelected;
    private ImageSource? _thumbnail;
    private readonly IPhotoSource _source;
    private string _metadataPreview = "原始 EXIF / 相册时间：尚未读取";
    public string MetadataPreview { get => _metadataPreview; private set => SetProperty(ref _metadataPreview, value); }
    public void SetMetadata(PhotoTime.Core.Metadata.PhotoMetadata metadata)
    {
        Metadata = metadata;
        File = File with { Size = metadata.FileSize ?? File.Size,
            Modified = metadata.FileModifiedMilliseconds is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : File.Modified };
        Notify(nameof(Original));
        static string Describe(PhotoTime.Core.Metadata.MetadataField field) => field.State == PhotoTime.Core.Metadata.ReadState.Available
            ? field.Value ?? "" : (field.State == PhotoTime.Core.Metadata.ReadState.Missing ? "未设置" : "不可读取") + "：" + field.Detail;
        MetadataPreview = "EXIF 原始拍摄时间：" + Describe(metadata.ExifOriginal) +
            "\nEXIF 时区偏移：" + Describe(metadata.ExifOffset) +
            "\nEXIF 亚秒：" + Describe(metadata.ExifSubsecond) +
            "\n文件修改时间：" + Describe(metadata.FileModified) +
            "\n相册拍摄时间：" + Describe(metadata.AlbumTaken) +
            "\nEXIF 写入能力：" + metadata.ExifWrite.Reason +
            "\n文件时间能力：" + metadata.FileTimeWrite.Reason +
            "\n相册日期能力：" + metadata.AlbumWrite.Reason;
    }
    public PhotoFile File { get; private set; }
    public DateTime? TargetValue { get; }
    public PhotoTime.Core.Metadata.PhotoMetadata? Metadata { get; private set; }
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
        DateRecognition result;
        using(PerformanceContext.Measure(PerfStage.DateParse)) result = parser.Parse(file.Name);
        CanSelect = result.Status == RecognitionStatus.Success;
        TargetValue = CanSelect ? result.Candidates[0].Value : null;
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
