using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PhotoTime.Core.Metadata;

/// <summary>Adds TIFF directories at the end of APP1, keeping existing payload offsets and opaque vendor bytes intact.</summary>
internal static class JpegExifTagAppender
{
    internal static byte[] WithExistingExif(byte[] jpeg, int tiffStart, int segmentEnd, int primaryIfd, int? exifIfd,
        int? exifPointerEntry, DateTimeOffset target)
    {
        var originalTiff = jpeg.AsSpan(tiffStart, segmentEnd - tiffStart).ToArray();
        var little = originalTiff[0] == (byte)'I';
        using var data = new MemoryStream();
        data.Write(originalTiff);
        ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(originalTiff.AsSpan(at, 2)) : BinaryPrimitives.ReadUInt16BigEndian(originalTiff.AsSpan(at, 2));
        uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(originalTiff.AsSpan(at, 4)) : BinaryPrimitives.ReadUInt32BigEndian(originalTiff.AsSpan(at, 4));
        void Put16(Span<byte> at, ushort value) { if (little) BinaryPrimitives.WriteUInt16LittleEndian(at, value); else BinaryPrimitives.WriteUInt16BigEndian(at, value); }
        void Put32(Span<byte> at, uint value) { if (little) BinaryPrimitives.WriteUInt32LittleEndian(at, value); else BinaryPrimitives.WriteUInt32BigEndian(at, value); }
        void Align() { if ((data.Position & 1) != 0) data.WriteByte(0); }
        List<byte[]> Entries(int directory)
        {
            var count = U16(directory);
            return Enumerable.Range(0,count).Select(i => originalTiff.AsSpan(directory + 2 + i*12,12).ToArray()).ToList();
        }
        uint Next(int directory) => U32(directory + 2 + U16(directory)*12);
        ushort Tag(byte[] entry) => little ? BinaryPrimitives.ReadUInt16LittleEndian(entry) : BinaryPrimitives.ReadUInt16BigEndian(entry);
        byte[] Ascii(ushort tag,string text)
        {
            var value = Encoding.ASCII.GetBytes(text + "\0");
            var entry = new byte[12];
            Put16(entry,tag); Put16(entry.AsSpan(2),2); Put32(entry.AsSpan(4),(uint)value.Length);
            if (value.Length <= 4) value.CopyTo(entry,8);
            else { Align(); Put32(entry.AsSpan(8), checked((uint)data.Position)); data.Write(value); }
            return entry;
        }
        uint Directory(List<byte[]> entries,uint next)
        {
            Align();
            var offset = checked((uint)data.Position);
            var count = new byte[2]; Put16(count,checked((ushort)entries.Count)); data.Write(count);
            foreach(var entry in entries.OrderBy(Tag)) data.Write(entry);
            var pointer = new byte[4]; Put32(pointer,next); data.Write(pointer);
            return offset;
        }
        var exif = exifIfd is { } existing ? Entries(existing) : new List<byte[]>();
        exif.RemoveAll(entry => Tag(entry) is 0x9003 or 0x9011 or 0x9291);
        exif.Add(Ascii(0x9003,target.ToString("yyyy:MM:dd HH:mm:ss",CultureInfo.InvariantCulture)));
        exif.Add(Ascii(0x9011,target.ToString("zzz",CultureInfo.InvariantCulture)));
        exif.Add(Ascii(0x9291,"000000"));
        var exifOffset = Directory(exif,exifIfd is { } previous ? Next(previous) : 0);
        if (exifPointerEntry is { } pointerEntry)
        {
            var end = data.Position;
            data.Position = pointerEntry + 8;
            var pointer = new byte[4]; Put32(pointer,exifOffset); data.Write(pointer);
            data.Position = end;
        }
        else
        {
            var primary = Entries(primaryIfd);
            var pointer = new byte[12];
            Put16(pointer,0x8769); Put16(pointer.AsSpan(2),4); Put32(pointer.AsSpan(4),1); Put32(pointer.AsSpan(8),exifOffset);
            primary.Add(pointer);
            var rootOffset = Directory(primary,Next(primaryIfd));
            data.Position = 4;
            var root = new byte[4]; Put32(root,rootOffset); data.Write(root);
        }
        var newTiff = data.ToArray();
        var segmentLength = checked(newTiff.Length + 8);
        if (segmentLength > ushort.MaxValue) throw new NotSupportedException("EXIF 段空间不足，不能在保留全部元数据的前提下新增时间标签。");
        using var result = new MemoryStream();
        result.Write(jpeg.AsSpan(0,tiffStart - 10));
        result.Write(new byte[] {255,225});
        var lengthBytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(lengthBytes,(ushort)segmentLength);
        result.Write(lengthBytes); result.Write("Exif\0\0"u8); result.Write(newTiff);
        result.Write(jpeg.AsSpan(segmentEnd));
        return result.ToArray();
    }

    internal static byte[] WithoutExif(byte[] jpeg,int insertion,DateTimeOffset target)
    {
        // Build an empty, valid little-endian TIFF, then use the same append-only path.
        byte[] empty = { 255,216,255,225,0,22,69,120,105,102,0,0,73,73,42,0,8,0,0,0,0,0,0,0,0,0 };
        var minimal = WithExistingExif(empty,12,26,8,null,null,target);
        var newSegment = minimal.AsSpan(2);
        using var result = new MemoryStream();
        result.Write(jpeg.AsSpan(0,insertion)); result.Write(newSegment); result.Write(jpeg.AsSpan(insertion));
        return result.ToArray();
    }
}
