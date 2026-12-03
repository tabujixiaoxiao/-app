using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PhotoTime.Core.Metadata;

/// <summary>Patches existing time values, or appends missing TIFF tags while retaining opaque metadata payloads.</summary>
public static class JpegExifTimePatcher
{
    public static byte[] Patch(byte[] original, DateTimeOffset target)
    {
        var bytes = original.ToArray();
        int tiff = -1, end = -1;
        var insertion = 2;
        var reachedImage = false;
        if (bytes.Length < 4 || bytes[0] != 255 || bytes[1] != 216) throw new InvalidDataException("不是 JPEG。");
        for (var p = 2; p + 4 < bytes.Length;)
        {
            if (bytes[p] != 255) throw new InvalidDataException("JPEG 标记无效。");
            var marker = bytes[p + 1];
            if (marker is 0xda or 0xd9) { reachedImage = true; break; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p + 2, 2));
            if (length < 2 || p + 2 + length > bytes.Length) throw new InvalidDataException("JPEG 段长度无效。");
            if (marker == 0xe1 && length >= 8 && bytes.AsSpan(p + 4, 6).SequenceEqual("Exif\0\0"u8))
            { tiff = p + 10; end = p + 2 + length; break; }
            p += length + 2;
            if (marker == 0xe0 && insertion == p - length - 2) insertion = p;
        }
        if (tiff < 0)
        {
            if (!reachedImage) throw new InvalidDataException("JPEG 头不完整，无法安全新增 EXIF。");
            return JpegExifTagAppender.WithoutExif(original,insertion,target);
        }
        void Bounds(int at, int count) { if (at < tiff || count < 0 || at > end - count) throw new InvalidDataException("EXIF 偏移越界。"); }
        Bounds(tiff, 8);
        bool little = bytes[tiff] == 'I' && bytes[tiff + 1] == 'I';
        if (!little && !(bytes[tiff] == 'M' && bytes[tiff + 1] == 'M')) throw new InvalidDataException("TIFF 字节序无效。");
        ushort U16(int at) { Bounds(at,2); return little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at,2)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at,2)); }
        uint U32(int at) { Bounds(at,4); return little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at,4)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at,4)); }
        int Offset(uint relative) => checked(tiff + (int)relative);
        if (U16(tiff + 2) != 42) throw new InvalidDataException("TIFF 标识无效。");
        Dictionary<ushort,int> Entries(int ifd)
        {
            var result = new Dictionary<ushort,int>();
            var count = U16(ifd);
            Bounds(ifd + 2, checked(count * 12));
            for (var i = 0; i < count; i++)
            {
                var entry = ifd + 2 + i * 12;
                var tag = U16(entry);
                if (!result.TryAdd(tag, entry) && tag is 0x9003 or 0x9291 or 0x9011 or 0x8769)
                    throw new InvalidDataException("时间标签重复，不能安全修改。");
            }
            return result;
        }
        var primary = Entries(Offset(U32(tiff + 4)));
        var hasExif = primary.TryGetValue(0x8769, out var pointer);
        if (hasExif && (U16(pointer + 2) != 4 || U32(pointer + 4) != 1))
            throw new InvalidDataException("EXIF 子目录指针无效。");
        var exif = hasExif ? Entries(Offset(U32(pointer + 8))) : new Dictionary<ushort,int>();
        // Reject aliased/malformed TIFF layouts: a time value must not share bytes with
        // another tag, a directory table, a thumbnail, GPS or vendor data.
        var tables = new List<(int At, int Count)>();
        var payloads = new List<(int Entry, int At, int Count)>();
        var pending = new Queue<int>();
        var visited = new HashSet<int>();
        pending.Enqueue(Offset(U32(tiff + 4)));
        while (pending.TryDequeue(out var directory))
        {
            if (!visited.Add(directory)) continue;
            if (visited.Count > 128) throw new InvalidDataException("TIFF 目录过多。");
            var count = U16(directory);
            var tableLength = checked(2 + count * 12 + 4);
            Bounds(directory, tableLength);
            tables.Add((directory, tableLength));
            int? thumbnailAt = null, thumbnailLength = null;
            for (var i = 0; i < count; i++)
            {
                var entry = directory + 2 + i * 12;
                var tag = U16(entry);
                var type = U16(entry + 2);
                var unit = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => throw new NotSupportedException("TIFF 字段类型不支持安全原位修改。") };
                var size = checked((int)U32(entry + 4) * unit);
                var dataAt = size <= 4 ? entry + 8 : Offset(U32(entry + 8));
                Bounds(dataAt, size);
                payloads.Add((entry, dataAt, size));
                if (tag is 0x8769 or 0x8825 or 0xa005 or 0x014a)
                {
                    if (unit != 4 || size > 256) throw new InvalidDataException("TIFF 子目录指针无效。");
                    for (var n = 0; n < size; n += 4)
                        if (U32(dataAt + n) is var relative && relative != 0) pending.Enqueue(Offset(relative));
                }
                if (tag == 0x0201) thumbnailAt = Offset(U32(dataAt));
                if (tag == 0x0202) thumbnailLength = checked((int)U32(dataAt));
            }
            if (thumbnailAt is { } thumb && thumbnailLength is { } length)
            { Bounds(thumb, length); payloads.Add((-1, thumb, length)); }
            var next = U32(directory + tableLength - 4);
            if (next != 0) pending.Enqueue(Offset(next));
        }
        static bool Overlap(int a, int ac, int b, int bc) => ac > 0 && bc > 0 && a < (long)b + bc && b < (long)a + ac;
        void Isolated(int entry, int at, int count)
        {
            if (Overlap(at, count, tiff, 8)) throw new InvalidDataException("时间数据与 TIFF 头重叠。");
            foreach (var table in tables)
                if (Overlap(at, count, table.At, table.Count) && !(at >= entry + 8 && at + count <= entry + 12))
                    throw new InvalidDataException("时间数据与目录表重叠。");
            foreach (var data in payloads)
                if (data.Entry != entry && Overlap(at, count, data.At, data.Count))
                    throw new InvalidDataException("时间数据与其他元数据重叠。");
        }
        (int At,int Count) Ascii(int entry)
        {
            if (U16(entry + 2) != 2) throw new NotSupportedException("时间标签不是 ASCII。");
            var count = checked((int)U32(entry + 4));
            var at = count <= 4 ? entry + 8 : Offset(U32(entry + 8));
            Bounds(at,count);
            Isolated(entry, at, count);
            return (at,count);
        }
        if (!exif.TryGetValue(0x9003, out var timeEntry))
            return JpegExifTagAppender.WithExistingExif(original,tiff,end,Offset(U32(tiff + 4)) - tiff,
                hasExif ? Offset(U32(pointer + 8)) - tiff : null,hasExif ? pointer - tiff : null,target);
        var time = Ascii(timeEntry);
        if (time.Count != 20) throw new NotSupportedException("拍摄时间标签长度异常。");
        Encoding.ASCII.GetBytes(target.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)).CopyTo(bytes,time.At);
        bytes[time.At + 19] = 0;
        if (exif.TryGetValue(0x9291,out var subEntry))
        {
            var sub = Ascii(subEntry);
            if (sub.Count < 1 || sub.Count > 16) throw new NotSupportedException("亚秒标签长度异常。");
            bytes.AsSpan(sub.At,sub.Count - 1).Fill((byte)'0');
            bytes[sub.At + sub.Count - 1] = 0;
        }
        if (exif.TryGetValue(0x9011,out var offsetEntry))
        {
            var offset = Ascii(offsetEntry);
            if (offset.Count != 7) throw new NotSupportedException("时区偏移标签长度异常。");
            Encoding.ASCII.GetBytes(target.ToString("zzz",CultureInfo.InvariantCulture)).CopyTo(bytes,offset.At);
            bytes[offset.At + 6] = 0;
        }
        // Missing offset/subsecond tags remain missing, so no TIFF offsets or unknown data need relocation.
        return bytes;
    }
}
