using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PhotoTime.Core.Metadata;

/// <summary>Changes existing EXIF ASCII time values without reserializing TIFF or touching unknown tags.</summary>
public static class JpegExifTimePatcher
{
    public static byte[] Patch(byte[] original, DateTimeOffset target)
    {
        var bytes = original.ToArray();
        int tiff = -1, end = -1;
        if (bytes.Length < 4 || bytes[0] != 255 || bytes[1] != 216) throw new InvalidDataException("不是 JPEG。");
        for (var p = 2; p + 4 < bytes.Length;)
        {
            if (bytes[p] != 255) throw new InvalidDataException("JPEG 标记无效。");
            var marker = bytes[p + 1];
            if (marker is 0xda or 0xd9) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p + 2, 2));
            if (length < 2 || p + 2 + length > bytes.Length) throw new InvalidDataException("JPEG 段长度无效。");
            if (marker == 0xe1 && length >= 8 && bytes.AsSpan(p + 4, 6).SequenceEqual("Exif\0\0"u8))
            { tiff = p + 10; end = p + 2 + length; break; }
            p += length + 2;
        }
        if (tiff < 0) throw new NotSupportedException("没有现有 EXIF；需要新增标签，目前不能无损原位修改。");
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
        if (!primary.TryGetValue(0x8769, out var pointer) || U16(pointer + 2) != 4 || U32(pointer + 4) != 1)
            throw new NotSupportedException("没有有效的 EXIF 子目录。");
        var exif = Entries(Offset(U32(pointer + 8)));
        (int At,int Count) Ascii(int entry)
        {
            if (U16(entry + 2) != 2) throw new NotSupportedException("时间标签不是 ASCII。");
            var count = checked((int)U32(entry + 4));
            var at = count <= 4 ? entry + 8 : Offset(U32(entry + 8));
            Bounds(at,count);
            return (at,count);
        }
        if (!exif.TryGetValue(0x9003, out var timeEntry)) throw new NotSupportedException("缺少现有拍摄时间标签。");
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
