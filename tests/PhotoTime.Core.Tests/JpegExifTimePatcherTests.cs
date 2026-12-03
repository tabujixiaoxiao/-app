using System.Buffers.Binary;
using System.Text;
using PhotoTime.Core.Metadata;

namespace PhotoTime.Core.Tests;

public class JpegExifTimePatcherTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PatchesExistingTimeWithoutRebuildingEitherByteOrder(bool little)
    {
        var original = Sample(little);
        var saved = original.ToArray();
        var result = JpegExifTimePatcher.Patch(original, new DateTimeOffset(2026,6,12,14,30,25,TimeSpan.FromHours(8)));
        Assert.Equal(saved, original);
        Assert.Equal(original.Length, result.Length);
        Assert.Equal("2026:06:12 14:30:25", Encoding.ASCII.GetString(result, 56, 19));
        Assert.Equal(original[..56], result[..56]);
        Assert.Equal(original[76..], result[76..]);
    }

    [Theory]
    [InlineData(new byte[] {})]
    [InlineData(new byte[] {255,216,255})]
    public void RejectsMalformedOrMissingExif(byte[] bytes) =>
        Assert.ThrowsAny<Exception>(() => JpegExifTimePatcher.Patch(bytes, DateTimeOffset.UtcNow));

    [Fact]
    public void RejectsTimeDataAliasingDirectoryBytes()
    {
        var bytes = Sample(true);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48, 4), 8);
        Assert.Throws<InvalidDataException>(() => JpegExifTimePatcher.Patch(bytes, DateTimeOffset.UtcNow));
    }

    internal static byte[] Sample(bool little)
    {
        var jpeg = new byte[78];
        jpeg[0]=255; jpeg[1]=216; jpeg[2]=255; jpeg[3]=225;
        BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(4,2),72);
        "Exif\0\0"u8.CopyTo(jpeg.AsSpan(6));
        var tiff=12;
        jpeg[tiff]=jpeg[tiff+1]=(byte)(little?'I':'M');
        void U16(int at,ushort n) { if(little)BinaryPrimitives.WriteUInt16LittleEndian(jpeg.AsSpan(tiff+at,2),n);else BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(tiff+at,2),n); }
        void U32(int at,uint n) { if(little)BinaryPrimitives.WriteUInt32LittleEndian(jpeg.AsSpan(tiff+at,4),n);else BinaryPrimitives.WriteUInt32BigEndian(jpeg.AsSpan(tiff+at,4),n); }
        U16(2,42); U32(4,8); U16(8,1);
        U16(10,0x8769);U16(12,4);U32(14,1);U32(18,26);
        U16(26,1);U16(28,0x9003);U16(30,2);U32(32,20);U32(36,44);
        Encoding.ASCII.GetBytes("2020:01:01 00:00:00").CopyTo(jpeg,56);
        jpeg[76]=255;jpeg[77]=217;
        return jpeg;
    }
}
