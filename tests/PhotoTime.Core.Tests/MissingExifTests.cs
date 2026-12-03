using System.Buffers.Binary;
using System.Text;
using PhotoTime.Core.Metadata;

namespace PhotoTime.Core.Tests;

public sealed class MissingExifTests
{
    private static readonly DateTimeOffset Target=new(2026,6,12,14,30,25,TimeSpan.FromHours(8));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddsMissingTimeWithoutLosingUnknownEntryOrOriginalPayload(bool little)
    {
        var original=JpegExifTimePatcherTests.Sample(little);
        Write16(original.AsSpan(40,2),0xc7ff,little); // Treat old time value as an opaque vendor field.
        var saved=original.ToArray();
        var result=JpegExifTimePatcher.Patch(original,Target);
        Assert.Equal(saved,original);
        Assert.Equal("2026:06:12 14:30:25",ReadAscii(result,0x9003));
        Assert.Equal("2020:01:01 00:00:00",ReadAscii(result,0xc7ff));
        Assert.Equal("+08:00",ReadAscii(result,0x9011));
        Assert.Equal("000000",ReadAscii(result,0x9291));
        Assert.Equal(original[12..30],result[12..30]);
        Assert.Equal(original[34..76],result[34..76]);
        Assert.Equal(original[^2..],result[^2..]);
        Assert.Equal(result,JpegExifTimePatcher.Patch(result,Target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddsExifSubdirectoryToExistingRoot(bool little)
    {
        var original=JpegExifTimePatcherTests.Sample(little);
        Write16(original.AsSpan(22,2),0xc7fe,little); // No ExifIFDPointer; retain the unknown original root entry.
        var result=JpegExifTimePatcher.Patch(original,Target);
        Assert.Equal(original[12..16],result[12..16]);
        Assert.Equal(original[20..76],result[20..76]); // Only TIFF header root pointer relocated.
        Assert.Equal("2026:06:12 14:30:25",ReadAscii(result,0x9003));
    }

    [Fact]
    public void AddsExifToJpegWithoutTouchingOtherSegmentsOrImageStream()
    {
        byte[] original={255,216,255,224,0,4,11,22,255,225,0,6,120,109,112,0,255,226,0,4,33,44,255,218,0,8,1,1,0,0,63,0,17,34,255,217};
        var result=JpegExifTimePatcher.Patch(original,Target);
        Assert.Equal(original[..8],result[..8]); // JFIF remains first.
        var addedLength=BinaryPrimitives.ReadUInt16BigEndian(result.AsSpan(10,2))+2;
        Assert.Equal(original[8..],result[(8+addedLength)..]); // XMP, ICC and all image bytes identical.
        Assert.Equal("2026:06:12 14:30:25",ReadAscii(result,0x9003));
        Assert.Equal("+08:00",ReadAscii(result,0x9011));
    }

    [Fact]
    public void RefusesToExceedApp1LimitRatherThanDropMetadata()
    {
        var small=JpegExifTimePatcherTests.Sample(true);
        var full=new byte[65541];
        small[..76].CopyTo(full,0);
        BinaryPrimitives.WriteUInt16BigEndian(full.AsSpan(4,2),65535);
        Write16(full.AsSpan(40,2),0xc7ff,true);
        full[^2]=255;full[^1]=217;
        var error=Assert.Throws<NotSupportedException>(()=>JpegExifTimePatcher.Patch(full,Target));
        Assert.Contains("空间不足",error.Message);
    }

    private static void Write16(Span<byte> span,ushort value,bool little)
    {
        if(little)BinaryPrimitives.WriteUInt16LittleEndian(span,value);else BinaryPrimitives.WriteUInt16BigEndian(span,value);
    }

    private static string ReadAscii(byte[] jpeg,ushort tag)
    {
        var start=-1;
        for(var p=2;p+4<jpeg.Length;)
        {
            var length=BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(p+2,2));
            if(jpeg[p+1]==225&&jpeg.AsSpan(p+4,6).SequenceEqual("Exif\0\0"u8)){start=p+10;break;}
            p+=length+2;
        }
        Assert.True(start>=0);
        var little=jpeg[start]==73;
        ushort U16(int n)=>little?BinaryPrimitives.ReadUInt16LittleEndian(jpeg.AsSpan(start+n,2)):BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(start+n,2));
        int U32(int n)=>checked((int)(little?BinaryPrimitives.ReadUInt32LittleEndian(jpeg.AsSpan(start+n,4)):BinaryPrimitives.ReadUInt32BigEndian(jpeg.AsSpan(start+n,4))));
        var root=U32(4);
        var exif=0;
        for(var i=0;i<U16(root);i++){var at=root+2+i*12;if(U16(at)==0x8769)exif=U32(at+8);}
        Assert.True(exif>0);
        for(var i=0;i<U16(exif);i++)
        {
            var at=exif+2+i*12;
            if(U16(at)!=tag)continue;
            var count=U32(at+4);
            var value=count<=4?at+8:U32(at+8);
            return Encoding.ASCII.GetString(jpeg,start+value,count).TrimEnd('\0');
        }
        throw new Xunit.Sdk.XunitException("Tag missing");
    }
}
