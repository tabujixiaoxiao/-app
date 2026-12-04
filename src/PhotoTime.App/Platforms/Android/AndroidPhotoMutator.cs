using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Runtime.InteropServices;
using Android.Media;
using Android.Provider;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;
using Uri = Android.Net.Uri;
using Stream = System.IO.Stream;
using static PhotoTime.App.Platforms.Android.AndroidResources;

namespace PhotoTime.App.Platforms.Android;

public sealed class AndroidPhotoMutator : IPhotoMutator
{
    private static global::Android.Content.ContentResolver Resolver => global::Android.App.Application.Context.ContentResolver!;
    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public long Seconds; public long Nanoseconds; }
    [DllImport("libc", SetLastError = true)]
    private static extern int futimens(int fd, [In] Timespec[] times);

    public Task ReplaceContentAsync(string id, Stream content, CancellationToken cancellationToken) => PhotoTime.Application.Threading.PhotoWorkQueue.Run(async () =>
    {
        using var timing=PerformanceContext.Measure(PerfStage.SourceWrite);
        cancellationToken.ThrowIfCancellationRequested();
        using var uri = Uri.Parse(id)!;
        using var descriptor = Resolver.OpenFileDescriptor(uri, "rwt") ?? throw new IOException("无法打开资源写回。");
        try
        {
            // Close the stream before the provider descriptor so its on-close scanner sees final bytes.
            await using var output = OpenStream(descriptor, FileAccess.Write);
            await content.CopyToAsync(output, cancellationToken);
            await output.FlushAsync(cancellationToken);
            output.Flush(flushToDisk: true);
        }
        finally { descriptor.Close(); }
    }, cancellationToken);

    public Task<FieldResult> SetModifiedAsync(string id, DateTimeOffset target, CancellationToken cancellationToken) => PhotoTime.Application.Threading.PhotoWorkQueue.Run(() =>
    {
        using var timing=PerformanceContext.Measure(PerfStage.FileTime);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var descriptor = Resolver.OpenFileDescriptor(Uri.Parse(id)!, "rw") ?? throw new IOException("无法打开文件描述符。");
            try {
            // Both supported application ABIs are 64 bit, matching bionic's 64-bit timespec.
            var times = new[] { new Timespec { Nanoseconds = 1073741822 },
                new Timespec { Seconds = target.ToUnixTimeSeconds(), Nanoseconds = target.Millisecond * 1000000L } };
            if (futimens(descriptor.Fd, times) != 0)
                return new FieldResult("文件修改时间", FieldStatus.Unsupported, "系统拒绝设置修改时间，errno=" + Marshal.GetLastPInvokeError());
            using var fd = descriptor.FileDescriptor;
            using var stat = global::Android.Systems.Os.Fstat(fd);
            return stat?.StMtime == target.ToUnixTimeSeconds()
                ? new("文件修改时间", FieldStatus.Verified, "通过授权描述符设置，并以 fstat 按秒回读验证")
                : new("文件修改时间", FieldStatus.Unverified, "设置返回后，回读值与目标不一致");
            } finally { descriptor.Close(); }
        }
        catch (Java.Lang.SecurityException error) { PerformanceContext.Exception(error); return new FieldResult("文件修改时间", FieldStatus.NotAuthorized, error.Message ?? "系统拒绝授权"); }
        catch (Exception error) {
            PerformanceContext.Exception(error); return new FieldResult("文件修改时间", FieldStatus.Failed, error.Message); }
    }, cancellationToken);

    public async Task<FieldResult> RefreshAlbumAsync(string id, long? expectedTakenMs, long? expectedModifiedMs, CancellationToken cancellationToken)
    {
        using var timing=PerformanceContext.Measure(PerfStage.AlbumSync);
        ScanListener? listener = null;
        try
        {
            using var document = Uri.Parse(id)!;
            using var media = MediaStore.GetMediaUri(global::Android.App.Application.Context, document);
            if (media is null) return new("相册拍摄时间", FieldStatus.Unsupported, "此资源没有系统相册映射");
            string? path;
            using (var cursor = Own(Resolver.Query(media, new[] { "_data", "datetaken", "date_modified" }, null, null, null)))
            {
                if (cursor?.MoveToFirst() != true) return new("相册拍摄时间", FieldStatus.Unverified, "相册记录已不存在");
                path = cursor.IsNull(0) ? null : cursor.GetString(0);
                long? indexedTaken = cursor.IsNull(1) || cursor.GetLong(1) <= 0 ? null : cursor.GetLong(1);
                long? indexedModified = cursor.IsNull(2) ? null : cursor.GetLong(2) * 1000;
                if (indexedTaken == expectedTakenMs && (expectedModifiedMs is null || indexedModified / 1000 == expectedModifiedMs / 1000))
                    return new("相册拍摄时间", FieldStatus.Verified, "系统索引已自动更新，拍摄时间与修改时间已回读一致；具体相册排序由相册决定");
            }
            if (string.IsNullOrEmpty(path)) return new("相册拍摄时间", FieldStatus.Unsupported, "系统未返回本地扫描路径");
            // Path comes from the exact granted MediaStore row; it is only supplied to the system scanner.
            listener = new ScanListener();
            MediaScannerConnection.ScanFile(global::Android.App.Application.Context, new[] { path }, null, listener);
            await listener.Completion.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
            using var result = Own(Resolver.Query(media, new[] { "datetaken", "date_modified" }, null, null, null));
            if (result?.MoveToFirst() != true) return new("相册拍摄时间", FieldStatus.Unverified, "扫描后资源映射失效");
            long? taken = result.IsNull(0) || result.GetLong(0) <= 0 ? null : result.GetLong(0);
            long? modified = result.IsNull(1) ? null : result.GetLong(1) * 1000;
            var takenMatches = taken == expectedTakenMs;
            var modifiedMatches = expectedModifiedMs is null || modified / 1000 == expectedModifiedMs / 1000;
            return takenMatches && modifiedMatches
                ? new("相册拍摄时间", FieldStatus.Verified, "系统重新扫描后拍摄时间与文件修改时间索引已回读一致；具体相册排序由相册决定")
                : new("相册拍摄时间", FieldStatus.Unverified, $"系统已扫描，但索引未全部一致：拍摄时间={taken}，修改时间={modified}");
        }
        catch (Java.Lang.SecurityException error) { PerformanceContext.Exception(error); return new("相册拍摄时间", FieldStatus.NotAuthorized, error.Message ?? "系统拒绝授权"); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested) {
            PerformanceContext.Exception(error); return new("相册拍摄时间", FieldStatus.Unverified, error.Message); }
        finally
        {
            if (listener is { } pending)
            {
                if (pending.Completion.Task.IsCompleted) pending.Dispose();
                else _ = pending.Completion.Task.ContinueWith(_ => pending.Dispose(), PhotoTime.Application.Threading.PhotoWorkQueue.Scheduler);
            }
        }
    }

    private sealed class ScanListener : Java.Lang.Object, MediaScannerConnection.IOnScanCompletedListener
    {
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnScanCompleted(string? path, Uri? uri) => Completion.TrySetResult(uri is not null);
    }
}
