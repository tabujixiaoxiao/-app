using System.Buffers.Binary;

namespace PhotoTime.Core.Metadata;

public static class JpegFileTimeEditor
{
    /// <summary>Loads only the JPEG header/EXIF; streams compressed image data without allocating it.</summary>
    public static async Task PatchAsync(string path, DateTimeOffset target, CancellationToken ct)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".rewrite";
        try
        {
            await using (var input = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true))
            await using (var output = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
            using (var header = new MemoryStream())
            {
                var pair = new byte[2];
                await input.ReadExactlyAsync(pair,ct);
                if (pair[0]!=255 || pair[1]!=216) throw new InvalidDataException("不是 JPEG。");
                header.Write(pair);
                while (true)
                {
                    await input.ReadExactlyAsync(pair,ct);
                    if (pair[0]!=255 || pair[1]==217) throw new InvalidDataException("JPEG 图像头不完整。");
                    var marker=pair[1];
                    header.Write(pair);
                    await input.ReadExactlyAsync(pair,ct);
                    header.Write(pair);
                    var size=BinaryPrimitives.ReadUInt16BigEndian(pair);
                    if(size<2)throw new InvalidDataException("JPEG 段长度无效。");
                    if(header.Length+size>16*1024*1024)throw new NotSupportedException("JPEG 元数据头过大，无法安全处理。");
                    var segment=new byte[size-2];
                    await input.ReadExactlyAsync(segment,ct);
                    header.Write(segment);
                    if(marker==218 || (marker==225&&segment.AsSpan().StartsWith("Exif\0\0"u8)))break;
                }
                var patched=JpegExifTimePatcher.Patch(header.ToArray(),target);
                await output.WriteAsync(patched,ct);
                await input.CopyToAsync(output,131072,ct);
                await output.FlushAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary,path,true);
        }
        finally { if(File.Exists(temporary))File.Delete(temporary); }
    }
}
