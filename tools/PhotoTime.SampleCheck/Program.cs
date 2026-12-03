using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoTime.Core.DateRules;

// Desktop sample verification only. Production Android writes use native ExifInterface.
// Only patches existing fixed-size ASCII tags, preserving every other source byte.
if (args.Length != 2) throw new ArgumentException("Usage: PhotoTime.SampleCheck <images folder> <new output folder>");
var sourceRoot = Path.GetFullPath(args[0]);
var outputRoot = Path.GetFullPath(args[1]);
if (Directory.Exists(outputRoot)) throw new IOException("Output must be a new directory.");
Directory.CreateDirectory(outputRoot);
var reports = new List<object>();
foreach (var path in Directory.EnumerateFiles(sourceRoot).Order())
{
    if (!PhotoTime.Core.PhotoFormats.IsSupportedJpeg(path))
    {
        reports.Add(new { File = Path.GetFileName(path), Status = "Skipped: unsupported extension" });
        continue;
    }
    var parsed = new FilenameDateParser().Parse(Path.GetFileName(path));
    if (parsed.Status != RecognitionStatus.Success) throw new InvalidDataException("Filename date is not unique and valid.");
    var target = parsed.Candidates[0].Value!.Value;
    var original = await File.ReadAllBytesAsync(path);
    var bytes = original.ToArray();
    var ranges = new List<(int Offset, int Count)>();
    int tiff = -1, end = -1;
    if (bytes[0] != 255 || bytes[1] != 216) throw new InvalidDataException("Not JPEG.");
    for (var p = 2; p + 4 < bytes.Length;)
    {
        if (bytes[p] != 255) throw new InvalidDataException("Invalid JPEG marker.");
        var marker = bytes[p + 1];
        if (marker == 0xda || marker == 0xd9) break;
        var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p + 2, 2));
        if (length < 2 || p + 2 + length > bytes.Length) throw new InvalidDataException("Invalid JPEG segment length.");
        if (marker == 0xe1 && length >= 8 && bytes.AsSpan(p + 4, 6).SequenceEqual("Exif\0\0"u8))
        { tiff = p + 10; end = p + 2 + length; break; }
        p += length + 2;
    }
    if (tiff < 0) throw new NotSupportedException("Sample helper requires existing EXIF.");
    bool little = bytes[tiff] == 'I' && bytes[tiff + 1] == 'I';
    if (!little && !(bytes[tiff] == 'M' && bytes[tiff + 1] == 'M')) throw new InvalidDataException("Invalid TIFF byte order.");
    void Bounds(int offset, int count) { if (offset < tiff || count < 0 || offset > end - count) throw new InvalidDataException("Invalid EXIF offset."); }
    ushort U16(int offset) { Bounds(offset, 2); return little ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset,2)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset,2)); }
    uint U32(int offset) { Bounds(offset, 4); return little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset,4)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset,4)); }
    int Offset(uint relative) => checked(tiff + (int)relative);
    Dictionary<ushort,int> Entries(int ifd)
    {
        var result = new Dictionary<ushort,int>();
        var count = U16(ifd);
        Bounds(ifd + 2, checked(count * 12));
        for (var i = 0; i < count; i++) { var entry = ifd + 2 + i*12; if (!result.TryAdd(U16(entry), entry) && U16(entry) is 0x9003 or 0x9291 or 0x8769) throw new InvalidDataException("Duplicate timestamp tag."); }
        return result;
    }
    var primary = Entries(Offset(U32(tiff + 4)));
    if (!primary.TryGetValue(0x8769, out var exifPointer)) throw new NotSupportedException("No EXIF sub-IFD.");
    var exif = Entries(Offset(U32(exifPointer + 8)));
    (int At, int Count) Ascii(int entry)
    {
        if (U16(entry + 2) != 2) throw new InvalidDataException("Expected ASCII tag.");
        var count = checked((int)U32(entry + 4));
        var at = count <= 4 ? entry + 8 : Offset(U32(entry + 8));
        Bounds(at, count);
        return (at, count);
    }
    if (!exif.TryGetValue(0x9003, out var timeEntry)) throw new NotSupportedException("No existing DateTimeOriginal.");
    var time = Ascii(timeEntry);
    if (time.Count != 20) throw new NotSupportedException("Unexpected DateTimeOriginal length.");
    var before = Encoding.ASCII.GetString(bytes, time.At, 19);
    Encoding.ASCII.GetBytes(target.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)).CopyTo(bytes, time.At);
    ranges.Add(time);
    if (exif.TryGetValue(0x9291, out var subEntry))
    {
        var sub = Ascii(subEntry);
        if (sub.Count > 0)
        {
            bytes.AsSpan(sub.At, sub.Count - 1).Fill((byte)'0');
            bytes[sub.At + sub.Count - 1] = 0;
            ranges.Add(sub);
        }
    }
    if (!PhotoTime.Core.Metadata.JpegExifTimePatcher.Patch(original, new DateTimeOffset(target, TimeSpan.FromHours(8))).SequenceEqual(bytes)) throw new IOException("Production patcher differs from independent byte patch.");
    var changed = Enumerable.Range(0, bytes.Length).Where(i => bytes[i] != original[i]).ToArray();
    if (changed.Any(i => !ranges.Any(r => i >= r.Offset && i < r.Offset + r.Count)))
        throw new InvalidDataException("Unexpected byte changes.");
    var backup = Path.Combine(outputRoot, Path.GetFileName(path) + ".original");
    var modified = Path.Combine(outputRoot, Path.GetFileName(path));
    var restored = Path.Combine(outputRoot, Path.GetFileName(path) + ".restored");
    await File.WriteAllBytesAsync(backup, original);
    await File.WriteAllBytesAsync(modified, bytes);
    File.SetCreationTime(modified, target);
    File.SetLastWriteTime(modified, target);
    if (File.GetLastWriteTime(modified) != target || File.GetCreationTime(modified) != target)
        throw new IOException("Filesystem timestamp verification failed.");
    File.Copy(backup, restored);
    var restoredHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(restored)));
    var originalHash = Convert.ToHexString(SHA256.HashData(original));
    if (restoredHash != originalHash) throw new IOException("Restore verification failed.");
    reports.Add(new { File = Path.GetFileName(path), Status = "Verified", BeforeExif = before,
        Target = target.ToString("yyyy-MM-dd HH:mm:ss"), ChangedBytes = changed.Length,
        AllChangesInsideRequestedExifTags = true, OriginalSha256 = originalHash,
        RestoredSha256 = restoredHash, Backup = backup, Modified = modified,
        FileCreationTime = File.GetCreationTime(modified), FileModifiedTime = File.GetLastWriteTime(modified),
        Scope = "DateTimeOriginal and its subsecond; other EXIF fields untouched; Windows local file timestamps; no gallery" });
}
var json = JsonSerializer.Serialize(reports, new JsonSerializerOptions { WriteIndented = true });
await File.WriteAllTextAsync(Path.Combine(outputRoot, "report.json"), json);
Console.WriteLine(json);
