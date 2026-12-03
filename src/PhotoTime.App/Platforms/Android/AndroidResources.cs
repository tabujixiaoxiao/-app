using Android.Database;
using Android.OS;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PhotoTime.App.Platforms.Android;

/// <summary>Close native resources before releasing their Java peer wrappers.</summary>
internal static class AndroidResources
{
    [DllImport("libc", SetLastError = true)]
    private static extern int dup(int fd);

    // Keep SAF responsible for authorization and provider notifications, while bulk bytes
    // use .NET's native descriptor stream rather than copying every buffer through JNI.
    internal static FileStream OpenStream(ParcelFileDescriptor descriptor, FileAccess access)
    {
        var duplicate = dup(descriptor.Fd);
        if (duplicate < 0) throw new IOException("无法复制授权文件描述符，errno=" + Marshal.GetLastPInvokeError());
        var handle = new SafeFileHandle((nint)duplicate, ownsHandle: true);
        try { return new FileStream(handle, access, 131072, isAsync: false); }
        catch { handle.Dispose(); throw; }
    }

    internal static CursorLease? Own(ICursor? cursor) => cursor is null ? null : new(cursor);
    internal sealed class CursorLease(ICursor cursor) : IDisposable
    {
        public bool MoveToFirst() => cursor.MoveToFirst();
        public bool MoveToNext() => cursor.MoveToNext();
        public bool IsNull(int column) => cursor.IsNull(column);
        public long GetLong(int column) => cursor.GetLong(column);
        public string? GetString(int column) => cursor.GetString(column);
        public void Dispose() { try { cursor.Close(); } finally { cursor.Dispose(); } }
    }
}
