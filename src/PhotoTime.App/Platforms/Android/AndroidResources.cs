using Android.Database;

namespace PhotoTime.App.Platforms.Android;

/// <summary>Close native resources before releasing their Java peer wrappers.</summary>
internal static class AndroidResources
{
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
