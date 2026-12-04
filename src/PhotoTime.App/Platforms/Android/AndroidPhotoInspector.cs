using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Globalization;
using Android.Content;
using Android.Provider;
using AndroidX.ExifInterface.Media;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.Metadata;
using Uri = Android.Net.Uri;
using static PhotoTime.App.Platforms.Android.AndroidResources;

namespace PhotoTime.App.Platforms.Android;

public sealed class AndroidPhotoInspector : IPhotoInspector
{
    private static ContentResolver Resolver => global::Android.App.Application.Context.ContentResolver!;
    private static MetadataField Missing(string message) => new(ReadState.Missing, null, message);
    private static MetadataField Unavailable(Exception error) => new(ReadState.Unavailable, null, error.Message);
    private static MetadataField Attribute(ExifInterface exif, string tag)
    {
        var text = exif.GetAttribute(tag);
        return string.IsNullOrWhiteSpace(text) ? Missing("未包含此标签") : new(ReadState.Available, text);
    }

    public Task<PhotoMetadata> InspectAsync(string id, CancellationToken cancellationToken) => ReadAsync(id, true, cancellationToken);
    public Task<PhotoMetadata> InspectFileTimeAsync(string id, CancellationToken cancellationToken) => ReadAsync(id, false, cancellationToken);
    private Task<PhotoMetadata> ReadAsync(string id, bool includeDetails, CancellationToken cancellationToken) => PhotoTime.Application.Threading.PhotoWorkQueue.Run(() =>
    {
        using var timing=PerformanceContext.Measure(PerfStage.MetadataRead);
        using var read=PerformanceContext.Current?.ReadExecution();
        using var uri = Uri.Parse(id)!;
        using var signal = new global::Android.OS.CancellationSignal();
        using var registration = cancellationToken.Register(signal.Cancel);
        var original = Missing("未读取");
        var offset = Missing("未读取");
        var subsecond = Missing("未读取");
        var modified = Missing("提供方未返回修改时间");
        var album = Missing("没有可关联的相册记录");
        string? mediaUri = null;
        long? albumMs = null, modifiedMs = null;
        long? fileSize = null;
        var write = new FieldCapability(WriteCapability.NotAuthorized, "尚未确认写权限");
        var albumWrite = new FieldCapability(WriteCapability.Unsupported, "未关联相册资源");
        if (includeDetails) try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timingExif=PerformanceContext.Measure(PerfStage.ExifRead);
            // Read-only: never open in rw merely to probe capabilities.
            using var descriptor = Resolver.OpenFileDescriptor(uri, "r") ?? throw new IOException("无法打开图片。");
            try {
            using var fd = descriptor.FileDescriptor;
            var signature = new byte[2];
            if (global::Android.Systems.Os.Pread(fd, signature, 0, 2, 0) != 2 || signature[0] != 0xff || signature[1] != 0xd8)
                throw new InvalidDataException("文件扩展名为 JPEG，但文件头不是 JPEG。");
            using var exif = new ExifInterface(fd);
            original = Attribute(exif, ExifInterface.TagDatetimeOriginal!);
            offset = Attribute(exif, ExifInterface.TagOffsetTimeOriginal!);
            subsecond = Attribute(exif, ExifInterface.TagSubsecTimeOriginal!);
            } finally { descriptor.Close(); }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            PerformanceContext.Exception(error);
            original = offset = subsecond = Unavailable(error);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var cursor = Own(Resolver.Query(uri, new[] { DocumentsContract.Document.ColumnLastModified,
                DocumentsContract.Document.ColumnFlags, DocumentsContract.Document.ColumnSize }, null, null, null, signal))
                ?? throw new IOException("无法读取文件属性。");
            if (!cursor.MoveToFirst()) throw new FileNotFoundException("图片已移动或删除。");
            fileSize = cursor.IsNull(2) ? null : cursor.GetLong(2);
            if (!cursor.IsNull(0) && cursor.GetLong(0) > 0)
            {
                modifiedMs = cursor.GetLong(0);
                modified = new(ReadState.Available, Format(DateTimeOffset.FromUnixTimeMilliseconds(cursor.GetLong(0))));
            }
            var supportsWrite = !cursor.IsNull(1) &&
                (cursor.GetLong(1) & (long)DocumentContractFlags.SupportsWrite) != 0;
            var permission = global::Android.App.Application.Context.CheckUriPermission(uri,
                global::Android.OS.Process.MyPid(), global::Android.OS.Process.MyUid(), global::Android.Content.ActivityFlags.GrantWriteUriPermission);
            write = permission != global::Android.Content.PM.Permission.Granted
                ? new(WriteCapability.NotAuthorized, "未获得此资源的写权限")
                : !supportsWrite ? new(WriteCapability.Unsupported, "文件提供方未声明支持写入")
                : new(WriteCapability.RequiresVerification, "提供方声明可写；仍需备份、写入及回读才能确认");
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            PerformanceContext.Exception(error);
            modified = Unavailable(error);
            write = new(WriteCapability.NotAuthorized, "无法确认文件能力：" + error.Message);
        }

        if (includeDetails) try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var media = MediaStore.GetMediaUri(global::Android.App.Application.Context, uri);
            if (media is not null)
            {
                mediaUri = media.ToString();
                using var cursor = Own(Resolver.Query(media, new[] { "datetaken" }, null, null, null, signal))
                    ?? throw new IOException("无法查询相册记录。");
                if (!cursor.MoveToFirst()) throw new FileNotFoundException("相册资源记录不存在。");
                album = !cursor.IsNull(0) && cursor.GetLong(0) > 0
                    ? new(ReadState.Available, Format(DateTimeOffset.FromUnixTimeMilliseconds(cursor.GetLong(0))))
                    : Missing("相册记录未包含拍摄时间");
                albumMs = !cursor.IsNull(0) && cursor.GetLong(0) > 0 ? cursor.GetLong(0) : null;
                albumWrite = new(WriteCapability.RequiresVerification, "已关联资源；仍可能需要系统写入确认，相册排序效果不作保证");
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            PerformanceContext.Exception(error);
            album = Unavailable(error);
            albumWrite = new(WriteCapability.NotAuthorized, "相册记录不可访问；不推测或按文件名关联");
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new PhotoMetadata(original, offset, subsecond, modified, album, mediaUri, write,
            new(WriteCapability.RequiresVerification, "修改时间可尝试通过授权描述符设置，须回读验证；创建时间不支持"), albumWrite, albumMs, modifiedMs, fileSize);
    }, cancellationToken);

    private static string Format(DateTimeOffset date) => date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
}
