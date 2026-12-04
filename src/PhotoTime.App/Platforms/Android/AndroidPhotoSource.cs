using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using Android.Content;
using Android.Graphics;
using Android.Provider;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core;
using Uri = Android.Net.Uri;
using static PhotoTime.App.Platforms.Android.AndroidResources;

namespace PhotoTime.App.Platforms.Android;

public sealed class AndroidPhotoSource : IPhotoSource
{
    private static readonly SemaphoreSlim ThumbnailSlots = new(2);
    private static ContentResolver Resolver => global::Android.App.Application.Context.ContentResolver!;

    public async Task<PhotoFolder?> PickFolderAsync()
    {
        var activity = Platform.CurrentActivity as MainActivity ??
            throw new InvalidOperationException("当前没有可用的 Android 页面。");
        var data = await activity.SelectFolderAsync();
        if (data?.Data is not { } uri) return null;
        if (uri.Authority != "com.android.externalstorage.documents")
            throw new NotSupportedException("当前只支持设备本地存储或 SD 卡，请选择本地目录。");
        var flags = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        if ((flags & ActivityFlags.GrantReadUriPermission) == 0)
            throw new UnauthorizedAccessException("未获得文件夹读取权限。");
        // Providers can decline persistent access. Do not pretend it will survive a restart.
        Resolver.TakePersistableUriPermission(uri, flags);
        var id = DocumentsContract.GetTreeDocumentId(uri)!;
        using var document = DocumentsContract.BuildDocumentUriUsingTree(uri, id)!;
        using var cursor = Own(Resolver.Query(document, new[] { DocumentsContract.Document.ColumnDisplayName }, null, null, null));
        var name = cursor?.MoveToFirst() == true ? cursor.GetString(0) : null;
        return new(uri.ToString()!, name ?? "已选文件夹");
    }

    public Task<ScanSummary> ScanAsync(PhotoFolder folder, IProgress<ScanUpdate> progress, CancellationToken cancellationToken) =>
        PhotoTime.Application.Threading.PhotoWorkQueue.Run(() =>
        {
            using var timing=PerformanceContext.Measure(PerfStage.Scan);
            using var tree = Uri.Parse(folder.Id)!;
            var pending = new Stack<(string Id, string Path)>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push((DocumentsContract.GetTreeDocumentId(tree)!, ""));
            var images = 0;
            var errors = 0;
            while (pending.TryPop(out var directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!visited.Add(directory.Id)) continue;
                try
                {
                    using var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, directory.Id)!;
                    using var signal = new global::Android.OS.CancellationSignal();
                    using var registration = cancellationToken.Register(signal.Cancel);
                    using var cursor = Own(Resolver.Query(children, new[] {
                        DocumentsContract.Document.ColumnDocumentId,
                        DocumentsContract.Document.ColumnDisplayName,
                        DocumentsContract.Document.ColumnMimeType,
                        DocumentsContract.Document.ColumnSize,
                        DocumentsContract.Document.ColumnLastModified
                    }, null, null, null, signal)) ?? throw new IOException("无法读取目录。");
                    while (cursor.MoveToNext())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var id = cursor.GetString(0)!;
                        var name = cursor.GetString(1) ?? "未命名";
                        var path = string.IsNullOrEmpty(directory.Path) ? name : directory.Path + "/" + name;
                        if (cursor.GetString(2) == DocumentsContract.Document.MimeTypeDir)
                        {
                            pending.Push((id, path));
                            continue;
                        }
                        if (!PhotoFormats.IsSupportedJpeg(name)) continue;
                        using var uri = DocumentsContract.BuildDocumentUriUsingTree(tree, id)!;
                        long? size = cursor.IsNull(3) ? null : cursor.GetLong(3);
                        long modified = cursor.IsNull(4) ? 0 : cursor.GetLong(4);
                        DateTimeOffset? time = modified > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(modified) : null;
                        progress.Report(new(new(uri.ToString()!, name, path, size, time), null));
                        images++;
                    }
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                catch (Exception error)
                {
                    errors++;
                    progress.Report(new(null, (directory.Path.Length == 0 ? folder.Name : directory.Path) + "：" + error.Message));
                }
            }
            return new ScanSummary(images, errors);
        }, cancellationToken);

    public async Task<Stream> OpenThumbnailAsync(string id, CancellationToken cancellationToken)
    {
        await ThumbnailSlots.WaitAsync(cancellationToken);
        try { return await PhotoTime.Application.Threading.PhotoWorkQueue.Run<Stream>(() =>
    {
        using var signal = new global::Android.OS.CancellationSignal();
        using var registration = cancellationToken.Register(signal.Cancel);
        using var bitmap = Resolver.LoadThumbnail(Uri.Parse(id)!, new global::Android.Util.Size(160, 160), signal)
            ?? throw new IOException("缩略图不可用。");
        var stream = new MemoryStream();
        bitmap.Compress(Bitmap.CompressFormat.Jpeg!, 80, stream);
        bitmap.Recycle();
        stream.Position = 0;
        return stream;
    }, cancellationToken); }
        finally { ThumbnailSlots.Release(); }
    }

    public Task<Stream> OpenOriginalAsync(string id, CancellationToken cancellationToken) => PhotoTime.Application.Threading.PhotoWorkQueue.Run<Stream>(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var uri = Uri.Parse(id)!;
        using var descriptor = Resolver.OpenFileDescriptor(uri, "r") ?? throw new IOException("无法打开原始图片。");
        try { return OpenStream(descriptor, FileAccess.Read); }
        finally { descriptor.Close(); }
    }, cancellationToken);
}
