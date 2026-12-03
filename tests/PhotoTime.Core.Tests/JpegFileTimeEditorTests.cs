using PhotoTime.Core.Metadata;

namespace PhotoTime.Core.Tests;

public sealed class JpegFileTimeEditorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StreamingOutputMatchesVerifiedBytePatcher(bool hasExif)
    {
        var root=Path.Combine(Path.GetTempPath(),"PhotoTimeStreamTest",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path=Path.Combine(root,"image.jpg");
        try
        {
            byte[] header=hasExif?JpegExifTimePatcherTests.Sample(true):
                new byte[]{255,216,255,224,0,4,11,22,255,218,0,8,1,1,0,0,63,0,17,34,255,217};
            var original=new byte[header.Length+8*1024*1024];
            header.CopyTo(original,0);
            original[^2]=255;original[^1]=217;
            await File.WriteAllBytesAsync(path,original);
            var target=new DateTimeOffset(2026,1,1,12,0,0,TimeSpan.FromHours(8));
            var expected=JpegExifTimePatcher.Patch(original,target);
            await JpegFileTimeEditor.PatchAsync(path,target,default);
            Assert.Equal(expected,await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(root));
        }
        finally{Directory.Delete(root,true);}
    }
    [Fact]
    public async Task CancellationDoesNotReplaceInputOrLeaveTemporaryFile()
    {
        var root=Path.Combine(Path.GetTempPath(),"PhotoTimeStreamCancel",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);var path=Path.Combine(root,"image.jpg");
        try
        {
            var bytes=JpegExifTimePatcherTests.Sample(true);
            await File.WriteAllBytesAsync(path,bytes);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>JpegFileTimeEditor.PatchAsync(path,DateTimeOffset.UtcNow,new CancellationToken(true)));
            Assert.Equal(bytes,await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(root));
        }
        finally{Directory.Delete(root,true);}
    }
}
