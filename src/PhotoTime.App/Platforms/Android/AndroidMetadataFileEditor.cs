using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Globalization;
using AndroidX.ExifInterface.Media;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.Metadata;

namespace PhotoTime.App.Platforms.Android;

public sealed class AndroidMetadataFileEditor : IMetadataFileEditor
{
    public async Task EditOriginalTimeAsync(string stagingPath, DateTimeOffset target, CancellationToken cancellationToken)
    {
        using(PerformanceContext.Measure(PerfStage.ExifWrite))
            await JpegFileTimeEditor.PatchAsync(stagingPath, target, cancellationToken);
        using var timingVerify=PerformanceContext.Measure(PerfStage.ExifVerify);
        using var verify = new ExifInterface(stagingPath);
        if (verify.GetAttribute(ExifInterface.TagDatetimeOriginal!) != target.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture))
            throw new IOException("EXIF 写入后的原生回读验证失败。");
        var offset = verify.GetAttribute(ExifInterface.TagOffsetTimeOriginal!);
        if (offset is not null && offset != target.ToString("zzz", CultureInfo.InvariantCulture))
            throw new IOException("EXIF 时区回读验证失败。");
    }
}
